using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;

static partial class ClrMemberResolution
{
    abstract record ReferencedTarget(TypeNode.Fqn Owner);
    sealed record KotlinTarget(TypeNode.Fqn Owner, string Identity, string NativeWitness) : ReferencedTarget(Owner);
    sealed record NativeTarget(TypeNode.Fqn Owner, string Key) : ReferencedTarget(Owner);

    sealed record ReferencedCallInput(string Kind, string Name, TypeNode[] Signature,
        int MethodArity, ReferencedTarget Target, TypeNode[] SourceSignature,
        string PropertyName, string PropertyKind, string Prop, bool Super);

    sealed record ReferencedCallPlan(MethodInfo Declaration, MemberRefNode Reference,
        bool PropertySelected = false, string PropertyName = null, string PropertyKind = null,
        string PhysicalName = null, bool SetVirtual = false, bool StampReturn = false,
        TypeNode[] SourceOwnerArguments = null);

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
        if (!refs.TrySelectGeneratedStatic(owner, name, arity, signature, out method, out var declaring))
            throw new InvalidOperationException($"Generated operation '{owner.Name}.{name}' has no declaration in '{owner.DeclarationAssembly}'");
        return BirMemberReference.FromPhysical(MemberRefOf(null, refs, method, MemberRefNode.Kinds.Method, declaring, owner.Args));
    }

    static ReferencedCallPlan PlanReferencedCall(ReferencedCallInput call, string context,
        ReferenceMetadataIndex refs, IReadOnlySet<string> localTypes)
    {
        if (call.Name == null || call.Signature == null) return null;
        var owner = call.Target.Owner;
        var isStatic = call.Kind is "callStatic" or "newDelegate";
        var signature = call.SourceSignature ?? call.Signature;
        if (signature.Any(type => type == null)) return null;
        KotlinPropertyAccessors.TryCallIdentity(call.PropertyName, call.PropertyKind, call.Name, call.Prop,
            out var propertyName, out var propertyKind);
        var name = call.Name;
        var property = propertyKind is "get" or "set";
        if (call.Target is NativeTarget native)
        {
            var open = ResolveOwnerType(owner, refs);
            var selected = ClrDeclarationMatching.MethodForNativeKey(refs, open, call.MethodArity, !isStatic, native.Key);
            var reference = ClrMemberReferences.MemberRefOf(refs, localTypes, selected, MemberRefNode.Kinds.Method, open, owner.Args);
            return new(selected, reference);
        }
        var kotlin = (KotlinTarget)call.Target;
        var callOwner = refs.SelectedCallOwner(kotlin.Identity, owner) ?? ResolveOwnerType(owner, refs)
            ?? throw new InvalidOperationException($"bir2cir: selected call owner '{owner.Name}' does not resolve");
        if (!refs.TryDeclarationIdentityMethod(localTypes, kotlin.Identity, call.MethodArity, isStatic, signature,
            callOwner, owner.Args, out _, out var declaration, out _, out var failure))
            throw new InvalidOperationException($"bir2cir: {context} [{call.Kind} {owner.Name}.{name}]: " +
                $"frontend declaration identity '{kotlin.Identity}' {failure}");
        CheckNativeWitness(refs, declaration, kotlin.NativeWitness);
        // Identity selected the MethodDef, not the receiver's instantiation
        // of its declaring type. Project through that actual call owner.
        var linked = ClrMemberReferences.MemberRefOf(refs, localTypes, declaration, MemberRefNode.Kinds.Method, callOwner, owner.Args);
        return new(PropertySelected: property, PropertyName: propertyName,
            PropertyKind: propertyKind, PhysicalName: linked.Name, SetVirtual: property && declaration.IsVirtual && !call.Super,
            Reference: linked, Declaration: declaration, StampReturn: call.Kind == "constrainedCall");
    }

    // A native key accompanying a Kotlin selection is corroboration only.
    // Discharge it before a rewrite can consume it as a standalone target.
    internal static string NativeSelectionKey(ReferenceMetadataIndex refs, string id, string key)
    {
        if (id == null || key == null) return key;
        var declaration = refs.SelectedReferenceMethod(id)
            ?? throw new InvalidOperationException($"bir2cir: no referenced MethodDef for witnessed declaration '{id}'");
        CheckNativeWitness(refs, declaration, key);
        return null;
    }

    internal static void CheckNativeWitness(ReferenceMetadataIndex refs, MethodInfo declaration, string witness)
    {
        if (witness == null || refs.MatchesNativeMethod(declaration, witness)) return;
        var physical = refs.EmittedMethodOf(declaration, requireCounterpart: false);
        if (physical != null && physical != declaration && refs.MatchesNativeMethod(physical, witness)) return;
        throw new InvalidOperationException($"bir2cir: native key disagrees with selected method '{declaration.Name}'");
    }
}
