using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using static ReferenceMetadataReader;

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

    bool MatchesMetadataSlotSignature(MethodInfo method, MetadataInterfaceOwner owner,
        MethodSignature<NativeSignatureReader.ScopedType> wanted)
    {
        var module = _universe.ModuleMetadata(method.Module);
        var row = module.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(method.MetadataToken));
        var prefix = module.GetBlobReader(row.Signature);
        var header = prefix.ReadSignatureHeader();
        if (header != wanted.Header) return false;
        var arity = header.IsGeneric ? prefix.ReadCompressedInteger() : 0;
        return arity == wanted.GenericParameterCount && prefix.ReadCompressedInteger() == wanted.ParameterTypes.Length
            && SameMetadataSlotSignature(ScopedMethodSignature(method, owner), wanted);
    }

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
    MetadataInterfaceOwner NativeMethodImplOwner(MetadataInterfaceOwner provider,
        NativeImplementationDeclaration row)
    {
        var definition = provider.Definition;
        var module = _universe.ModuleMetadata(definition.Module);
        var owner = row.ScopedOwner(provider.Signature.Arguments.ToArray(),
            (scope, name) => ScopedDefinition(definition, module, scope, name), _universe.CoreType);
        if (owner.Origins[0].Definition is not { } parent) return null;
        return new(parent, parent == definition && owner.Arguments.Length == 0 ? provider.Signature : owner);
    }

    MethodSignature<NativeSignatureReader.ScopedType>? NativeMethodImplMemberRefSignature(Type provider,
        NativeImplementationDeclaration row)
    {
        if (row.DeclarationMethodDef != 0) return null;
        var module = _universe.ModuleMetadata(provider.Module);
        return row.ScopedSignature((scope, name) => ScopedDefinition(provider, module, scope, name), _universe.CoreType);
    }

    bool MatchesMethodImplDeclaration(Type provider, NativeImplementationDeclaration row, MethodInfo method,
        MethodSignature<NativeSignatureReader.ScopedType>? signature) => row.DeclarationMethodDef != 0
        ? method.Module == provider.Module && method.MetadataToken == row.DeclarationMethodDef
        : SameMetadataSlotSignature(signature!.Value, ScopedMethodSignature(method));

    internal MetadataMethodSlot? DeclaredNativeSlotBody(MetadataInterfaceOwner provider, MetadataMethodSlot target)
    {
        var definition = provider.Definition;
        foreach (var row in DeclaredMethodImpls(definition))
        {
            if (row.Member != target.Method.Name || row.BodyMethodDef == 0) continue;
            if (NativeMethodImplOwner(provider, row) is not { } declared) continue;
            var signature = NativeMethodImplMemberRefSignature(definition, row);
            if (declared.Definition.IsInterface || row.DeclarationMethodDef != 0)
            {
                if (!declared.Equals(target.Owner) || !MatchesMethodImplDeclaration(definition, row, target.Method, signature))
                    continue;
            }
            else if (ResolveClassMethodImplDeclaration(declared, row.Member, signature!.Value) != target) continue;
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

    // This interface is first introduced by a class in the compilation, so
    // there is no inherited InterfaceImpl to look up. Compare the physical
    // declarations as they appear in that class's frame, not their Kotlin
    // parameter images. An existing map must still go through its own rules.
    MetadataMethodSlot? NewlyIntroducedNativeInterfaceBody(MetadataInterfaceOwner nativeBase, MetadataMethodSlot target)
    {
        var face = target.Owner.Definition;
        if (!face.IsInterface || !target.Method.IsPublic || !target.Method.IsVirtual
            || ScopedOwnerMetadata(face.Assembly.GetName().Name)?.DotKtOwners.Contains(StripGenericArity(DottedFqn(face.FullName))) == true)
            return null;
        var frames = MetadataClassFrames(nativeBase).Select(frame => frame.Closed).ToArray();
        if (frames.Any(frame => MetadataInterfaceAncestors([frame]).Contains(target.Owner))) return null;
        var wanted = ScopedMethodSignature(target.Method, target.Owner);
        MetadataMethodSlot? selected = null, root = null;
        foreach (var frame in frames)
        foreach (var method in NamedVirtualSlots(frame.Definition, target.Method.Name, publicOnly: true))
        {
            if (!MatchesMetadataSlotSignature(method, frame, wanted)) continue;
            var body = new MetadataMethodSlot(frame, method);
            var bodyRoot = NativeClassSlotRoot(body);
            // Several declarations in an override chain are one virtual slot.
            // Distinct slots can converge after instantiation. Declaration
            // depth does not prove which one the runtime would select.
            if (root is { } previous && previous != bodyRoot) return null;
            if (frames.TakeWhile(provider => !provider.Equals(frame)).Any(provider =>
                    DeclaredNativeSlotBody(provider, body) is not null)) return null;
            selected ??= body;
            root = bodyRoot;
        }
        return selected is { Method.IsAbstract: false } concrete && SameNativeMethodConstraints(concrete, target)
            ? concrete : null;
    }

    bool SameNativeMethodConstraints(MetadataMethodSlot left, MetadataMethodSlot right)
    {
        if (!left.Method.IsGenericMethod && !right.Method.IsGenericMethod) return true;
        (GenericParameterAttributes Flags, HashSet<NativeSignatureReader.ScopedType> Constraints)[] Frame(MetadataMethodSlot slot)
        {
            var reader = _universe.ModuleMetadata(slot.Method.Module);
            var method = reader.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(slot.Method.MetadataToken));
            return method.GetGenericParameters().Select(reader.GetGenericParameter).OrderBy(parameter => parameter.Index)
                .Select(parameter => (parameter.Attributes, parameter.GetConstraints().Select(handle =>
                    ReadScopedOwner(slot.Owner, reader, reader.GetGenericParameterConstraint(handle).Type)).ToHashSet())).ToArray();
        }
        var a = Frame(left); var b = Frame(right);
        return a.Length == b.Length && a.Zip(b).All(pair => pair.First.Flags == pair.Second.Flags
            && pair.First.Constraints.SetEquals(pair.Second.Constraints));
    }

    internal bool UsesInheritedNativeBodyForNewInterface(TypeNode.Fqn baseType, TypeNode.Fqn body, int token,
        TypeNode.Fqn face, MethodInfo slot)
    {
        if (ClrMemberResolution.ResolveOwnerType(baseType, this) is not { IsInterface: false } root
            || ClrMemberResolution.ResolveOwnerType(body, this) is not { IsInterface: false } declaring
            || ClrMemberResolution.ResolveOwnerType(face, this) != slot.DeclaringType) return false;
        var target = new MetadataMethodSlot(MetadataInterfaceRoot(slot.DeclaringType, face.Args ?? []), slot);
        var inherited = NewlyIntroducedNativeInterfaceBody(MetadataInterfaceRoot(root, baseType.Args ?? []), target);
        return IsSelectedNativeBody(inherited, declaring, body.Args ?? [], token);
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
                MatchesMetadataSlotSignature(candidate, parent.Open, signature));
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

    // Reuse the same CLR slot map when a caller has already selected a
    // MethodDef and needs to prove that interface dispatch enters that slot.
    internal bool NativeInterfaceMapsTo(TypeNode.Fqn receiver, MethodInfo slot, TypeNode.Fqn face,
        MethodInfo selected, TypeNode.Fqn selectedOwner)
    {
        var definition = ResolveSelectedType(receiver);
        return IsSelectedNativeBody(InheritedNativeInterfaceMap(definition, receiver.Args ?? [], slot, face.Args ?? []),
            selected.DeclaringType, selectedOwner.Args ?? [], selected.MetadataToken);
    }

    // The MethodDef owns the interface identity. Only the declaring
    // application's arguments come from the lowered interface edge.
    MetadataMethodSlot? InheritedNativeInterfaceMap(Type definition, TypeNode[] arguments, MethodInfo slot, TypeNode[] slotArguments)
    {
        var target = new MetadataMethodSlot(MetadataInterfaceRoot(slot.DeclaringType, slotArguments), slot);
        return MappedNativeSlotBody(target, MetadataInterfaceRoot(definition, arguments), interfaceSlot: true);
    }

    bool IsSelectedNativeBody(MetadataMethodSlot? mapped, Type declaring, TypeNode[] arguments, int token) =>
        mapped is { } selected && selected.Method.Module == declaring.Module && selected.Method.MetadataToken == token
        && selected.Owner.Equals(MetadataInterfaceRoot(declaring, arguments));

    internal bool HasInheritedNativeInterfaceMap(TypeNode.Fqn receiver, MethodInfo slot, TypeNode[] slotArguments) =>
        slot.DeclaringType.IsInterface
        && ClrMemberResolution.ResolveOwnerType(receiver, this) is { IsInterface: false } definition
        && InheritedNativeInterfaceMap(definition, receiver.Args ?? [], slot, slotArguments) != null;

    internal bool InheritsNativeInterfaceBody(TypeNode.Fqn receiver, TypeNode.Fqn body, int token,
        MethodInfo slot, TypeNode[] slotArguments)
    {
        if (!slot.DeclaringType.IsInterface
            || ClrMemberResolution.ResolveOwnerType(receiver, this) is not { IsInterface: false } definition
            || ClrMemberResolution.ResolveOwnerType(body, this) is not { IsInterface: false } declaring) return false;
        return IsSelectedNativeBody(InheritedNativeInterfaceMap(definition, receiver.Args ?? [], slot, slotArguments),
            declaring, body.Args ?? [], token);
    }

    MetadataMethodSlot? MappedNativeSlotBody(MetadataMethodSlot target, MetadataInterfaceOwner nativeBase, bool interfaceSlot)
    {
        MetadataMethodSlot? mapped = null;
        var declarations = new List<MetadataMethodSlot>();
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
        return mapped;
    }

    internal bool NativeSlotHasBody(MetadataMethodSlot target, MetadataInterfaceOwner nativeBase,
        IReadOnlyList<MetadataInterfaceOwner> interfaces)
    {
        var interfaceSlot = target.Owner.Definition.IsInterface;
        if (!interfaceSlot) target = NativeClassSlotRoot(target);
        if (MappedNativeSlotBody(target, nativeBase, interfaceSlot) is { } body) return !body.Method.IsAbstract;
        if (!interfaceSlot) return !target.Method.IsAbstract;
        if (nativeBase != null && NewlyIntroducedNativeInterfaceBody(nativeBase, target) is not null) return true;

        // A more specific interface can implement or reabstract the selected
        // declaration. A default body on an unrelated slot is never a provider.
        var defaults = interfaces.Select(face => face.Equals(target.Owner) ? target : DeclaredNativeSlotBody(face, target))
            .OfType<MetadataMethodSlot>().ToArray();
        return defaults.Where(candidate => !defaults.Any(other => !candidate.Owner.Equals(other.Owner)
            && MetadataInterfaceAncestors([other.Owner]).Contains(candidate.Owner))).Take(2).ToArray()
            is [var selected] && !selected.Method.IsAbstract;
    }
}
