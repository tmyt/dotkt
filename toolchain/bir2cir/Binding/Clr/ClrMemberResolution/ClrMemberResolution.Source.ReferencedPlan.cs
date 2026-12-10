using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;

static partial class ClrMemberResolution
{
    sealed record ReferencedCallInput(string Kind, TypeNode Owner, string Name, TypeNode[] Signature,
        int MethodArity, string Identity, bool AlreadyBound, TypeNode[] SourceSignature,
        string PropertyName, string PropertyKind, string Prop, bool Super, string NativeMethodKey = null);

    sealed record ReferencedCallPlan(bool ClearIdentity = false, bool PropertySelected = false,
        string PropertyName = null, string PropertyKind = null, string PhysicalName = null, bool SetVirtual = false,
        TypeNode[] Signature = null, MemberRefNode Reference = null, MethodInfo Declaration = null,
        TypeNode[] DelegateOwnerArguments = null, bool IdentityBound = false, bool StampReturn = false);

    // Initial binding of a compiler-authored operation. Its producer owns
    // the provider and signature; the resulting reference owns later linking.
    internal static BirMemberReference BindGeneratedStatic(ReferenceMetadataIndex refs, TypeNode.Fqn owner,
        string name, int arity, TypeNode[] signature)
        => BindGeneratedStatic(refs, owner, name, arity, signature, out _);

    internal static BirMemberReference BindGeneratedStatic(ReferenceMetadataIndex refs, TypeNode.Fqn owner,
        string name, int arity, TypeNode[] signature, out MethodInfo method)
    {
        if (owner.DeclarationAssembly == null)
            throw new InvalidOperationException($"Generated operation '{owner.Name}.{name}' has no selected provider");
        if (!refs.TryResolveStaticMemberSignature(owner, name, arity, true, signature, out method, out var declaring))
            throw new InvalidOperationException($"Generated operation '{owner.Name}.{name}' has no declaration in '{owner.DeclarationAssembly}'");
        return BirMemberReference.FromPhysical(MemberRefOf(null, refs, method, MemberRefNode.Kinds.Method, declaring, owner.Args));
    }

    // This is the same final selector for the owning stage and the genuine
    // later physical DOM consumers. Readers/writers own transport, not matching.
    static ReferencedCallPlan PlanReferencedCall(ReferencedCallInput call, string context,
        ReferenceMetadataIndex refs, IReadOnlySet<string> localTypes, IReadOnlySet<string> externalCanonicalTypes,
        IReadOnlySet<string> localDeclarationIds)
    {
        if (call.AlreadyBound || call.Owner is not TypeNode.Fqn owner || call.Name == null || call.Signature == null)
            return new();
        // Local current declarations outrank a shipped twin. A referenced ID
        // temporarily carried by an inline/local wrapper must not cross onto
        // the local declaration-allocation axis.
        if (owner.DeclarationAssembly == null && localTypes.Contains(owner.Name) && !externalCanonicalTypes.Contains(owner.Name))
            return new(ClearIdentity: call.Identity != null && !localDeclarationIds.Contains(call.Identity));
        if (call.Identity != null && localDeclarationIds.Contains(call.Identity)) return new();
        var isStatic = call.Kind is "callStatic" or "newDelegate";
        // Static producers own their target. An unresolved descriptor cannot
        // admit a referenced MethodDef or accessor by name.
        if (isStatic && call.Identity == null && call.NativeMethodKey == null) return new();
        var signature = call.SourceSignature ?? call.Signature;
        if (signature.Any(type => type == null)) return new();
        KotlinPropertyAccessors.TryCallIdentity(call.PropertyName, call.PropertyKind, call.Name, call.Prop,
            out var propertyName, out var propertyKind);
        var name = call.Name;
        var property = propertyKind is "get" or "set";
        var setVirtual = false;
        if (property && call.Identity == null && call.NativeMethodKey == null)
        {
            if (!refs.TryKotlinPropertyAccessor(owner.Name, propertyName, propertyKind, signature.Length, call.MethodArity,
                signature, owner.Args ?? Array.Empty<TypeNode>(), out var accessor, out var accessorVirtual)) return new();
            name = accessor;
            // A virtual declaration does not override Kotlin's selected super dispatch.
            setVirtual = accessorVirtual && !call.Super;
        }
        if (call.NativeMethodKey != null)
        {
            var open = ResolveOwnerType(owner, refs);
            var selected = ClrDeclarationMatching.MethodForNativeKey(refs, open, call.MethodArity, !isStatic, call.NativeMethodKey);
            var reference = ClrMemberReferences.MemberRefOf(refs, localTypes, selected, MemberRefNode.Kinds.Method, open, owner.Args);
            return new(Signature: reference.ParameterTypes, Reference: reference, Declaration: selected,
                DelegateOwnerArguments: (reference.DeclaringType as TypeNode.Fqn)?.Args ?? Array.Empty<TypeNode>());
        }
        if (call.Identity != null)
        {
            var callOwner = refs.SelectedCallOwner(call.Identity, owner) ?? ResolveOwnerType(owner, refs)
                ?? throw new InvalidOperationException($"bir2cir: selected call owner '{owner.Name}' does not resolve");
            if (!refs.TryDeclarationIdentityMethod(localTypes, call.Identity, call.MethodArity, isStatic, signature,
                callOwner, owner.Args, out _, out var selected, out _, out var failure))
                throw new InvalidOperationException($"bir2cir: {context} [{call.Kind} {owner.Name}.{name}]: " +
                    $"frontend declaration identity '{call.Identity}' {failure}");
            // Identity selected the MethodDef, not the receiver's instantiation
            // of its declaring type. Project through that actual call owner.
            var reference = ClrMemberReferences.MemberRefOf(refs, localTypes, selected, MemberRefNode.Kinds.Method, callOwner, owner.Args);
            return new(ClearIdentity: true, PropertySelected: property, PropertyName: propertyName,
                PropertyKind: propertyKind, PhysicalName: reference.Name, SetVirtual: property && selected.IsVirtual && !call.Super,
                Signature: reference.ParameterTypes, Reference: reference, Declaration: selected,
                DelegateOwnerArguments: (reference.DeclaringType as TypeNode.Fqn)?.Args ?? Array.Empty<TypeNode>(),
                IdentityBound: true, StampReturn: call.Kind == "constrainedCall");
        }
        // The remaining descriptor path applies only to instance dispatch.
        var plan = new ReferencedCallPlan(ClearIdentity: property, PropertySelected: property,
            PropertyName: propertyName, PropertyKind: propertyKind, PhysicalName: name, SetVirtual: setVirtual);
        if (!refs.TryResolveStaticMemberSignature(owner, name, call.MethodArity, false, signature,
            out var declaration, out var declaringOwner))
            return plan;
        // Use the selected declaring view, not the receiver's first view of this open interface.
        // Both the call and MemberRef must use the selected linked MethodDef's signature.
        var linked = ClrMemberReferences.MemberRefOf(refs, localTypes, declaration, MemberRefNode.Kinds.Method,
            declaringOwner, owner.Args, useSelectedDeclaringView: true);
        return plan with { Signature = linked.ParameterTypes, Reference = linked, Declaration = declaration,
            DelegateOwnerArguments = (linked.DeclaringType as TypeNode.Fqn)?.Args ?? Array.Empty<TypeNode>() };
    }
}
