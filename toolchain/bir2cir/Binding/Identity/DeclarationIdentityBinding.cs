using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using DotKt.Toolchain;

// #395 — frontend-selected Kotlin callable identity -> one physical CLR MethodDef.
//
// Kotlin can distinguish declarations whose receiver/parameter types collapse to the same CLR type. The selected
// IrFunction's stable pre-CLR fingerprint rides BIR as `declarationId`; this pass runs only after
// BirTypeLowering has exposed the real CLI collision set. It allocates a stable physical name once and rewrites
// declarations and every local use by that same authoritative key. No signature/name resolver is allowed to
// rediscover the Kotlin declaration after erasure.
static partial class DeclarationIdentityBinding
{
    internal const string Key = "declarationId";
    internal const string ExplicitNameKey = "explicitClrName";
    internal const string SemanticSignatureKey = "declarationSemanticSignature";
    internal const string ReferencedIntrinsicKey = "declarationReferencedIntrinsic";
    internal const string ReferencedFactoryKey = "declarationReferencedFactory";
    internal const string PhysicalOnlySuffix = "|clr-physical-only";
    internal const string ExistentialSlotMarker = PhysicalOnlySuffix + "|existential-slot:";
    internal const string NativeViewRole = "inherited-native-view";
    internal const string ProjectedConstructorRole = "projected-constructor";
    internal const string ProjectedInnerConstructorRole = "projected-inner-constructor";
    internal const string IndependentAliasSlotKey = "independentAliasSlot";

    internal static string PhysicalOnlyId(string declarationId, string role) =>
        declarationId + PhysicalOnlySuffix + "|" + role;

    // Every override edge names the base declaration it selects (birOverride in docs/bir-cir.schema.json). An edge
    // that names no Kotlin declaration and no imported MethodDef is an inherited view, an imported field or
    // iteration or await view, or an event edge; it selects no method slot of its own, and the declarations it
    // reaches are their own edges of the same closure. An edge naming nothing is a producer defect: no consumer may
    // recover its base from the member's name or erased shape.
    internal static bool SelectsMethodDefinition(BirOverride edge)
    {
        if (edge.DeclarationId.HasValue || edge.PhysicalDeclarationId.HasValue || edge.NativeMethodKey.HasValue) return true;
        if (edge.InheritedTargets.OrEmpty().Length != 0 || edge.NativeFieldKey.HasValue || edge.IteratorProtocol.HasValue
            || edge.AwaitBridge.OrDefault() || edge.NativeEvent.HasValue || edge.EventDeclarationId.HasValue) return false;
        throw new InvalidOperationException($"bir2cir: override edge '{(edge.Owner.OrDefault() as TypeNode.Fqn)?.Name}."
            + $"{edge.Member.OrDefault()}' ({edge.Kind.OrDefault()}) carries no declaration identity");
    }

    // A view carries selections in its nearest lineage, not on the view's
    // owner. Keep each MethodDef key paired with its declaration application.
    internal static IEnumerable<TypeNode.Fqn> SelectedMethodApplications(IEnumerable<BirOverride> edges,
        string kind, string declarationId, string nativeMethodKey)
    {
        bool Matches(string sourceId, string physicalId, string nativeKey) => nativeMethodKey != null
            ? nativeKey == nativeMethodKey
            : declarationId != null && (sourceId == declarationId || physicalId == declarationId);
        foreach (var edge in edges)
        {
            if (edge.Kind.OrDefault() != kind) continue;
            if (Matches(edge.DeclarationId.OrDefault(), edge.PhysicalDeclarationId.OrDefault(), edge.NativeMethodKey.OrDefault())
                && edge.Owner.OrDefault() is TypeNode.Fqn direct)
                yield return direct;
            foreach (var endpoint in edge.InheritedTargets.OrEmpty())
                if (!endpoint.Indirect.OrDefault()
                    && Matches(endpoint.DeclarationId.OrDefault(), null, endpoint.NativeMethodKey.OrDefault())
                    && endpoint.Owner.OrDefault() is TypeNode.Fqn reached)
                    yield return reached;
        }
    }

    internal static string InheritedProjectionId(string owner, IEnumerable<string> sourceIds)
    {
        var identities = sourceIds.Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToArray();
        if (identities.Length == 0)
            throw new InvalidOperationException("Inherited physical projection has no selected declaration identity");
        return PhysicalOnlyId(string.Join("|", identities), "inherited-slot:" + owner);
    }

    const string InheritedAwaitProjectionPrefix = "dotkt-inherited-await:";

    internal static string InheritedAwaitProjectionId(string owner, IEnumerable<BirOverride> edges)
    {
        var selected = edges.Where(SelectsMethodDefinition).Select(edge =>
            (edge.DeclarationId.OrDefault() ?? throw new InvalidOperationException("An inherited await slot has no selected Kotlin interface declaration"),
                SupertypeGraph.TypeKey(edge.Owner.Value)))
            .Distinct().OrderBy(slot => slot.Item1, StringComparer.Ordinal).ThenBy(slot => slot.Item2, StringComparer.Ordinal).ToArray();
        if (selected.Length == 0)
            throw new InvalidOperationException("An inherited await projection has no selected Kotlin interface declaration");
        // Own the allocation independently of the interface declarations.
        var key = JsonSerializer.Serialize(new { owner, slots = selected.Select(slot => new[] { slot.Item1, slot.Item2 }) });
        return PhysicalOnlyId(InheritedAwaitProjectionPrefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key))),
            "inherited-slot:" + owner);
    }

    internal static bool IsInheritedAwaitProjection(string id) =>
        id?.StartsWith(InheritedAwaitProjectionPrefix, StringComparison.Ordinal) == true;

    // A metadata self-build cannot read its own future reference DLL. The source
    // index merges trusted local @ClrTypeAlias facts into the referenced aliases,
    // so reference/runtime collision projection uses the same physical names.
    internal static void AddCollisionAlias(Dictionary<string, string> result, string ownerName, string alias)
    {
        if (string.IsNullOrEmpty(alias))
            throw new InvalidOperationException($"bir2cir: malformed @ClrTypeAlias on '{ownerName}'");
        if (result.TryGetValue(ownerName, out var prior) && prior != alias)
            throw new InvalidOperationException($"bir2cir: conflicting @ClrTypeAlias for '{ownerName}': '{prior}' and '{alias}'");
        result[ownerName] = alias;
    }


    // Phase-3 representation passes may synthesize additional MethodDefs after source declaration allocation. Check
    // the actual final emission unit as a whole so a generated bridge can neither duplicate another generated bridge
    // nor silently collide with an explicitly named user declaration. This is validation only: no late renaming is
    // allowed because every call/MethodImpl/property association has already been physically bound.
    internal static void ValidateFinalPhysicalNames(IEnumerable<BirFileDeclaration> roots,
        ReferenceMetadataIndex refs = null)
    {
        var rootList = roots.ToArray();
        var declarations = new List<(string Owner, string Name, string Sig,
            bool GeneratedOwner, bool GeneratedMethod)>();
        var properties = new List<(string Owner, string Name, string Sig)>();
        void Collect(string owner, bool generated, BirConstructor[] constructors,
            BirFunctionDeclaration[] methods, BirPropertyDeclaration[] rows)
        {
            foreach (var constructor in constructors)
                declarations.Add((owner, ".ctor", PhysicalSignature(0,
                    constructor.Params.OrEmpty().Select(parameter => parameter.Type.OrDefault()), null, refs), generated, false));
            foreach (var method in methods)
                if (method.Name.HasValue)
                    declarations.Add((owner, method.Name.Value, PhysicalSignature(method.TypeParams.OrEmpty().Length,
                        method.Params.OrEmpty().Select(parameter => parameter.Type.OrDefault()), method.Ret.OrDefault(), refs),
                        generated, method.Generated.OrDefault()));
            foreach (var property in rows)
                if (property.Name.HasValue)
                {
                    var indexes = property.IndexParameters.OrDefault()
                        ?? throw new InvalidOperationException("bir2cir: final PropertyDef has no index signature");
                    properties.Add((owner, property.Name.Value, PhysicalPropertySignature(property.Type.OrDefault(), indexes, refs)));
                }
        }
        foreach (var root in rootList)
            Collect(root.FileClass.OrDefault() ?? "<file>", false, [], root.Methods.OrEmpty(), root.Properties.OrEmpty());
        var definedOwners = rootList.Where(root => root.Methods.OrEmpty().Length != 0 || root.Fields.OrEmpty().Length != 0)
            .Select(root => root.FileClass.OrDefault() ?? "<file>").ToHashSet(StringComparer.Ordinal);
        foreach (var root in rootList)
            foreach (var declaration in root.Types.OrEmpty())
            {
                var shape = declaration switch {
                    BirClassDefinition type => (type.Name, type.Generated, type.Ctors, type.Methods, type.Properties),
                    BirInterfaceDefinition type => (type.Name, type.Generated, type.Ctors, type.Methods, type.Properties),
                    BirEnumDefinition type => (type.Name, type.Generated, type.Ctors, type.Methods, type.Properties),
                    _ => throw new InvalidOperationException("Unaccounted final physical declaration " + declaration.GetType().Name),
                };
                var owner = shape.Name.OrDefault() ?? "<anonymous>";
                if (!definedOwners.Add(owner))
                    throw new InvalidOperationException($"bir2cir: duplicate TypeDef '{owner}'");
                Collect(owner, shape.Generated.OrDefault(), shape.Ctors.OrEmpty(), shape.Methods.OrEmpty(), shape.Properties.OrEmpty());
            }
        CheckFinalPhysicalNames(declarations, properties);
    }

    static void CheckFinalPhysicalNames(
        List<(string Owner, string Name, string Sig, bool GeneratedOwner, bool GeneratedMethod)> declarations,
        List<(string Owner, string Name, string Sig)> properties)
    {
        var collisions = declarations
            .GroupBy(declaration => (declaration.Owner, declaration.Name, declaration.Sig))
            .Select(group => new
            {
                group.Key,
                Candidates = group.ToArray(),
            })
            .Where(group => group.Candidates.Length > 1)
            .Select(group =>
            {
                var parts = group.Key.Sig.Split('|', 2);
                var arity = parts[0];
                var parameters = parts.Length == 2 ? parts[1] : "";
                var kinds = string.Join(", ", group.Candidates.Select(declaration =>
                    declaration.GeneratedOwner || declaration.GeneratedMethod
                        ? "compiler-generated declaration"
                        : "user declaration"));
                return $"CLR physical signature collision at '{group.Key.Owner}.{group.Key.Name}' " +
                       $"(generic arity {arity}; parameters [{parameters}]): {kinds}";
            })
            .ToArray();
        if (collisions.Length != 0)
            throw new InvalidOperationException(
                "bir2cir: final CIR contains duplicate MethodDef signatures; late collision repair is forbidden:" +
                Environment.NewLine + string.Join(Environment.NewLine, collisions));

        // Equal file facades are separate CIR roots until ilemit merges them. Validate the Property table with the
        // same physical-owner model as methods so a duplicate row cannot hide merely by living in a sibling root.
        var propertyCollisions = properties
            .GroupBy(property => (property.Owner, property.Name, property.Sig))
            .Where(group => group.Count() > 1)
            .Select(group =>
                $"CLR physical PropertyDef collision at '{group.Key.Owner}.{group.Key.Name}' " +
                $"(signature [{group.Key.Sig}])")
            .ToArray();
        if (propertyCollisions.Length != 0)
            throw new InvalidOperationException(
                "bir2cir: final CIR contains duplicate PropertyDef signatures; late collision repair is forbidden:" +
                Environment.NewLine + string.Join(Environment.NewLine, propertyCollisions));
    }


    public static void SelfTest()
    {
        var inherited = new BirFunctionDeclaration {
            Name = "inherited", Virtual = true, Generated = true, DeclarationSourceName = "inherited",
            DeclarationId = InheritedProjectionId("InheritedOwner", new[] { "selected-base", "selected-base" }),
            Params = Array.Empty<BirParameter>(), Ret = new TypeNode.Fqn("void"),
            TypeParams = new[] { new BirTypeParameter { Name = "T" }, new BirTypeParameter { Name = "S" } },
            MethodTypeParameterBoundsPre = new SourceBoundsSnapshot(new Dictionary<int, TypeNode[]> { [0] = Array.Empty<TypeNode>() }),
            NullableRepresentationFrame = new NullableRepresentationFrame(1, Array.Empty<int>(), storageIndices: new[] { 0 }),
        };
        var inheritedRoot = new BirFileDeclaration { FileClass = "InheritedOwner", Methods = new[] { inherited } };
        var inheritedNames = AllocatePhysicalNames(new[] { inheritedRoot }, out var inheritedCarriers);
        var noticed = 0;
        ApplyLocal(new[] { inheritedRoot }, inheritedNames, inheritedCarriers,
            new SourceDeclarationSignatures(), new Dictionary<string, int[]>(), (file, owner, method, id) => {
                if (!ReferenceEquals(file, inheritedRoot) || owner != null || !ReferenceEquals(method, inherited)
                    || inherited.DeclarationId.Value != id)
                    throw new InvalidOperationException("Facade identity consumption lost its actual source occurrence");
                noticed++;
            });
        if (noticed != 1 || inherited.DeclarationId.IsPresent || inherited.NullableRepresentationFrame.IsPresent
            || inherited.MethodTypeParameterBoundsPre.IsPresent || !inherited.Generated.Value || inherited.Name.Value != "inherited")
            throw new InvalidOperationException("Inherited physical frame published an authored Kotlin declaration");
        LocalAllocationSourceSelfTest();
        SelfTestFinalPhysicalNames();
        SelfTestSourceBinding();
    }

    static void SelfTestFinalPhysicalNames()
    {
        var integer = new TypeNode.Fqn("System.Int32");
        var method = new BirFunctionDeclaration { Name = "probe", Ret = integer,
            Params = new[] { new BirParameter { Name = "value", Type = integer } } };
        var property = new BirPropertyDeclaration { Name = "Item", Type = integer, IndexParameters = new TypeNode[] { integer } };
        string Failure(Action action)
        {
            try { action(); return null; }
            catch (InvalidOperationException error) { return error.Message; }
        }
        void Check(BirFileDeclaration[] roots, string expected = null)
        {
            var typed = Failure(() => ValidateFinalPhysicalNames(roots));
            if (expected == null ? typed != null : typed?.Contains(expected) != true)
                throw new InvalidOperationException("Owning physical declaration validation changed a final signature table");
        }
        Check(new[] { new BirFileDeclaration { FileClass = "Facade", Methods = new[] { method },
            Properties = new[] { property } } });
        Check(new[] { new BirFileDeclaration { FileClass = "Facade", Methods = new[] { method } },
            new BirFileDeclaration { FileClass = "Facade", Methods = new[] { method } } }, "duplicate MethodDef");
        Check(new[] { new BirFileDeclaration { FileClass = "Facade", Properties = new[] { property } },
            new BirFileDeclaration { FileClass = "Facade", Properties = new[] { property } } }, "duplicate PropertyDef");
        Check(new[] { new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Name = "Generated", Generated = true, Methods = new[] { method } },
            new BirClassDefinition { Name = "Generated", Generated = true, Methods = new[] { method } },
        } } }, "duplicate TypeDef");
        var first = method with { Params = new[] { new BirParameter { Name = "value", Type = new TypeNode.Tv("method", 0) } },
            TypeParams = new[] { new BirTypeParameter { Name = "T" }, new BirTypeParameter { Name = "S" } } };
        var second = first with { Params = new[] { new BirParameter { Name = "value", Type = new TypeNode.Tv("method", 1) } } };
        Check(new[] { new BirFileDeclaration { FileClass = "Facade", Methods = new[] { first, second } } });
        TypeNode Payload(string name) => new TypeNode.Fqn(name) { Assembly = "Scoped" };
        if (PhysicalSignature(0, [Payload("N.Payload"), integer], null)
            == PhysicalSignature(0, [Payload("N.Payload;System.Int32")], null))
            throw new InvalidOperationException("A metadata identifier absorbed the physical parameter separator");
        Console.WriteLine("[typed final declarations] self-test OK (facades, generated owners, exact generics, properties)");
    }


    internal static string PhysicalSignature(int arity, IEnumerable<TypeNode> parameters, TypeNode result,
        ReferenceMetadataIndex refs = null) =>
        arity + "|" + string.Join(";", parameters.Select(type => PhysicalTypeSignature(type
            ?? throw new InvalidOperationException("bir2cir: declaration identity has an untyped physical parameter"), refs)))
        + " -> " + (result == null ? "System.Void" : PhysicalTypeSignature(result, refs));

    static string PhysicalPropertySignature(TypeNode type, IEnumerable<TypeNode> indexes, ReferenceMetadataIndex refs) =>
        PhysicalPropertyTypeSignature(type ?? throw new InvalidOperationException("bir2cir: final PropertyDef has no physical type"), refs)
        + "|" + string.Join(";", indexes.Select(parameter =>
            PhysicalPropertyTypeSignature(parameter
                ?? throw new InvalidOperationException(
                    "bir2cir: final PropertyDef has an untyped physical index parameter"), refs)));

    // A declaration is allocated only after BirTypeLowering, so this key describes the actual CLI parameter types,
    // not their remaining JSON spellings. In particular, suspend-function values erase to the shorthand `object`
    // while an Any parameter normally arrives as `System.Object`; raw JSON comparison would miss that collision and
    // leave two MethodDefs with one CLR signature. Keep this nominal projection aligned with ilemit's MapType rules.
    internal static string PhysicalTypeSignature(TypeNode type) => PhysicalTypeSignature(type, null);

    internal static string PhysicalTypeSignature(TypeNode type, ReferenceMetadataIndex refs) => type switch
    {
        TypeNode.Mod m => (m.Req ? "modreq:" : "modopt:") + PhysicalTypeSignature(m.M, refs) + ":" + PhysicalTypeSignature(m.Of, refs),
        TypeNode.Fqn f => PhysicalNominalSignature(f, refs),
        // Generic-parameter scope and index are part of an open CLR MethodDef signature (`!0` and `!1`, or `!0` and
        // `!!0`, are distinct). Constructing an owner with equal arguments does not merge its MethodDef rows.
        TypeNode.Tv tv => "gp:" + tv.Scope + ":" + tv.I,
        TypeNode.Fn fn => PhysicalDelegateSignature(fn, refs),
        TypeNode.Nullable n => "System.Nullable[" + PhysicalTypeSignature(n.Of, refs) + "]",
        TypeNode.Oblivious o => PhysicalTypeSignature(o.Of, refs),
        TypeNode.Array a => "array:" + a.Rank + ":" + a.SzArray + ":" + PhysicalTypeSignature(a.Elem, refs),
        TypeNode.ByRef b => "byref:" + PhysicalTypeSignature(b.Of, refs),
        TypeNode.Ptr pointer => "ptr:" + PhysicalTypeSignature(pointer.Of, refs),
        TypeNode.FnPtr pointer => "fnPtr:" + pointer.CallingConvention + ":" + pointer.GenericArity
            + ":" + pointer.RequiredParams + "[" + string.Join(";", pointer.Params.Select(parameter => PhysicalTypeSignature(parameter, refs)))
            + "]->" + PhysicalTypeSignature(pointer.Ret, refs),
        TypeNode.Star => throw new InvalidOperationException(
            "bir2cir: unresolved star projection reached final CLR MethodDef signature allocation"),
        _ => throw new InvalidOperationException(
            $"bir2cir: unsupported type node '{type.GetType().Name}' reached final CLR MethodDef signature allocation"),
    };

    static string PhysicalNominalSignature(TypeNode.Fqn type, ReferenceMetadataIndex refs)
    {
        var scope = type.DeclarationAssembly;
        var name = scope == null ? PhysicalTypeName(type.Name) : type.Name;
        if (scope == null && type.Args == null && name != type.Name) return name;

        // A TypeRef can reach a forwarded TypeDef. Normalize the actual
        // definition, not the referring assembly's name. Genuine primitive
        // signatures agree with the emitter's canonical stack/CLI tokens.
        if (refs?.DefinitionOf(type) is { } definition)
        {
            if (type.Args == null && refs.IsCoreSignaturePrimitive(definition)) return definition.FullName;
            var definingAssembly = definition.Assembly.GetName().Name;
            scope = refs.LinkAssemblyName(definingAssembly);
            name = ReferenceMetadataIndex.ClrDefinitionType(definition).Name;
            if (name == "System.Nullable`1" && refs.ResolvesToCoreType(name, definingAssembly))
                scope = null;
        }
        if (scope == null && type.Args is [var value] && name is "System.Nullable" or "System.Nullable`1")
            return "System.Nullable[" + PhysicalTypeSignature(value, refs) + "]";
        if (scope == null && type.Args == null && ExactReferenceTypeName.IsPrimitiveName(name)) return name;
        // Metadata identifiers may themselves contain signature separators.
        var leaf = JsonSerializer.Serialize(name);
        var head = scope == null ? leaf : "[" + JsonSerializer.Serialize(scope.ToUpperInvariant()) + "]" + leaf;
        return type.Args == null ? head : head + "[" +
            string.Join(",", type.Args.Select(argument => PhysicalTypeSignature(argument, refs))) + "]";
    }

    // A PropertyDef signature retains the declaring type-parameter scope and index (`!0` vs `!1`). Unlike a
    // call-side MethodDef key, it must not collapse those slots merely because a closed owner could substitute the
    // same concrete type for both. The associated accessor MethodDefs already have independently allocated names,
    // and MethodSemantics binds the Property row to that exact declaration.
    internal static string PhysicalPropertyTypeSignature(TypeNode type, ReferenceMetadataIndex refs = null) =>
        PhysicalTypeSignature(type, refs);

    static string PhysicalDelegateSignature(TypeNode.Fn fn, ReferenceMetadataIndex refs)
    {
        var args = fn.DelegateParams.ToList();
        var returnsVoid = PhysicalTypeSignature(fn.Ret, refs) == "System.Void";
        var family = fn.Clr ?? throw new InvalidOperationException(
            "bir2cir: declaration identity physical signature contains an unresolved function type");
        if (!returnsVoid) args.Add(fn.Ret);
        var type = family switch
        {
            "System.Action" or "DotKt.Runtime.CompilerServices.KAction" when returnsVoid => family,
            "System.Func" or "DotKt.Runtime.CompilerServices.KFunc" when !returnsVoid => family,
            _ => throw new InvalidOperationException(
                $"bir2cir: declaration identity physical signature has invalid delegate family '{family}'"),
        };
        return PhysicalNominalSignature(new TypeNode.Fqn(type, args.Count == 0 && type == "System.Action" ? null : args.ToArray()), refs);
    }

    static string PhysicalTypeName(string name) => name switch
    {
        "void" => "System.Void",
        "int" or "kotlin.Int" => "System.Int32",
        "long" or "kotlin.Long" => "System.Int64",
        "short" or "kotlin.Short" => "System.Int16",
        "sbyte" or "kotlin.Byte" => "System.SByte",
        "double" or "kotlin.Double" => "System.Double",
        "float" or "kotlin.Float" => "System.Single",
        "bool" or "kotlin.Boolean" => "System.Boolean",
        "char" or "kotlin.Char" => "System.Char",
        "string" or "kotlin.String" => "System.String",
        "object" or "kotlin.Any" or "kotlin.Nothing" => "System.Object",
        "uint" or "kotlin.UInt" => "System.UInt32",
        "ulong" or "kotlin.ULong" => "System.UInt64",
        "byte" or "kotlin.UByte" => "System.Byte",
        "ushort" or "kotlin.UShort" => "System.UInt16",
        _ => name,
    };

    internal static string StableSuffix(string id)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(id));
        return Convert.ToHexString(digest.AsSpan(0, 8)).ToLowerInvariant();
    }

    static string AllocationIdentity(string id)
    {
        var marker = id.IndexOf(PhysicalOnlySuffix, StringComparison.Ordinal);
        return marker < 0 ? id : id[..marker];
    }


    static void ValidateExplicitName(string name, string owner, string sourceName)
    {
        if (name.Length == 0)
            throw new InvalidOperationException(
                $"bir2cir: malformed @ClrName on '{owner}.{sourceName}': the CLR method name must not be empty");
        if (name.IndexOf('\0') >= 0)
            throw new InvalidOperationException(
                $"bir2cir: malformed @ClrName on '{owner}.{sourceName}': the CLR method name must not contain NUL");
        if (name is ".ctor" or ".cctor")
            throw new InvalidOperationException(
                $"bir2cir: malformed @ClrName on '{owner}.{sourceName}': '{name}' is a reserved CLR constructor name");
        try
        {
            _ = new UTF8Encoding(false, true).GetByteCount(name);
        }
        catch (EncoderFallbackException)
        {
            throw new InvalidOperationException(
                $"bir2cir: malformed @ClrName on '{owner}.{sourceName}': the CLR method name is not valid Unicode");
        }
    }
}
