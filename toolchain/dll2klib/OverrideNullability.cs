using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DotKt.Bir;
using DotKt.Klib.Metadata;
using KType = DotKt.Klib.Metadata.Type;

internal sealed partial class AssemblyScanner
{
    private sealed record OverrideBase(MetadataReader Reader, TypeDefinitionHandle Owner, string? Path,
        SignatureDecoder Decoder, ImmutableArray<KType> Arguments,
        ILookup<string, MethodDefinitionHandle> Virtuals, TypeNode.Fqn NativeOwner);
    private readonly ConcurrentDictionary<(MetadataReader Reader, TypeDefinitionHandle Owner), ILookup<string, MethodDefinitionHandle>> _virtualIndices = new();

    private static (bool Class, bool Interface) OverrideSlotTraversal(
        TypeDefinition owner, MethodDefinition method, bool nativeInterfaceSlots)
    {
        var classSlots = (method.Attributes & MethodAttributes.NewSlot) == 0 ||
            owner.GetMethodImplementations().Count != 0;
        return (classSlots, nativeInterfaceSlots && IsPublicInstanceVirtual(method.Attributes) &&
            (classSlots || owner.GetInterfaceImplementations().Count != 0));
    }

    private RawSignatureTypeProvider SlotIdentity(string? path, ImmutableArray<string> arguments = default,
        bool exactAssemblyIdentity = false) =>
        new((md, entity) => _publicTypeCatalog.TryResolveDefinition(md, entity, out var def, path, exactAssemblyIdentity)
            ? def.Reader.GetGuid(def.Reader.GetModuleDefinition().Mvid) + ":" + MetadataTokens.GetRowNumber(def.Handle)
            : RawSignatureTypeProvider.ScopedReferenceIdentity(md, (TypeReferenceHandle)entity), arguments);

    private List<OverrideBase> OverrideBases(TypeDefinition definition, GenericContext context, NameTable names, SignatureDecoder signatures)
        => OverrideBases(new(_md, context.Type, _definitionPath), definition, context, names, signatures);

    private List<OverrideBase> OverrideBases(ResolvedTypeDefinition source, TypeDefinition definition, GenericContext context,
        NameTable names, SignatureDecoder signatures)
    {
        var result = new List<OverrideBase>();
        foreach (var (parent, decoder, _, arguments, nativeOwner) in
                 BaseClassApplications(definition, names, signatures, context, source))
        {
            var reader = parent.Reader;
            var methods = _virtualIndices.GetOrAdd((reader, parent.Handle), static key =>
                key.Reader.GetTypeDefinition(key.Owner).GetMethods()
                    .Where(h => (key.Reader.GetMethodDefinition(h).Attributes & MethodAttributes.Virtual) != 0)
                    .ToLookup(h => key.Reader.GetString(key.Reader.GetMethodDefinition(h).Name), StringComparer.Ordinal));
            result.Add(new(reader, parent.Handle, parent.DefinitionPath, decoder, arguments, methods, nativeOwner));
        }
        return result;
    }

    private void VisitClassOverrides(List<OverrideBase> bases, int start, MethodDefinitionHandle body,
        GenericContext context, Func<OverrideBase, MethodDefinitionHandle, bool> visit, ResolvedTypeDefinition? source = null)
    {
        var visited = new HashSet<(int, MethodDefinitionHandle)>();
        Visit(start, body, context);
        void Visit(int level, MethodDefinitionHandle handle, GenericContext sourceContext)
        {
            var reader = level < 0 ? source?.Reader ?? _md : bases[level].Reader;
            var path = level < 0 ? source is null ? _definitionPath : source.DefinitionPath : bases[level].Path;
            var method = reader.GetMethodDefinition(handle);
            var ownerDefinition = reader.GetTypeDefinition(method.GetDeclaringType());
            // A covariant return (or an explicitly selected hidden slot) uses a class MethodImpl,
            // independent of the body's NewSlot flag. Its declaration, not the body's return type, identifies it.
            foreach (var implHandle in ownerDefinition.GetMethodImplementations())
            {
                var impl = reader.GetMethodImplementation(implHandle);
                if (impl.MethodBody != handle) continue;
                var target = impl.MethodDeclaration;
                if (target.Kind == HandleKind.MethodDefinition)
                {
                    var decl = (MethodDefinitionHandle)target;
                    var owner = reader.GetMethodDefinition(decl).GetDeclaringType();
                    for (int i = level + 1; i < bases.Count; i++)
                        if (bases[i].Reader == reader && bases[i].Owner == owner) Apply(i, decl);
                }
                else if (target.Kind == HandleKind.MemberReference)
                {
                    var member = reader.GetMemberReference((MemberReferenceHandle)target);
                    if (!_publicTypeCatalog.TryResolveDefinition(reader, member.Parent, out var owner, path)) continue;
                    for (int i = level + 1; i < bases.Count; i++)
                    {
                        var parent = bases[i];
                        if (parent.Reader.GetGuid(parent.Reader.GetModuleDefinition().Mvid) !=
                            owner.Reader.GetGuid(owner.Reader.GetModuleDefinition().Mvid) || parent.Owner != owner.Handle) continue;
                        var expected = member.DecodeProjectedMethodSignature(SlotIdentity(path), sourceContext);
                        foreach (var decl in parent.Virtuals[reader.GetString(member.Name)])
                        {
                            var definition = parent.Reader.GetMethodDefinition(decl);
                            if (SameSignature(expected, definition.DecodeProjectedSignature(SlotIdentity(parent.Path),
                                    InheritedContext(parent.Reader, decl, definition)))) Apply(i, decl);
                        }
                    }
                }
            }
            if ((method.Attributes & MethodAttributes.NewSlot) != 0) return;
            // Select each virtual edge from the method's open declaring type.
            // A later construction can make two otherwise distinct slots look identical.
            var raw = SlotIdentity(path);
            var actual = method.DecodeProjectedSignature(raw, sourceContext);
            var edgeReader = reader;
            var edge = ownerDefinition.BaseType;
            for (int i = level + 1; i < bases.Count; i++)
            {
                var parent = bases[i];
                raw = SlotIdentity(parent.Path, raw.BaseArguments(edgeReader, edge, sourceContext));
                edgeReader = parent.Reader;
                edge = edgeReader.GetTypeDefinition(parent.Owner).BaseType;
                foreach (var decl in parent.Virtuals[reader.GetString(method.Name)])
                {
                    var candidate = parent.Reader.GetMethodDefinition(decl);
                    if (!IsPublicOrProtected(candidate.Attributes)) continue;
                    if (!SameSignature(actual, candidate.DecodeProjectedSignature(raw,
                        InheritedContext(parent.Reader, decl, candidate)))) continue;
                    Apply(i, decl);
                    return;
                }
            }
        }
        void Apply(int i, MethodDefinitionHandle decl)
        {
            var parent = bases[i];
            if (!visited.Add((i, decl)) || !visit(parent, decl)) return;
            Visit(i, decl, InheritedContext(parent.Reader, decl, parent.Reader.GetMethodDefinition(decl)));
        }
    }

    private void ReconcileOverrideNullability(Function function, MethodDefinitionHandle body, GenericContext context,
        NameTable names, SignatureDecoder signatures, List<OverrideBase> bases, bool visitClassSlots,
        ILookup<(int Level, MethodDefinitionHandle Method), InterfaceParameterContract>? interfaceContracts,
        ResolvedTypeDefinition? source = null)
    {
        var valueOwnerParameters = ValueOwnerParameters(context, source?.Reader);
        ApplyInterfaceContracts(-1, body);
        if (!visitClassSlots) return;
        VisitClassOverrides(bases, -1, body, context, (parent, decl) =>
        {
            if (parent.Decoder.Attributes.IsDotKtAssembly) return false;
            ReconcileSlotParameters(function, parent.Reader, decl, parent.Decoder, parent.Arguments, names, signatures,
                valueOwnerParameters);
            ApplyInterfaceContracts(bases.IndexOf(parent), decl);
            return true;
        }, source);

        void ApplyInterfaceContracts(int level, MethodDefinitionHandle method)
        {
            if (interfaceContracts is null) return;
            foreach (var contract in interfaceContracts[(level, method)])
                ReconcileSlotParameters(function, contract.Reader, contract.Method, contract.Decoder,
                    contract.Arguments, names, signatures, valueOwnerParameters);
        }
    }

    private ValueParameter[] EffectiveInheritedParameters(OverrideBase parent, MethodDefinitionHandle handle, NameTable names)
    {
        var reader = parent.Reader;
        var method = reader.GetMethodDefinition(handle);
        var context = InheritedContext(reader, handle, method);
        var signature = method.DecodeProjectedSignature(parent.Decoder, context);
        var parameters = InheritedParameters(reader, handle, method, signature.ParameterTypes, names, parent.Decoder,
            valueOwnerParameters: ValueOwnerParameters(context, reader)).ToArray();
        if (parent.Decoder.ProjectsKotlinAbi) return parameters;

        // The MethodDef has already been selected. Project its parameters as on its own open owner:
        // contracts joined later by the borrowing class cannot change the base's source declaration.
        var owner = reader.GetTypeDefinition(parent.Owner);
        var nativeInterfaceSlots = !IsAttributeType(reader, parent.Owner) &&
            !IsSystemType(reader, owner.BaseType, "System", "MulticastDelegate") &&
            (!IsSystemType(reader, owner.BaseType, "System", "Enum") ||
                parent.Decoder.Attributes.RichEnums.ContainsKey(parent.Owner));
        var (classSlots, interfaceSlots) = OverrideSlotTraversal(owner, method, nativeInterfaceSlots);
        if (!classSlots && !interfaceSlots) return parameters;
        var source = new ResolvedTypeDefinition(reader, parent.Owner, parent.Path);
        var ownerContext = context with { Method = default };
        var bases = OverrideBases(source, owner, ownerContext, names, parent.Decoder);
        var contracts = interfaceSlots ? ImplicitInterfaceContracts(bases, ownerContext, names, parent.Decoder,
            source, projectInheritedViews: false).Contracts : null;
        var function = new Function { ValueParameter = { parameters } };
        ReconcileOverrideNullability(function, handle, context, names, parent.Decoder, bases, classSlots, contracts, source);
        return parameters;
    }

    private void ReconcileSlotParameters(Function function, MetadataReader reader, MethodDefinitionHandle handle,
        SignatureDecoder declarationDecoder, ImmutableArray<KType> arguments, NameTable names, SignatureDecoder signatures,
        IReadOnlySet<int>? valueOwnerParameters)
    {
        var declaration = reader.GetMethodDefinition(handle);
        var context = InheritedContext(reader, handle, declaration);
        var surface = declaration.DecodeProjectedSignature(declarationDecoder, context);
        var n = 0;
        foreach (var inherited in InheritedParameters(reader, handle, declaration, surface.ParameterTypes, names, declarationDecoder))
        {
            var parameter = function.ValueParameter[n++];
            var closed = SubstituteTypeParameters(inherited.Type, arguments);
            parameter.Type = Reconcile(parameter.Type, closed, signatures, valueOwnerParameters);
            if (parameter.VarargElementType != null) parameter.VarargElementType = signatures.ArrayElement(parameter.Type);
        }
    }

    private static bool SameSignature(MethodSignature<string> a, MethodSignature<string> b) =>
        a.Header == b.Header && a.GenericParameterCount == b.GenericParameterCount &&
        a.RequiredParameterCount == b.RequiredParameterCount && a.ReturnType == b.ReturnType &&
        a.ParameterTypes.SequenceEqual(b.ParameterTypes);

    // Kotlin override parameters are invariant. Preserve the return contract and flex only conflicting
    // reference occurrences. A declaration's NRT bytes are interpreted before substituting its owner arguments.
    private static KType Reconcile(KType actual, KType inherited, SignatureDecoder decoder, IReadOnlySet<int>? valueOwnerParameters)
    {
        if (!SameParameterHead(actual, inherited)) return actual;
        for (int i = 0; i < actual.Argument.Count; ++i)
            if (actual.Argument[i].Type is { } arg && inherited.Argument[i].Type is { } parent)
                actual.Argument[i].Type = Reconcile(arg, parent, decoder, valueOwnerParameters);
        if (IsValueOwnerParameter(actual, valueOwnerParameters)) return actual;
        if (actual.FlexibleUpperBound != null) return decoder.AsPlatform(actual);
        return RigidReferenceNullabilityDiffers(actual, inherited, decoder, valueOwnerParameters)
            ? decoder.AsPlatform(actual) : actual;
    }

    // The scoped completion uses the same distinction as a local override,
    // but does not weaken any occurrence in the borrowed declaration itself.
    private static bool ConflictingReferenceParameters(KType actual, KType inherited, SignatureDecoder decoder,
        IReadOnlySet<int>? valueOwnerParameters) => SameParameterHead(actual, inherited) &&
        (RigidReferenceNullabilityDiffers(actual, inherited, decoder, valueOwnerParameters) ||
            actual.Argument.Zip(inherited.Argument).Any(pair => pair.First.Type is { } a && pair.Second.Type is { } b &&
                ConflictingReferenceParameters(a, b, decoder, valueOwnerParameters)));

    private static bool SameParameterHead(KType actual, KType inherited) =>
        actual.ClassName == inherited.ClassName && actual.HasClassName == inherited.HasClassName &&
        actual.TypeParameter == inherited.TypeParameter && actual.HasTypeParameter == inherited.HasTypeParameter &&
        actual.Argument.Count == inherited.Argument.Count;

    private static bool IsValueOwnerParameter(KType type, IReadOnlySet<int>? valueOwnerParameters) =>
        type.HasTypeParameter && valueOwnerParameters?.Contains(type.TypeParameter) == true;

    private static bool RigidReferenceNullabilityDiffers(KType actual, KType inherited, SignatureDecoder decoder,
        IReadOnlySet<int>? valueOwnerParameters) => actual.FlexibleUpperBound == null && inherited.FlexibleUpperBound == null &&
        !IsValueOwnerParameter(actual, valueOwnerParameters) && !decoder.IsValueType(actual) && actual.Nullable != inherited.Nullable;
}
