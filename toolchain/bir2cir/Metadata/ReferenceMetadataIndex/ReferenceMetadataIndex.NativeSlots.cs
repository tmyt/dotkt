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

    internal bool IsReabstractingNativeInterfaceBody(MethodInfo method) =>
        method.DeclaringType.IsInterface && method.IsAbstract && method.IsFinal
        && DeclaredMethodImpls(method.DeclaringType).Any(row => row.BodyMethodDef == method.MetadataToken);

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
            if (owner.Origins[0].Definition is not { } parent) continue;
            if (parent == definition && owner.Arguments.Length == 0) owner = provider.Signature;
            var declared = new MetadataInterfaceOwner(parent, owner);
            if (row.DeclarationMethodDef != 0)
            {
                if (!declared.Equals(target.Owner) || target.Method.Module != definition.Module
                    || target.Method.MetadataToken != row.DeclarationMethodDef) continue;
            }
            else
            {
                var signature = row.ScopedSignature(Nominal, _universe.CoreType);
                if (parent.IsInterface)
                {
                    if (!declared.Equals(target.Owner) || !SameMetadataSlotSignature(signature, ScopedMethodSignature(target.Method))) continue;
                }
                else if (ResolveClassMethodImplDeclaration(declared, row.Member, signature) != target) continue;
            }
            var method = definition.GetMethods(DeclaredInstanceSlots).Single(m => m.MetadataToken == row.BodyMethodDef);
            return new(provider, method);
        }
        return null;
    }

    // A class MemberRef may name an inherited method on an intermediate
    // TypeSpec. Decode the signature in that parent's open frame, and apply
    // the selected construction to the actual declaring edge independently.
    MetadataMethodSlot? ResolveClassMethodImplDeclaration(MetadataInterfaceOwner parent, string member,
        MethodSignature<NativeSignatureReader.ScopedType> signature)
    {
        foreach (var (open, closed) in MetadataClassFrames(parent))
            foreach (var method in NamedVirtualSlots(open.Definition, member))
                if (SameMetadataSlotSignature(ScopedMethodSignature(method, open), signature)) return new(closed, method);
        return null;
    }

    IEnumerable<(MetadataInterfaceOwner Open, MetadataInterfaceOwner Closed)> MetadataClassFrames(MetadataInterfaceOwner start)
    {
        for (var open = OpenMetadataOwner(start.Definition); start != null;
             (open, start) = (MetadataBaseOwner(open), MetadataBaseOwner(start)))
            yield return (open, start);
    }

    IEnumerable<MetadataInterfaceOwner> OpenDeclaredInterfaces(MetadataInterfaceOwner openProvider,
        MetadataInterfaceOwner provider, MetadataInterfaceOwner target)
    {
        var work = new Stack<(MetadataInterfaceOwner Open, MetadataInterfaceOwner Closed)>();
        var seen = new HashSet<(MetadataInterfaceOwner, MetadataInterfaceOwner)>();
        void Push(MetadataInterfaceOwner open, MetadataInterfaceOwner closed)
        {
            // Both enumerations read the same InterfaceImpl rows; only the
            // argument substitution differs.
            foreach (var edge in DirectInterfaceOwners(open).Zip(DirectInterfaceOwners(closed))) work.Push(edge);
        }
        Push(openProvider, provider);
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

    MetadataMethodSlot? ImplicitNativeInterfaceBody(MetadataInterfaceOwner provider, MetadataMethodSlot target, bool includeInheritedInterfaces)
    {
        var frames = MetadataClassFrames(provider).ToArray();
        foreach (var (open, closed) in includeInheritedInterfaces ? frames : frames.Take(1))
        foreach (var edge in OpenDeclaredInterfaces(open, closed, target.Owner))
        {
            var signature = ScopedMethodSignature(target.Method, edge);
            foreach (var parent in frames)
                foreach (var method in NamedVirtualSlots(parent.Open.Definition, target.Method.Name, publicOnly: true))
                    if (SameMetadataSlotSignature(ScopedMethodSignature(method, parent.Open), signature))
                        return new(parent.Closed, method);
        }
        return null;
    }

    MetadataMethodSlot? NativeReuseTarget(MetadataMethodSlot declaration)
    {
        if ((declaration.Method.Attributes & MethodAttributes.NewSlot) != 0) return null;
        var signature = ScopedMethodSignature(declaration.Method);
        foreach (var parent in MetadataClassFrames(declaration.Owner).Skip(1))
        {
            // CLR locates the parent virtual slot before checking access. A
            // private NewSlot cannot be skipped to credit a different ancestor.
            var previous = NamedVirtualSlots(parent.Open.Definition, declaration.Method.Name).FirstOrDefault(candidate =>
                SameMetadataSlotSignature(ScopedMethodSignature(candidate, parent.Open), signature));
            if (previous != null) return new(parent.Closed, previous);
        }
        return null;
    }

    MetadataMethodSlot NativeClassSlotRoot(MetadataMethodSlot method)
    {
        while (NativeReuseTarget(method) is { Method.IsFinal: false } previous) method = previous;
        return method;
    }

    MetadataMethodSlot? NativeReuseSlot(MetadataInterfaceOwner provider, MetadataMethodSlot inherited)
    {
        if (inherited.Method.IsFinal) return null;
        var root = NativeClassSlotRoot(inherited);
        foreach (var method in NamedVirtualSlots(provider.Definition, inherited.Method.Name))
        {
            var slot = new MetadataMethodSlot(provider, method);
            if (NativeClassSlotRoot(slot).Equals(root)) return slot;
        }
        return null;
    }

    internal bool NativeSlotHasBody(MetadataMethodSlot target, MetadataInterfaceOwner nativeBase,
        IReadOnlyList<MetadataInterfaceOwner> interfaces)
    {
        var interfaceSlot = target.Owner.Definition.IsInterface;
        MetadataMethodSlot? mapped = null;
        var declarations = new List<MetadataMethodSlot>();
        if (!interfaceSlot) target = NativeClassSlotRoot(target);
        if (nativeBase != null)
        {
            foreach (var (_, provider) in MetadataClassFrames(nativeBase).Reverse())
            {
                if (!interfaceSlot && provider.Equals(target.Owner)) { mapped = target; declarations.Add(target); continue; }
                if (!interfaceSlot && mapped is null) continue;
                var explicitBody = DeclaredNativeSlotBody(provider, target)
                    ?? declarations.Select(declaration => DeclaredNativeSlotBody(provider, declaration)).FirstOrDefault(body => body != null);
                if (interfaceSlot && explicitBody == null && (mapped == null || DirectInterfaceOwners(provider).Contains(target.Owner))
                    && ImplicitNativeInterfaceBody(provider, target, includeInheritedInterfaces: mapped == null) is { } implicitBody)
                {
                    mapped = implicitBody;
                    continue;
                }
                if (mapped is { } inherited)
                {
                    var reuse = NativeReuseSlot(provider, inherited);
                    if (reuse != null && !interfaceSlot) declarations.Add(reuse.Value);
                    mapped = explicitBody ?? DeclaredNativeSlotBody(provider, inherited) ?? reuse ?? inherited;
                }
                else mapped = explicitBody;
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
