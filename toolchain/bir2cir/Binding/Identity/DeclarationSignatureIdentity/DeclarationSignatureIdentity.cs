using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Kotlin overloads can have identical CLR value signatures while
// their nominal parameter types or generic parameter bounds remain distinct.
// Keep the value/generic frame unchanged; state that distinction in modopt.
static partial class DeclarationSignatureIdentity
{
    static readonly Dictionary<string, (BirClassDefinition Definition, TypeNode Source)> Markers = new(StringComparer.Ordinal);
    static readonly HashSet<(bool Required, string Owner, int Arity)> ReferencedModifiers = new();
    static readonly Dictionary<string, List<(BirMethodImpl Descriptor, bool IsInterface)>> PhysicalSlots = new(StringComparer.Ordinal);
    static string MarkerOwner;

    internal static bool HasSelectedClassSlot(BirFunctionDeclaration method) =>
        method.DeclarationId.OrDefault() is {} id && PhysicalSlots.TryGetValue(id, out var slots)
        && slots.Any(slot => !slot.IsInterface);

    internal static IEnumerable<BirMethodImpl> SelectedInterfaceSlots(BirFunctionDeclaration method) =>
        method.DeclarationId.OrDefault() is {} id && PhysicalSlots.TryGetValue(id, out var slots)
            ? slots.Where(slot => slot.IsInterface).Select(slot => slot.Descriptor) : [];

    // The physical override pass has already selected a native slot. Keep its exact descriptor in memory rather
    // than inventing a Kotlin identity or sending a physical owner frame through another semantic rewrite.
    internal static void RecordSelectedPhysicalSlot(BirFunctionDeclaration implementation, BirMethodImpl descriptor, bool isInterface)
        => RecordSelectedPhysicalSlot(implementation.DeclarationId.OrDefault(), descriptor, isInterface);

    static void RecordSelectedPhysicalSlot(string id, BirMethodImpl descriptor, bool isInterface)
    {
        if (id == null) return;
        if (!PhysicalSlots.TryGetValue(id, out var slots)) PhysicalSlots[id] = slots = new();
        if (!slots.Any(slot => slot.IsInterface == isInterface && KotlinOverrideSlotBridge.SameSourceImpl(slot.Descriptor, descriptor)))
            slots.Add(((BirMethodImpl)descriptor.DeepClone(), isInterface));
    }

    // Retain the early selector's decision for signature planning/binding.
    // Other selected applications of the same declaration are not shadowed.
    internal static void RecordShadowedClassSlot(BirFunctionDeclaration implementation, string target, TypeNode owner,
        System.Reflection.MethodInfo reference)
    {
        if (implementation == null || target == null) return;
        var identity = RuntimeMethodDefinitions.IdentityOf(implementation);
        (identity.ShadowedClassSlots ??= []).Add((target, owner, reference));
    }

    static bool IsShadowedClassSlot(MethodDefinitionIdentity implementation, string target, TypeNode owner,
        System.Reflection.MethodInfo reference, ReferenceMetadataIndex refs) =>
        implementation?.ShadowedClassSlots?.Any(slot => slot.Target == target
            && Equals(slot.Reference, reference)
            && BirTypeLowering.SamePhysicalSlotType(slot.Owner, owner,
                new BirTypeLowering.PhysicalTypeContext(refs), returnPosition: false, compareSlotOwners: true)) == true;

    internal static IReadOnlyDictionary<int, int[]> OwnerDependentSlots(BirTypeParameter[] parameters)
    {
        if (parameters.Length == 0) return null;
        var owners = new Dictionary<int, SortedSet<int>>();
        var edges = new List<(int Source, int Upper, bool Direct)>();
        for (int i = 0; i < parameters.Length; i++)
            foreach (var bound in parameters[i].Constraints.OrEmpty())
                BirGraphNameFields.VisitTypeNodes(bound, t => {
                    if (t is not TypeNode.Tv v) return;
                    if (v.Scope == "method") edges.Add((i, v.I, bound == v));
                    else if (v.Scope == "type")
                    {
                        if (!owners.TryGetValue(i, out var slots)) owners.Add(i, slots = new());
                        if (bound == v) slots.Add(v.I);
                    }
                });
        if (owners.Count == 0) return null;
        bool changed;
        do {
            changed = false;
            foreach (var (source, upper, direct) in edges)
            {
                if (!owners.TryGetValue(upper, out var inherited)) continue;
                if (!owners.TryGetValue(source, out var slots)) { owners.Add(source, slots = new()); changed = true; }
                // A : B, B : V proves A : V. A : Container<V>
                // depends on V, but does not prove that subtype edge.
                if (direct && source != upper)
                    foreach (var index in inherited) changed |= slots.Add(index);
            }
        } while (changed);
        return owners.ToDictionary(p => p.Key, p => p.Value.ToArray());
    }

    internal static void ResetModule()
    {
        MarkerOwner = null;
        Markers.Clear();
        ReferencedModifiers.Clear();
        PhysicalSlots.Clear();
    }

    public static BirFileDeclaration[] Capture(IEnumerable<BirFileDeclaration> roots)
    {
        ResetModule();
        BirGraphValue Walk(BirGraphValue node, string owner, bool annotationConstructor = false)
        {
            owner = node switch
            {
                BirClassDefinition { Methods.HasValue: true, Name.HasValue: true } type => type.Name.Value,
                BirInterfaceDefinition { Methods.HasValue: true, Name.HasValue: true } type => type.Name.Value,
                BirEnumDefinition { Methods.HasValue: true, Name.HasValue: true } type => type.Name.Value,
                _ => owner,
            };
            MarkerOwner = owner;
            node = node switch
            {
                BirFunctionDeclaration method => CaptureMethod(method),
                // Annotation arguments are serialized by CustomAttribute
                // readers using the constructor's element types. There is one
                // primary constructor, not a Kotlin overload family. Keep its
                // signature free of declaration discriminators.
                BirConstructor constructor when !annotationConstructor =>
                    constructor with { Params = CaptureParameters(constructor.Params, default) },
                BirInheritedClassMethod method => method with {
                    Params = CaptureParameters(method.Params, method.TypeParams),
                    SignatureOverrideDeclarations = method.Params.HasValue && method.Overrides.HasValue
                        ? OverrideIds(method.Overrides.Value) : method.SignatureOverrideDeclarations,
                },
                BirInheritedDefaultAccessor accessor => accessor with {
                    SignatureOverrideDeclarations = accessor.Params.HasValue && accessor.Overrides.HasValue
                        ? OverrideIds(accessor.Overrides.Value) : accessor.SignatureOverrideDeclarations,
                },
                BirInheritedDefaultMethod method => method with {
                    SignatureOverrideDeclarations = method.Params.HasValue && method.Overrides.HasValue
                        ? OverrideIds(method.Overrides.Value) : method.SignatureOverrideDeclarations,
                },
                BirClosureDefinition closure => closure with { Params = CaptureParameters(closure.Params, closure.TypeParams) },
                BirNewSuspendLambda lambda => lambda with { Params = CaptureParameters(lambda.Params, lambda.TypeParams) },
                BirInlineLambda lambda => lambda with { Params = CaptureParameters(lambda.Params, default) },
                _ => node,
            };
            var annotation = node is IBirTypeDeclaration typeOwner && typeOwner.Mods.OrDefault()?.Annotation.OrDefault() == true;
            return node.RewriteChildren(child => Walk(child, owner, annotation && child is BirConstructor));
        }
        var rootList = roots.Select(root => (BirFileDeclaration)Walk(root, root.FileClass.OrDefault())).ToArray();
        if (rootList.Length != 0)
            rootList[0] = rootList[0] with { Types = rootList[0].Types.OrEmpty().Concat(Markers.Values.Select(marker => marker.Definition)).ToArray() };
        return rootList;
    }

    static BirFunctionDeclaration CaptureMethod(BirFunctionDeclaration method)
    {
        var captured = method with {
            Params = CaptureParameters(method.Params, method.TypeParams, setter: method.PropertyAccessor.OrDefault() == "set"),
            OwnerDependentSourceSlots = OwnerDependentSlots(method.TypeParams.OrEmpty()),
        };
        CaptureSourceOverrideFacts(captured);
        return captured;
    }

    internal static void CaptureSourceOverrideFacts(BirFunctionDeclaration method)
    {
        method.SourceCallableVirtual |= method.Virtual.OrDefault() || method.Override.OrDefault() || method.Abstract.OrDefault();
        method.HasNativeOverrideSlot |= method.Overrides.OrEmpty().Any(edge => edge.NativeMethodKey.HasValue);
        if (!method.Params.HasValue || !method.Overrides.HasValue) return;
        var selected = OverrideIds(method.Overrides.Value);
        method.SignatureOverrideDeclarations = method.SignatureOverrideDeclarations.OrDefault() is { } existing
            ? existing.Union(selected, StringComparer.Ordinal).ToArray() : selected;
    }

    internal static string[] OverrideIds(IEnumerable<BirOverride> overrides) => overrides.Select(edge => edge.DeclarationId.OrDefault())
        .Where(id => id != null).Distinct(StringComparer.Ordinal).ToArray();

    // A single discriminator describes the whole method's bound vector.
    // C# counts modifiers across all parameters when breaking a tie.
    static TypeNode[] CaptureBounds(OptionalField<BirTypeParameter[]> variables)
    {
        if (!variables.HasValue || variables.Value.Length == 0) return [];
        var keys = new List<string>();
        for (int index = 0; index < variables.Value.Length; index++)
        {
            var bounds = variables.Value[index].Constraints.OrEmpty()
                .GroupBy(PublishedCallableShape.SignatureTypeKey, StringComparer.Ordinal)
                .OrderBy(group => group.Key, StringComparer.Ordinal);
            foreach (var bound in bounds)
                keys.Add(FormattableString.Invariant($"{index}:{bound.Key}"));
        }
        return [Marker("bounds:" + string.Join(";", keys))];
    }

    static OptionalField<BirParameter[]> CaptureParameters(OptionalField<BirParameter[]> parameters,
        OptionalField<BirTypeParameter[]> variables, bool setter = false)
    {
        if (!parameters.HasValue) return parameters;
        var slots = parameters.Value;
        var position = Array.FindIndex(slots, p => MethodVariables(p.Type.OrDefault()).Any());
        // Even the empty vector has the same weight as a constrained sibling.
        // Include indirect bounds through variables not in the value parameters.
        var bounds = position < 0 ? [] : CaptureBounds(variables);
        return slots.Select((parameter, index) => {
            // Only index/receiver parameters discriminate a property. The
            // assigned value has the property type, just like the getter's
            // return; a setter-only modifier would split the CLR property.
            if (!parameter.Type.HasValue || setter && index == slots.Length - 1) return parameter;
            var nominal = Encode(parameter.Type.Value);
            return parameter with { NominalParameterSignatureIdentity = nominal,
                GenericParameterSignatureBounds = index == position && bounds.Length != 0 ? bounds : parameter.GenericParameterSignatureBounds };
        }).ToArray();
    }

    static OptionalField<BirLambdaParameter[]> CaptureParameters(OptionalField<BirLambdaParameter[]> parameters,
        OptionalField<BirTypeParameter[]> variables) => !parameters.HasValue ? parameters
        : parameters.Value.Select(parameter => {
            if (!parameter.Type.HasValue) return parameter;
            var nominal = Encode(parameter.Type.Value);
            var bounds = MethodVariables(parameter.Type.Value).Any() ? CaptureBounds(variables) : [];
            return parameter with { NominalParameterSignatureIdentity = nominal,
                GenericParameterSignatureBounds = bounds.Length == 0 ? parameter.GenericParameterSignatureBounds : bounds };
        }).ToArray();
    internal static TypeNode WithIdentityModifiers(TypeNode signature, TypeNode valueType, TypeNode pendingCallback = null)
    {
        if (signature is not TypeNode.Mod modifier) return valueType;
        // The planning graph has completed its function signatures. On the
        // live declaration that same modifier still belongs to completion.
        if (!modifier.Req && pendingCallback != null && modifier.M == FunctionSignatureIdentity.DeclarationType(pendingCallback))
            return WithIdentityModifiers(modifier.Of, valueType);
        if (valueType is TypeNode.Mod existing && existing.Req == modifier.Req && existing.M == modifier.M)
            return new TypeNode.Mod(existing.Req, existing.M, WithIdentityModifiers(modifier.Of, existing.Of, pendingCallback));
        var underlying = WithIdentityModifiers(modifier.Of, valueType, pendingCallback);
        return modifier.M is TypeNode.Fqn marker && (Markers.ContainsKey(marker.Name)
                || ReferencedModifiers.Contains((modifier.Req, marker.Name, marker.Args?.Length ?? 0)))
            ? new TypeNode.Mod(modifier.Req, modifier.M, underlying) : underlying;
    }
    static IEnumerable<int> MethodVariables(TypeNode type) => type switch
    {
        TypeNode.Tv { Scope: "method" } variable => new[] { variable.I },
        TypeNode.Nullable nullable => MethodVariables(nullable.Of),
        TypeNode.Oblivious oblivious => MethodVariables(oblivious.Of),
        TypeNode.Projection projection => MethodVariables(projection.Of),
        TypeNode.Fqn named => named.Args?.SelectMany(MethodVariables) ?? Enumerable.Empty<int>(),
        TypeNode.Array array => MethodVariables(array.Elem),
        TypeNode.ByRef reference => MethodVariables(reference.Of),
        TypeNode.Ptr pointer => MethodVariables(pointer.Of),
        TypeNode.Mod modifier => MethodVariables(modifier.Of),
        TypeNode.Fn function => MethodVariables(function.Ret).Concat(function.Params.SelectMany(MethodVariables))
            .Concat(MethodVariables(function.Recv)).Concat(function.Ctx?.SelectMany(MethodVariables) ?? Enumerable.Empty<int>()),
        _ => Enumerable.Empty<int>(),
    };

    static TypeNode Encode(TypeNode type)
    {
        var key = PublishedCallableShape.SignatureTypeKey(type);
        // The key already includes each binder's scope and position. A
        // modifier identifies the open declaration, not an instantiation:
        // the enclosing TypeSpec and MethodSpec supply the actual arguments.
        return Marker(key, type, FunctionValueRepresentation.ContainsOrdinaryFunction(type) ? "callback" : null);
    }

    static TypeNode Marker(string meaning, TypeNode source = null, string domain = null)
    {
        // These are local TypeDefs, not a shared ABI vocabulary. Their authoritative
        // source owner scopes the naming domain so unrelated libraries do not define
        // the same private type name. Every member of one collision family shares it.
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            (domain ?? MarkerOwner) + "|" + meaning)));
        var name = "DotKt.Runtime.CompilerServices.$Signature$" + digest;
        if (!Markers.ContainsKey(name))
            Markers[name] = (new BirClassDefinition {
                Kind = "class", Name = name, Vis = "private", Generated = true,
                // A selected custom modifier is a TypeDef operand too. Give both
                // stdlib images the same definition key at the point of allocation.
                DefinitionKey = DeclarationIdentityBinding.PhysicalOnlyId(digest, "signature-marker"),
                // A signature marker is never constructible. Without an explicit
                // static shape Reflection.Emit synthesizes a non-stub .ctor in
                // the reference image, outside the declared method inventory.
                Base = new TypeNode.Fqn("System.Object"), Abstract = true, Final = true,
                TypeParams = Array.Empty<BirTypeParameter>(),
                Methods = Array.Empty<BirFunctionDeclaration>(), Fields = Array.Empty<BirFieldDeclaration>(),
            }, source);
        return new TypeNode.Fqn(name);
    }


    static void SelfTestTypedCapture()
    {
        var graphTypes = typeof(BirGraphValue).Assembly.GetTypes().Where(type => typeof(BirGraphValue).IsAssignableFrom(type)).ToArray();
        // A saved executable payload contains already-captured signatures, not
        // a new source declaration owned by this pass.
        var parameterOwners = graphTypes.Where(type => !typeof(IBirExecutablePayload).IsAssignableFrom(type)
            && type.GetProperty("Params")?.PropertyType is Type parameters
            && (parameters == typeof(OptionalField<BirParameter[]>) || parameters == typeof(OptionalField<BirLambdaParameter[]>)));
        if (!parameterOwners.ToHashSet().SetEquals(new[] { typeof(BirFunctionDeclaration), typeof(BirConstructor),
                typeof(BirInheritedClassMethod), typeof(BirClosureDefinition), typeof(BirNewSuspendLambda), typeof(BirInlineLambda) })
            || !graphTypes.Where(type => type.GetProperty("Params") != null && type.GetProperty("Overrides") != null).ToHashSet()
                .SetEquals(new[] { typeof(BirFunctionDeclaration), typeof(BirInheritedClassMethod),
                    typeof(BirInheritedDefaultMethod), typeof(BirInheritedDefaultAccessor) })
            || !graphTypes.Where(type => type.GetProperty("Name") != null && type.GetProperty("Methods") != null).ToHashSet()
                .SetEquals(new[] { typeof(BirClassDefinition), typeof(BirInterfaceDefinition), typeof(BirEnumDefinition) }))
            throw new InvalidOperationException("A typed signature capture capability changed without an explicit coverage audit");
        var methodFrame = new TypeNode.Tv("method", 0);
        var ownerFrame = new TypeNode.Tv("type", 0);
        var bytes = new byte[] { 0, 255, 0xd8, 17 };
        var parameter = new BirParameter { Name = "value", Type = methodFrame, Attrs = new[] {
            new BirAttribute { Args = new IBirAttributeValue[] { new BirOpaqueBytes { Bytes = bytes } } },
        } };
        var lambdaParameter = new BirLambdaParameter { Name = "value", Type = methodFrame };
        var variables = new[] { new BirTypeParameter { Name = "M", Constraints = new TypeNode[] { ownerFrame } },
            new BirTypeParameter { Name = "Derived", Constraints = new TypeNode[] { methodFrame } },
            new BirTypeParameter { Name = "Bounded", Constraints = new TypeNode[] { new TypeNode.Fqn("Container", [methodFrame]) } } };
        var inline = new BirInlineLambda { Params = new[] { lambdaParameter } };
        var suspend = new BirNewSuspendLambda { Params = new[] { lambdaParameter }, TypeParams = variables };
        var closure = new BirNewClosure { SynthClass = new BirClosureDefinition {
            Params = new[] { lambdaParameter }, TypeParams = variables } };
        var method = new BirFunctionDeclaration { Name = "keep", DeclarationId = "selected", Params = new[] { parameter },
            TypeParams = variables, Overrides = new[] { new BirOverride { DeclarationId = "first" },
                new BirOverride(), new BirOverride { DeclarationId = "second" } },
            Body = new IBirStatement[] { new BirExpressionStatement { Expr = inline },
                new BirExpressionStatement { Expr = suspend }, new BirExpressionStatement { Expr = closure } } };
        var nested = method with { Name = "nested", DeclarationId = "nested", Body = Array.Empty<IBirStatement>() };
        method = method with { Body = method.Body.Value.Concat(new IBirStatement[] {
            new BirLocalFunction { Decl = nested },
            new BirExpressionStatement { Expr = new BirDefaultCarrier { Lifted = new[] { nested } } },
        }).ToArray() };
        var constructor = new BirConstructor { Params = new[] { parameter } };
        var type = new BirClassDefinition { Name = "TypedCaptureOwner", Kind = "class",
            Methods = new[] { method }, Ctors = new[] { constructor },
            InheritedClassMethods = new[] { new BirInheritedClassMethod {
                Params = method.Params, TypeParams = variables, Overrides = method.Overrides } },
            InheritedDefaultMethods = new[] { new BirInheritedDefaultMethod {
                Params = new TypeNode[] { methodFrame }, Overrides = method.Overrides } },
            InheritedDefaultAccessors = new[] { new BirInheritedDefaultAccessor {
                Params = new TypeNode[] { methodFrame }, Overrides = method.Overrides } } };
        var source = new BirFileDeclaration { FileClass = "TypedCaptureFile", Methods = new[] { method },
            Types = new IBirTypeDeclaration[] { type,
                new BirInterfaceDefinition { Name = "TypedCaptureInterface", Kind = "interface", Methods = new[] { nested } },
                new BirEnumDefinition { Name = "TypedCaptureEnum", Kind = "enum", Methods = new[] { nested } } } };
        var captured = Capture(new[] { source })[0];
        var fileMethod = captured.Methods.Value[0];
        var ownedType = (BirClassDefinition)captured.Types.Value[0];
        var capturedMethod = ownedType.Methods.Value[0];
        var slot = capturedMethod.Params.Value[0];
        if (slot.NominalParameterSignatureIdentity.Value is not TypeNode.Fqn { Args: null }
            || slot.GenericParameterSignatureBounds.Value[0] is not TypeNode.Fqn { Args: null }
            || slot.Type.Value != methodFrame
            || capturedMethod.TypeParams.Value[0].Constraints.Value[0] != ownerFrame
            || capturedMethod.TypeParams.Value[1].Constraints.Value[0] != methodFrame
            || capturedMethod.OwnerDependentSourceSlots[0] is not [0] || capturedMethod.OwnerDependentSourceSlots[1] is not [0]
            || capturedMethod.OwnerDependentSourceSlots[2] is not []
            || capturedMethod.DeclarationId.Value != "selected"
            || !capturedMethod.SignatureOverrideDeclarations.Value.SequenceEqual(new[] { "first", "second" })
            || ((TypeNode.Fqn)fileMethod.Params.Value[0].NominalParameterSignatureIdentity.Value).Name
                == ((TypeNode.Fqn)slot.NominalParameterSignatureIdentity.Value).Name
            || ownedType.Ctors.Value[0].Params.Value[0].GenericParameterSignatureBounds.IsPresent)
            throw new InvalidOperationException("Typed signature capture changed a declaration/owner/method frame or override identity");
        var capturedInline = (BirInlineLambda)((BirExpressionStatement)capturedMethod.Body.Value[0]).Expr.Value;
        var capturedSuspend = (BirNewSuspendLambda)((BirExpressionStatement)capturedMethod.Body.Value[1]).Expr.Value;
        var capturedClosure = ((BirNewClosure)((BirExpressionStatement)capturedMethod.Body.Value[2]).Expr.Value).SynthClass.Value;
        if (!capturedInline.Params.Value[0].NominalParameterSignatureIdentity.HasValue
            || capturedInline.Params.Value[0].GenericParameterSignatureBounds.IsPresent
            || !capturedSuspend.Params.Value[0].GenericParameterSignatureBounds.HasValue
            || !capturedClosure.Params.Value[0].GenericParameterSignatureBounds.HasValue
            || source.Methods.Value[0].Params.Value[0].NominalParameterSignatureIdentity.IsPresent
            || ((BirClassDefinition)source.Types.Value[0]).Methods.Value[0].Params.Value[0].NominalParameterSignatureIdentity.IsPresent
            || ((BirInlineLambda)((BirExpressionStatement)source.Methods.Value[0].Body.Value[0]).Expr.Value)
                .Params.Value[0].NominalParameterSignatureIdentity.IsPresent
            || !ReferenceEquals(source.Types.Value[0], type) || ReferenceEquals(method.Params.Value, capturedMethod.Params.Value)
            || !((BirOpaqueBytes)slot.Attrs.Value[0].Args.Value[0]).Bytes.Value.SequenceEqual(bytes)
            || captured.Types.Value.Skip(3).OfType<BirClassDefinition>().Any(marker =>
                marker.Vis.Value != "private" || !marker.Generated.Value || !marker.Abstract.OrDefault() || !marker.Final.OrDefault()
                || marker.TypeParams.Value.Length != 0))
            throw new InvalidOperationException("Typed signature capture lost a lambda/constructor edge, source ownership or frozen metadata");
        if (!ownedType.InheritedClassMethods.Value[0].SignatureOverrideDeclarations.Value.SequenceEqual(new[] { "first", "second" })
            || !ownedType.InheritedClassMethods.Value[0].Params.Value[0].GenericParameterSignatureBounds.HasValue
            || !ownedType.InheritedDefaultMethods.Value[0].SignatureOverrideDeclarations.Value.SequenceEqual(new[] { "first", "second" })
            || !ownedType.InheritedDefaultAccessors.Value[0].SignatureOverrideDeclarations.Value.SequenceEqual(new[] { "first", "second" })
            || !((BirLocalFunction)capturedMethod.Body.Value[3]).Decl.Value.Params.Value[0].NominalParameterSignatureIdentity.HasValue
            || !((BirDefaultCarrier)((BirExpressionStatement)capturedMethod.Body.Value[4]).Expr.Value).Lifted.Value[0]
                .Params.Value[0].GenericParameterSignatureBounds.HasValue)
            throw new InvalidOperationException("Typed signature capture missed an inherited declaration or nested-function edge");
        var nominalNames = new[] { slot.NominalParameterSignatureIdentity.Value,
            ((BirInterfaceDefinition)captured.Types.Value[1]).Methods.Value[0].Params.Value[0].NominalParameterSignatureIdentity.Value,
            ((BirEnumDefinition)captured.Types.Value[2]).Methods.Value[0].Params.Value[0].NominalParameterSignatureIdentity.Value,
        }.Cast<TypeNode.Fqn>().Select(marker => marker.Name).ToArray();
        var markerNames = captured.Types.Value.Skip(3).OfType<BirClassDefinition>().Select(marker => marker.Name.Value).ToHashSet();
        var references = new HashSet<string>();
        void MarkerReferences(TypeNode value)
        {
            if (value is not TypeNode.Fqn marker) return;
            references.Add(marker.Name);
            foreach (var argument in marker.Args ?? Array.Empty<TypeNode>()) MarkerReferences(argument);
        }
        captured.Rewrite(value => {
            if (value is BirParameter capturedParameter)
            {
                if (capturedParameter.NominalParameterSignatureIdentity.HasValue) MarkerReferences(capturedParameter.NominalParameterSignatureIdentity.Value);
                foreach (var bound in capturedParameter.GenericParameterSignatureBounds.OrEmpty()) MarkerReferences(bound);
            }
            if (value is BirLambdaParameter parameterLambda)
            {
                if (parameterLambda.NominalParameterSignatureIdentity.HasValue) MarkerReferences(parameterLambda.NominalParameterSignatureIdentity.Value);
                foreach (var bound in parameterLambda.GenericParameterSignatureBounds.OrEmpty()) MarkerReferences(bound);
            }
            return value;
        });
        if (nominalNames.Distinct().Count() != 3 || markerNames.Count == 0 || !references.IsSubsetOf(markerNames))
            throw new InvalidOperationException("Typed signature capture omitted a marker TypeDef or mixed declaration owners");
        Console.WriteLine("[typed signature capture] self-test OK (owner/method frames, bounds, overrides, lambda families, frozen metadata)");
    }

    public static void SelfTest()
    {
        SourceWritersSelfTest();
        SelfTestTypedCapture();
        SourceSelfTest();
    }
}
