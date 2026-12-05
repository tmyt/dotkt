using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DotKt.Bir;
using DotKt.Bir.Lowering;

sealed partial class ReferenceMetadataIndex
{
    internal readonly record struct MetadataMethodSlot(MetadataInterfaceOwner Owner, MethodInfo Method);

    const BindingFlags DeclaredInstanceSlots = BindingFlags.Instance | BindingFlags.Public |
        BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    MetadataInterfaceOwner OpenMetadataOwner(Type definition) => MetadataInterfaceRoot(definition,
        definition.GetGenericArguments().Select(t => (TypeNode)new TypeNode.Tv("type", t.GenericParameterPosition)).ToArray());

    MethodSignature<NativeSignatureReader.ScopedType> ScopedMethodSignature(MethodInfo method,
        MetadataInterfaceOwner owner = null)
    {
        var module = _universe.ModuleMetadata(method.Module);
        return NativeSignatureReader.DeclarationWithIdentity(module, MetadataTokens.EntityHandle(method.MetadataToken),
            owner?.Signature.Arguments.ToArray() ?? [],
            (scope, name) => ScopedDefinition(method.DeclaringType, module, scope, name), _universe.CoreType);
    }

    static bool SameMetadataSlotSignature(MethodSignature<NativeSignatureReader.ScopedType> left,
        MethodSignature<NativeSignatureReader.ScopedType> right) => left.Header == right.Header
        && left.GenericParameterCount == right.GenericParameterCount && left.RequiredParameterCount == right.RequiredParameterCount
        && left.ReturnType.Equals(right.ReturnType) && left.ParameterTypes.SequenceEqual(right.ParameterTypes);

    internal bool IsSelectedNativeSlotSignature(BirMemberReference reference, MethodInfo declaration)
    {
        var signature = ScopedMethodSignature(declaration);
        NativeSignatureReader.ScopedType Link(TypeNode type) => NativeSignatureReader.ScopedType.Bind(
            BirTypeLowering.CanonicalPhysicalSlotType(type), CallerDefinition, value => value switch {
                TypeNode.Nullable nullable => new TypeNode.Fqn("System.Nullable`1", [nullable.Of]),
                TypeNode.Fn { Clr: not null } fn => BirTypeLowering.DelegateFqnOf(fn),
                _ => null,
            });
        return reference.ParameterTypes.HasValue && reference.ReturnType.HasValue
            && signature.ReturnType.Equals(Link(reference.ReturnType.Value))
            && signature.ParameterTypes.SequenceEqual(reference.ParameterTypes.Value.Select(Link));
    }

    // Match the declaration of a real MethodImpl row, before examining its body.
    // A MemberRef signature belongs to its referenced owner's open frame, not
    // the provider's frame or the closed application in the caller.
    internal MetadataMethodSlot? DeclaredNativeSlotBody(MetadataInterfaceOwner provider, MetadataMethodSlot target)
    {
        var definition = provider.Definition;
        var module = _universe.ModuleMetadata(definition.Module);
        Type Nominal(string scope, string name) => ScopedDefinition(definition, module, scope, name);
        foreach (var row in DeclaredMethodImpls(definition))
        {
            if (row.Member != target.Method.Name || row.BodyMethodDef == 0) continue;
            var owner = row.ScopedOwner(provider.Signature.Arguments.ToArray(), Nominal, _universe.CoreType);
            if (owner.Origins[0].Definition != target.Owner.Definition) continue;
            var declaredOwner = target.Owner.Definition == definition && owner.Arguments.Length == 0 ? provider.Signature : owner;
            if (!declaredOwner.Equals(target.Owner.Signature)) continue;
            if (row.DeclarationMethodDef != 0
                ? target.Method.Module != definition.Module || target.Method.MetadataToken != row.DeclarationMethodDef
                : !SameMetadataSlotSignature(row.ScopedSignature(Nominal, _universe.CoreType), ScopedMethodSignature(target.Method)))
                continue;
            var method = definition.GetMethods(DeclaredInstanceSlots).Single(m => m.MetadataToken == row.BodyMethodDef);
            return new(provider, method);
        }
        return null;
    }

    IEnumerable<(MetadataInterfaceOwner Open, MetadataInterfaceOwner Closed)> MetadataClassFrames(MetadataInterfaceOwner start)
    {
        for (var open = OpenMetadataOwner(start.Definition); start != null;
             (open, start) = (MetadataBaseOwner(open), MetadataBaseOwner(start)))
            yield return (open, start);
    }

    IEnumerable<MetadataInterfaceOwner> OpenDirectInterfaces(MetadataInterfaceOwner provider, MetadataInterfaceOwner target)
    {
        var work = new Stack<(MetadataInterfaceOwner Open, MetadataInterfaceOwner Closed)>();
        var seen = new HashSet<(MetadataInterfaceOwner, MetadataInterfaceOwner)>();
        void Push(MetadataInterfaceOwner open, MetadataInterfaceOwner closed)
        {
            // Both enumerations read the same InterfaceImpl rows; only the
            // argument substitution differs.
            foreach (var edge in DirectInterfaceOwners(open).Zip(DirectInterfaceOwners(closed))) work.Push(edge);
        }
        Push(OpenMetadataOwner(provider.Definition), provider);
        while (work.TryPop(out var edge))
        {
            if (!seen.Add(edge)) continue;
            if (edge.Closed.Equals(target)) yield return edge.Open;
            Push(edge.Open, edge.Closed);
        }
    }

    IEnumerable<MethodInfo> NamedVirtualSlots(Type owner, string name, bool publicOnly = false) =>
        owner.GetMember(name, MemberTypes.Method, DeclaredInstanceSlots).OfType<MethodInfo>()
            .Where(method => method.IsVirtual && (!publicOnly || method.IsPublic));

    MetadataMethodSlot? ImplicitNativeInterfaceBody(MetadataInterfaceOwner provider, MetadataMethodSlot target)
    {
        foreach (var edge in OpenDirectInterfaces(provider, target.Owner))
        {
            var signature = ScopedMethodSignature(target.Method, edge);
            foreach (var parent in MetadataClassFrames(provider))
                foreach (var method in NamedVirtualSlots(parent.Open.Definition, target.Method.Name, publicOnly: true))
                    if (SameMetadataSlotSignature(ScopedMethodSignature(method, parent.Open), signature))
                        return new(parent.Closed, method);
        }
        return null;
    }

    MetadataMethodSlot? NativeReuseSlot(MetadataInterfaceOwner provider, MetadataMethodSlot inherited)
    {
        if (inherited.Method.IsFinal) return null;
        foreach (var method in NamedVirtualSlots(provider.Definition, inherited.Method.Name))
        {
            if ((method.Attributes & MethodAttributes.NewSlot) != 0) continue;
            var signature = ScopedMethodSignature(method);
            foreach (var parent in MetadataClassFrames(provider).Skip(1))
            {
                var previous = NamedVirtualSlots(parent.Open.Definition, method.Name).FirstOrDefault(candidate =>
                    !candidate.IsPrivate && SameMetadataSlotSignature(ScopedMethodSignature(candidate, parent.Open), signature));
                if (previous == null) continue;
                if (previous == inherited.Method && parent.Closed.Equals(inherited.Owner)) return new(provider, method);
                break; // an intervening NewSlot owns the matching signature
            }
        }
        return null;
    }

    internal bool NativeSlotHasBody(MetadataMethodSlot target, MetadataInterfaceOwner nativeBase,
        IReadOnlyList<MetadataInterfaceOwner> interfaces)
    {
        var interfaceSlot = target.Owner.Definition.IsInterface;
        MetadataMethodSlot? mapped = null;
        if (nativeBase != null)
        {
            foreach (var (_, provider) in MetadataClassFrames(nativeBase).Reverse())
            {
                if (!interfaceSlot && provider.Equals(target.Owner)) { mapped = target; continue; }
                if (DeclaredNativeSlotBody(provider, target) is { } explicitBody) { mapped = explicitBody; continue; }
                if (interfaceSlot && ImplicitNativeInterfaceBody(provider, target) is { } implicitBody)
                {
                    mapped = implicitBody;
                    continue;
                }
                if (mapped is { } inherited)
                    mapped = DeclaredNativeSlotBody(provider, inherited) ?? NativeReuseSlot(provider, inherited) ?? inherited;
            }
        }
        if (mapped is { } body) return !body.Method.IsAbstract;
        if (!interfaceSlot) return !target.Method.IsAbstract;

        // A more specific interface can implement or reabstract the selected
        // declaration. A default body on an unrelated slot is never a provider.
        var defaults = interfaces.Select(face => face.Equals(target.Owner) ? target : DeclaredNativeSlotBody(face, target))
            .OfType<MetadataMethodSlot>().ToArray();
        return defaults.Where(candidate => !defaults.Any(other => !candidate.Owner.Equals(other.Owner)
            && MetadataInterfaceAncestors([other.Owner]).Contains(candidate.Owner))).Take(2).ToArray()
            is [var selected] && !selected.Method.IsAbstract;
    }
}
