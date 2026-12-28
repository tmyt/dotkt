using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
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
        var module = _snapshot.Universe.ModuleMetadata(method.Module);
        return NativeSignatureReader.DeclarationWithIdentity(module, MetadataTokens.EntityHandle(method.MetadataToken),
            owner?.Signature.Arguments.ToArray() ?? [],
            (scope, name) => LinkedSlotType(ScopedDefinition(method.DeclaringType, module, scope, name)), _snapshot.Universe.CoreType);
    }

    internal Type LinkedSlotType(Type definition)
    {
        if (definition == null) return null;
        var scope = definition.Assembly.GetName().Name;
        if (LinkAssemblyName(scope) == scope) return definition;
        // Project this selected reference declaration before comparing it to
        // a physical MethodImpl signature. Native TypeDefs stay unchanged.
        var physical = (TypeNode.Fqn)ClrDeclarationMatching.PhysicalTypeOf(this, null, definition, null, scoped: true);
        return physical.DeclarationAssembly is { } linked ? ResolvePhysicalMemberOwner(physical, linked) : DefinitionOf(physical);
    }

    static bool SameMetadataSlotSignature(MethodSignature<NativeSignatureReader.ScopedType> left,
        MethodSignature<NativeSignatureReader.ScopedType> right) => left.Header == right.Header
        && left.GenericParameterCount == right.GenericParameterCount && left.RequiredParameterCount == right.RequiredParameterCount
        && left.ReturnType.Equals(right.ReturnType) && left.ParameterTypes.SequenceEqual(right.ParameterTypes);

    bool MatchesMetadataSlotSignature(MethodInfo method, MetadataInterfaceOwner owner,
        MethodSignature<NativeSignatureReader.ScopedType> wanted) =>
        HasMethodPrefix(method, wanted.GenericParameterCount, wanted.ParameterTypes.Length, wanted.Header)
        && SameMetadataSlotSignature(ScopedMethodSignature(method, owner), wanted);

    bool HasMethodPrefix(MethodInfo method, int genericArity, int parameterCount, SignatureHeader? required = null)
    {
        var module = _snapshot.Universe.ModuleMetadata(method.Module);
        var row = module.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(method.MetadataToken));
        var prefix = module.GetBlobReader(row.Signature);
        var header = prefix.ReadSignatureHeader();
        if (required.HasValue && header != required.Value) return false;
        var arity = header.IsGeneric ? prefix.ReadCompressedInteger() : 0;
        return arity == genericArity && prefix.ReadCompressedInteger() == parameterCount;
    }

    internal bool IsSelectedNativeSlotSignature(BirMemberReference reference, MethodInfo declaration)
    {
        if (!reference.ParameterTypes.HasValue || !reference.ReturnType.HasValue || !reference.GenericArity.HasValue
            || !HasMethodPrefix(declaration, reference.GenericArity.Value, reference.ParameterTypes.Value.Length)) return false;
        MethodSignature<NativeSignatureReader.ScopedType> signature;
        try { signature = ScopedMethodSignature(declaration); }
        // An unrepresentable candidate cannot match a persisted method signature.
        catch (NativeSignatureReader.UnrepresentableArrayShape) { return false; }
        NativeSignatureReader.ScopedType Link(TypeNode type) => NativeSignatureReader.ScopedType.Bind(
            BirTypeLowering.CanonicalPhysicalSlotType(type), leaf => LinkedSlotType(LinkedSlotDefinition(leaf)), NominalNativeSlot);
        return signature.ReturnType.Equals(Link(reference.ReturnType.Value))
            && signature.ParameterTypes.SequenceEqual(reference.ParameterTypes.Value.Select(Link));
    }

    internal bool IsSelectedMethodImplOperand(BirMemberReference reference, MethodInfo declaration)
    {
        if (reference.Kind.OrDefault() is not (MemberRefNode.Kinds.Method or MemberRefNode.Kinds.PropertyAccessor or MemberRefNode.Kinds.EventAccessor)
            || !reference.GenericArity.HasValue
            || reference.DeclaringType.OrDefault() is not TypeNode.Fqn owner
            || reference.Assembly.OrDefault() is not { } scope
            || ResolvePhysicalMemberOwner(owner, scope) is not { } definition) return false;
        bool Matches(MethodInfo method) => method.DeclaringType == definition && MatchesLinkedMethod(reference, method);
        return Matches(declaration) || PhysicalTwinOf(declaration) is { } twin && Matches(twin);
    }

    bool MatchesLinkedMethod(BirMemberReference reference, MethodInfo method) =>
        method.Name == reference.Name.OrDefault()
        && ClrMemberReferences.ConventionOf(method) == reference.CallingConvention.OrDefault()
        && IsSelectedNativeSlotSignature(reference, method);

    internal MethodInfo CheckLinkedMethod(BirMemberReference reference, string identity, string nativeKey)
    {
        if (reference.DeclaringType.OrDefault() is not TypeNode.Fqn owner
            || ResolvePhysicalMemberOwner(owner, reference.Assembly.OrDefault()) is not { } definition) return null;
        MethodInfo selected;
        if (identity == null)
            selected = ClrDeclarationMatching.DeclaredForNativeKey(this, definition, nativeKey);
        else if (TryReadSourceMethod(identity, out var binding))
            selected = SelectedReferenceMethod(binding);
        else if (IsSeparateShippedImage(definition.Assembly))
        {
            var referenceModule = _snapshot.Universe.Assemblies.Single(a => a.GetName().Name == CompileStdlibName).ManifestModule;
            selected = (MethodInfo)ReadSelectedMember(referenceModule, MemberTypes.Method, PublishedToken(referenceModule, identity));
        }
        else
            selected = TryPublishedMethodDefinition(definition, identity, out binding) ? SelectedReferenceMethod(binding) : null;
        return selected != null && IsSelectedMethodImplOperand(reference, selected) ? selected : null;
    }

    // Decode an already linked MethodDef, including return type and modifiers.
    // A miss must not try a different owner, inherited method or overload.
    internal MethodInfo ResolveSelectedMethod(BirMemberReference reference)
    {
        if (!reference.GenericArity.HasValue || reference.DeclaringType.OrDefault() is not TypeNode.Fqn owner
            || ResolvePhysicalMemberOwner(owner, reference.Assembly.OrDefault()) is not { } definition) return null;
        return definition.GetMethods(MemberProbeFlags).SingleOrDefault(method => MatchesLinkedMethod(reference, method));
    }

    // Match the declaration of a real MethodImpl row, before examining its body.
    // A MemberRef signature belongs to its referenced owner's open frame, not
    // the provider's frame or the closed application in the caller.
    MetadataInterfaceOwner NativeMethodImplOwner(MetadataInterfaceOwner provider,
        NativeImplementationDeclaration row)
    {
        var definition = provider.Definition;
        var module = _snapshot.Universe.ModuleMetadata(definition.Module);
        var owner = row.ScopedOwner(provider.Signature.Arguments.ToArray(),
            (scope, name) => ScopedDefinition(definition, module, scope, name), _snapshot.Universe.CoreType);
        if (owner.Origins[0].Definition is not { } parent) return null;
        return new(parent, parent == definition && owner.Arguments.Length == 0 ? provider.Signature : owner);
    }

    MethodSignature<NativeSignatureReader.ScopedType>? NativeMethodImplMemberRefSignature(Type provider,
        NativeImplementationDeclaration row)
    {
        if (row.DeclarationMethodDef != 0) return null;
        var module = _snapshot.Universe.ModuleMetadata(provider.Module);
        return row.ScopedSignature((scope, name) => ScopedDefinition(provider, module, scope, name), _snapshot.Universe.CoreType);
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

    // The trusted stdlib value-member annotation defines a slot in the
    // selected output ABI. This is the only name-based selection for it.
    internal MetadataMethodSlot? PhysicalValueSlot(string name, string member)
    {
        var definition = !_snapshot.MetadataBuild && _snapshot.Universe.PhysicalStdlib is { } shipped ? shipped.GetType(name, throwOnError: true)
            : ResolveRefTypeIn(name, DotKt.Toolchain.ManagedReferenceCatalog.StdlibAssemblyName(_snapshot.MetadataBuild));
        if (definition == null) return null;
        var method = definition.GetMethods(DeclaredInstanceSlots).Single(candidate => candidate.Name == member);
        return new(OpenMetadataOwner(definition), method);
    }

    internal MetadataMethodSlot? DeclaredValueSlotBody(TypeNode.Fqn provider, MetadataMethodSlot slot) =>
        LinkedSlotType(ClrMemberResolution.ResolveOwnerType(provider, this)) is { } definition
            ? DeclaredNativeSlotBody(MetadataInterfaceRoot(definition, provider.Args ?? []), slot) : null;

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

    internal TypeNode.Fqn UniqueInterfaceApplication(Type receiver, Type declaration, TypeNode[] arguments)
    {
        var providers = MetadataClassFrames(MetadataInterfaceRoot(receiver, arguments)).Select(frame => frame.Closed);
        var matches = MetadataInterfaceAncestors(providers).Where(edge => edge.Definition == declaration).Take(2).ToArray();
        return matches.Length switch {
            0 => null,
            1 => matches[0].Owner,
            _ => throw new InvalidOperationException(
                $"bir2cir: '{receiver}' reaches '{declaration}' through multiple declaring applications; retain the selected application"),
        };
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

    MetadataMethodSlot? ImplicitNativeInterfaceBody(MetadataInterfaceOwner openProvider, MetadataInterfaceOwner provider,
        MetadataMethodSlot target, IReadOnlyList<MetadataInterfaceOwner> declaredEdges, bool firstIntroduction)
    {
        foreach (var edge in declaredEdges)
        {
            var signature = ScopedMethodSignature(target.Method, edge);
            // Compare in the implementing class's open frame, but return
            // the selected declaration in the caller's closed application.
            for (var (open, closed) = (openProvider, provider); open != null && closed != null;
                 (open, closed) = (MetadataBaseOwner(open), MetadataBaseOwner(closed)))
            {
                foreach (var method in NamedVirtualSlots(open.Definition, target.Method.Name, publicOnly: true))
                    if (SameMetadataSlotSignature(ScopedMethodSignature(method, open), signature))
                        return new(closed, method);
                if (!firstIntroduction) break;
            }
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
            || TypeKeyOf(face) is { } faceKey && IsKotlinAbiType(faceKey))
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
            var reader = _snapshot.Universe.ModuleMetadata(slot.Method.Module);
            var method = reader.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.Handle(slot.Method.MetadataToken));
            return method.GetGenericParameters().Select(reader.GetGenericParameter).OrderBy(parameter => parameter.Index)
                .Select(parameter => (parameter.Attributes, parameter.GetConstraints().Select(handle =>
                    ReadScopedOwner(slot.Owner, reader, reader.GetGenericParameterConstraint(handle).Type)).ToHashSet())).ToArray();
        }
        var a = Frame(left); var b = Frame(right);
        return a.Length == b.Length && a.Zip(b).All(pair => pair.First.Flags == pair.Second.Flags
            && pair.First.Constraints.SetEquals(pair.Second.Constraints));
    }

    internal bool UsesInheritedNativeBodyForNewInterface(TypeNode.Fqn baseType, TypeNode.Fqn body, MethodInfo bodyMethod,
        TypeNode.Fqn face, MethodInfo slot)
    {
        if (ClrMemberResolution.ResolveOwnerType(baseType, this) is not { IsInterface: false } root
            || ClrMemberResolution.ResolveOwnerType(body, this) is not { IsInterface: false } declaring
            || BindNativeInterfaceSlot(face, slot) is not { } target) return false;
        var inherited = NewlyIntroducedNativeInterfaceBody(MetadataInterfaceRoot(root, baseType.Args ?? []), target);
        return IsSelectedNativeBody(inherited, declaring, body.Args ?? [], bodyMethod);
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
        if (BindNativeInterfaceSlot(face, slot) is not { } target) return false;
        return IsSelectedNativeBody(InheritedNativeInterfaceMap(definition, receiver.Args ?? [], target, out _),
            selected.DeclaringType, selectedOwner.Args ?? [], selected);
    }

    // The incoming face can be a descendant of the method's declaring
    // interface. Recover that exact TypeSpec, never apply the descendant's
    // argument vector directly to the ancestor's MethodDef.
    internal MetadataMethodSlot? BindNativeInterfaceSlot(TypeNode.Fqn face, MethodInfo slot)
    {
        if (slot == null || !slot.DeclaringType.IsInterface
            || DefinitionOf(face) is not { IsInterface: true } definition) return null;
        var owner = MetadataInterfaceRoot(definition, face.Args ?? []);
        if (definition == slot.DeclaringType) return new(owner, slot);
        return MetadataInterfaceAncestors([owner]).Where(edge => edge.Definition == slot.DeclaringType)
            .Distinct().Take(2).ToArray() is [var reached] ? new(reached, slot) : null;
    }

    MetadataMethodSlot? InheritedNativeInterfaceMap(Type definition, TypeNode[] arguments, MetadataMethodSlot target,
        out bool explicitMap) =>
        MappedNativeSlotBody(target, MetadataInterfaceRoot(definition, arguments), interfaceSlot: true, out explicitMap);

    bool IsSelectedNativeBody(MetadataMethodSlot? mapped, Type declaring, TypeNode[] arguments, MethodInfo body) =>
        mapped is { } selected && body != null && selected.Method.Module == body.Module
        && selected.Method.MetadataToken == body.MetadataToken
        && selected.Owner.Equals(MetadataInterfaceRoot(declaring, arguments));

    internal bool HasInheritedNativeInterfaceMap(TypeNode.Fqn receiver, MetadataMethodSlot target, bool explicitOnly = false) =>
        ClrMemberResolution.ResolveOwnerType(receiver, this) is { IsInterface: false } definition
        && InheritedNativeInterfaceMap(definition, receiver.Args ?? [], target, out var explicitMap) != null
        && (!explicitOnly || explicitMap);

    internal bool InheritsNativeInterfaceBody(TypeNode.Fqn receiver, TypeNode.Fqn body, MethodInfo bodyMethod,
        MetadataMethodSlot target)
    {
        if (ClrMemberResolution.ResolveOwnerType(receiver, this) is not { IsInterface: false } definition
            || ClrMemberResolution.ResolveOwnerType(body, this) is not { IsInterface: false } declaring) return false;
        return IsSelectedNativeBody(InheritedNativeInterfaceMap(definition, receiver.Args ?? [], target, out _),
            declaring, body.Args ?? [], bodyMethod);
    }

    internal MetadataMethodSlot? NativeInterfaceBaseTarget(TypeNode.Fqn receiver, MetadataMethodSlot target)
    {
        if (ClrMemberResolution.ResolveOwnerType(receiver, this) is not { IsInterface: false } definition) return null;
        var root = MetadataInterfaceRoot(definition, receiver.Args ?? []);
        var frames = MetadataClassFrames(root).Select(frame => frame.Closed).ToArray();
        var selected = MappedNativeSlotBody(target, root, interfaceSlot: true, out _)
            ?? NativeDefaultSlotBody(target, MetadataInterfaceAncestors(frames));
        return selected is { Method: { IsAbstract: false } method }
            && (method.IsPublic || !method.DeclaringType.IsInterface && (method.IsFamily || method.IsFamilyOrAssembly))
            ? selected : null;
    }

    MetadataMethodSlot? MappedNativeSlotBody(MetadataMethodSlot target, MetadataInterfaceOwner nativeBase,
        bool interfaceSlot, out bool explicitMap)
    {
        MetadataMethodSlot? mapped = null;
        var inheritedEdges = new HashSet<MetadataInterfaceOwner>();
        var baseFrames = new List<MetadataInterfaceOwner>();
        explicitMap = false;
        var declarations = new List<MetadataMethodSlot>();
        if (nativeBase != null)
        {
            foreach (var (open, provider) in MetadataClassFrames(nativeBase).Reverse())
            {
                if (!interfaceSlot && provider.Equals(target.Owner)) { mapped = target; declarations.Add(target); continue; }
                if (!interfaceSlot && mapped is null) continue;
                var explicitBody = DeclaredNativeSlotBody(provider, target)
                    ?? declarations.Select(declaration => DeclaredNativeSlotBody(provider, declaration)).FirstOrDefault(body => body != null);
                if (interfaceSlot)
                {
                    var firstIntroduction = inheritedEdges.Count == 0 && mapped is null;
                    var declaredEdges = OpenDeclaredInterfaces(open, provider, target.Owner).ToArray();
                    // A slot with no class MethodDef is either supplied by a
                    // default body or still vacant. Only the vacant inherited
                    // slot may acquire a new implicit body without an InterfaceImpl.
                    var applicableEdges = declaredEdges.Length != 0 ? declaredEdges
                        : mapped is null && inheritedEdges.Count != 0
                            && NativeDefaultSlotBody(target, MetadataInterfaceAncestors(baseFrames)) is not { Method.IsAbstract: false }
                            ? inheritedEdges.ToArray() : [];
                    inheritedEdges.UnionWith(declaredEdges);
                    baseFrames.Add(provider);
                    if (explicitBody != null) explicitMap = true;
                    if (explicitBody == null
                        && ImplicitNativeInterfaceBody(open, provider, target, applicableEdges, firstIntroduction) is { } implicitBody)
                    {
                        mapped = implicitBody;
                        explicitMap = false;
                        continue;
                    }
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
        if (MappedNativeSlotBody(target, nativeBase, interfaceSlot, out _) is { } body) return !body.Method.IsAbstract;
        if (!interfaceSlot) return !target.Method.IsAbstract;
        if (nativeBase != null && NewlyIntroducedNativeInterfaceBody(nativeBase, target) is not null) return true;
        return NativeDefaultSlotBody(target, interfaces) is { Method.IsAbstract: false };
    }

    internal MetadataMethodSlot NativeClassSuperBody(MetadataMethodSlot target, MetadataInterfaceOwner qualifier) =>
        MappedNativeSlotBody(NativeClassSlotRoot(target), qualifier, interfaceSlot: false, out _)
        ?? throw new InvalidOperationException($"Class '{qualifier.Definition}' does not inherit selected CLR slot '{target.Method}'");

    // A local subclass starts with its referenced base's actual CLR dispatch
    // map. Only the metadata slot resolver can attest the body of these slots;
    // the Kotlin source override chain may go through a different MethodDef.
    internal IEnumerable<(MetadataMethodSlot Slot, MethodInfo[] ClassSlots)> InheritedNativeResultSlots(TypeNode.Fqn baseType,
        IReadOnlySet<MethodInfo> selected)
    {
        if (LinkedSlotDefinition(baseType) is not { IsInterface: false } definition) yield break;
        var root = MetadataInterfaceRoot(definition, baseType.Args ?? []);
        var frames = MetadataClassFrames(root).Select(frame => frame.Closed).ToArray();
        var shapes = selected.Select(method => (Arity: method.GetGenericArguments().Length,
            Parameters: method.GetParameters().Length)).ToHashSet();
        bool Native(Type type) => !IsDotKtEmittedAssembly(type.Assembly);
        foreach (var face in MetadataInterfaceAncestors(frames).Where(face => Native(face.Definition)))
        foreach (var method in face.Definition.GetMethods(DeclaredInstanceSlots).Where(method => method.IsVirtual
            && shapes.Any(shape => HasMethodPrefix(method, shape.Arity, shape.Parameters))))
        {
            var slot = new MetadataMethodSlot(face, method);
            if (MappedNativeSlotBody(slot, root, interfaceSlot: true, out _) is { Method.IsFinal: false } body
                && Lineage(body) is { } chain && chain.Any(selected.Contains))
                yield return (slot, chain);
        }
        foreach (var frame in frames)
        foreach (var method in selected.Where(method => method.DeclaringType == frame.Definition))
        {
            var slot = NativeClassSlotRoot(new(frame, method));
            if (!Native(slot.Owner.Definition)) continue;
            if (MappedNativeSlotBody(slot, root, interfaceSlot: false, out _) is { Method.IsFinal: false } body)
                yield return (slot, Lineage(body).Append(slot.Method).Distinct().ToArray());
        }

        MethodInfo[] Lineage(MetadataMethodSlot body)
        {
            var methods = new List<MethodInfo> { body.Method };
            while (NativeReuseTarget(body) is { Method.IsFinal: false } parent)
            {
                methods.Add(parent.Method);
                body = parent;
            }
            return methods.ToArray();
        }
    }

    MetadataMethodSlot? NativeDefaultSlotBody(MetadataMethodSlot target, IEnumerable<MetadataInterfaceOwner> interfaces)
    {
        // A more specific interface can implement or reabstract the selected
        // declaration. A default body on an unrelated slot is never a provider.
        var defaults = interfaces.Select(face => face.Equals(target.Owner) ? target : DeclaredNativeSlotBody(face, target))
            .OfType<MetadataMethodSlot>().ToArray();
        return defaults.Where(candidate => !defaults.Any(other => !candidate.Owner.Equals(other.Owner)
            && MetadataInterfaceAncestors([other.Owner]).Contains(candidate.Owner))).Take(2).ToArray()
            is [var selected] ? selected : null;
    }
}
