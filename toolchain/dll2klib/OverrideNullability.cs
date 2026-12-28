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
        SignatureDecoder Decoder, RawSignatureTypeProvider Physical, ImmutableArray<KType> Arguments,
        ILookup<string, MethodDefinitionHandle> Virtuals, TypeNode.Fqn NativeOwner);
    private readonly ConcurrentDictionary<(MetadataReader Reader, TypeDefinitionHandle Owner), ILookup<string, MethodDefinitionHandle>> _virtualIndices = new();

    private RawSignatureTypeProvider SlotIdentity(string? path, ImmutableArray<string> arguments = default,
        bool exactAssemblyIdentity = false) =>
        new((md, entity) => _publicTypeCatalog.TryResolveDefinition(md, entity, out var def, path, exactAssemblyIdentity)
            ? def.Reader.GetGuid(def.Reader.GetModuleDefinition().Mvid) + ":" + MetadataTokens.GetRowNumber(def.Handle)
            : RawSignatureTypeProvider.ScopedReferenceIdentity(md, (TypeReferenceHandle)entity), arguments);

    private List<OverrideBase> OverrideBases(TypeDefinition definition, GenericContext context, NameTable names, SignatureDecoder signatures)
    {
        var result = new List<OverrideBase>();
        var reader = _md;
        var raw = SlotIdentity(_definitionPath);
        foreach (var (parent, decoder, baseContext, arguments, nativeOwner) in
                 BaseClassApplications(definition, names, signatures, context))
        {
            var physicalArgs = raw.BaseArguments(reader, definition.BaseType, context);
            reader = parent.Reader;
            raw = SlotIdentity(parent.DefinitionPath, physicalArgs);
            definition = reader.GetTypeDefinition(parent.Handle);
            context = baseContext;
            var methods = _virtualIndices.GetOrAdd((reader, parent.Handle), static key =>
                key.Reader.GetTypeDefinition(key.Owner).GetMethods()
                    .Where(h => (key.Reader.GetMethodDefinition(h).Attributes & MethodAttributes.Virtual) != 0)
                    .ToLookup(h => key.Reader.GetString(key.Reader.GetMethodDefinition(h).Name), StringComparer.Ordinal));
            result.Add(new(reader, parent.Handle, parent.DefinitionPath, decoder, raw, arguments, methods, nativeOwner));
        }
        return result;
    }

    private void VisitClassOverrides(List<OverrideBase> bases, int start, MethodDefinitionHandle body,
        GenericContext context, Func<OverrideBase, MethodDefinitionHandle, bool> visit)
    {
        var visited = new HashSet<(int, MethodDefinitionHandle)>();
        Visit(start, body, context);
        void Visit(int level, MethodDefinitionHandle handle, GenericContext sourceContext)
        {
            var reader = level < 0 ? _md : bases[level].Reader;
            var path = level < 0 ? _definitionPath : bases[level].Path;
            var method = reader.GetMethodDefinition(handle);
            // A covariant return (or an explicitly selected hidden slot) uses a class MethodImpl,
            // independent of the body's NewSlot flag. Its declaration, not the body's return type, identifies it.
            foreach (var implHandle in reader.GetTypeDefinition(method.GetDeclaringType()).GetMethodImplementations())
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
            var actual = method.DecodeProjectedSignature(level < 0 ? SlotIdentity(path) : bases[level].Physical, sourceContext);
            for (int i = level + 1; i < bases.Count; i++)
            {
                var parent = bases[i];
                foreach (var decl in parent.Virtuals[reader.GetString(method.Name)])
                {
                    var candidate = parent.Reader.GetMethodDefinition(decl);
                    if (!IsPublicOrProtected(candidate.Attributes)) continue;
                    if (!SameSignature(actual, candidate.DecodeProjectedSignature(parent.Physical,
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
        ILookup<(int Level, MethodDefinitionHandle Method), InterfaceParameterContract>? interfaceContracts)
    {
        ApplyInterfaceContracts(-1, body);
        if (!visitClassSlots) return;
        VisitClassOverrides(bases, -1, body, context, (parent, decl) =>
        {
            if (parent.Decoder.Attributes.IsDotKtAssembly) return false;
            ReconcileSlotParameters(function, parent.Reader, decl, parent.Decoder, parent.Arguments, names, signatures);
            ApplyInterfaceContracts(bases.IndexOf(parent), decl);
            return true;
        });

        void ApplyInterfaceContracts(int level, MethodDefinitionHandle method)
        {
            if (interfaceContracts is null) return;
            foreach (var contract in interfaceContracts[(level, method)])
                ReconcileSlotParameters(function, contract.Reader, contract.Method, contract.Decoder,
                    contract.Arguments, names, signatures);
        }
    }

    private void ReconcileSlotParameters(Function function, MetadataReader reader, MethodDefinitionHandle handle,
        SignatureDecoder declarationDecoder, ImmutableArray<KType> arguments, NameTable names, SignatureDecoder signatures)
    {
        var declaration = reader.GetMethodDefinition(handle);
        var context = InheritedContext(reader, handle, declaration);
        var surface = declaration.DecodeProjectedSignature(declarationDecoder, context);
        var n = 0;
        foreach (var inherited in InheritedParameters(reader, handle, declaration, surface.ParameterTypes, names, declarationDecoder))
        {
            var parameter = function.ValueParameter[n++];
            var closed = SubstituteTypeParameters(inherited.Type, arguments);
            parameter.Type = Reconcile(parameter.Type, closed, signatures);
            if (parameter.VarargElementType != null) parameter.VarargElementType = signatures.ArrayElement(parameter.Type);
        }
    }

    private static bool SameSignature(MethodSignature<string> a, MethodSignature<string> b) =>
        a.Header == b.Header && a.GenericParameterCount == b.GenericParameterCount &&
        a.RequiredParameterCount == b.RequiredParameterCount && a.ReturnType == b.ReturnType &&
        a.ParameterTypes.SequenceEqual(b.ParameterTypes);

    // Kotlin override parameters are invariant. Preserve the return contract and flex only conflicting
    // reference occurrences. A declaration's NRT bytes are interpreted before substituting its owner arguments.
    private static KType Reconcile(KType actual, KType inherited, SignatureDecoder decoder)
    {
        if (actual.ClassName != inherited.ClassName || actual.HasClassName != inherited.HasClassName ||
            actual.TypeParameter != inherited.TypeParameter || actual.HasTypeParameter != inherited.HasTypeParameter ||
            actual.Argument.Count != inherited.Argument.Count) return actual;
        for (int i = 0; i < actual.Argument.Count; ++i)
            if (actual.Argument[i].Type is { } arg && inherited.Argument[i].Type is { } parent)
                actual.Argument[i].Type = Reconcile(arg, parent, decoder);
        if (actual.FlexibleUpperBound != null) return decoder.AsPlatform(actual);
        return inherited.FlexibleUpperBound == null && !decoder.IsValueType(actual) && actual.Nullable != inherited.Nullable
            ? decoder.AsPlatform(actual) : actual;
    }
}
