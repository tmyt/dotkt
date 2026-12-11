using System;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DeclarationRename
{
    readonly record struct SlotOverride(TypeNode.Fqn Owner, string Member, string Kind, string DeclarationId, string NativeMethodKey,
        BirInheritedOverrideTarget[] InheritedTargets);
    sealed record CallableSlot(TypeNode[] Signature, int MethodArity, bool Declaration);

    internal static string ResolveSlot(BirFunctionDeclaration declaration, ReferenceMetadataIndex refs)
        => ResolveSlot(Overrides(declaration.Overrides.OrEmpty()), refs, Callable(declaration));

    internal static string ResolveSlot(BirCallInstance call, ReferenceMetadataIndex refs)
        => ResolveSlot(Overrides(call.Overrides.OrEmpty()), refs, new CallableSlot(null, 0, false));

    static SlotOverride[] Overrides(BirOverride[] markers) => markers
        .Where(marker => marker.Owner.OrDefault() is TypeNode.Fqn && marker.Member.HasValue)
        .Select(marker => new SlotOverride((TypeNode.Fqn)marker.Owner.Value, marker.Member.Value,
            marker.Kind.OrDefault(),
            marker.PhysicalDeclarationId.OrDefault() ?? marker.DeclarationId.OrDefault(), marker.NativeMethodKey.OrDefault(),
            marker.InheritedTargets.OrEmpty())).ToArray();

    static CallableSlot Callable(BirFunctionDeclaration declaration)
    {
        var parameters = declaration.Params.OrDefault();
        var signature = parameters?.Select(parameter => parameter.Type.OrDefault()).ToArray();
        if (signature?.Any(type => type == null) == true) signature = null;
        return new CallableSlot(signature, declaration.TypeParams.OrEmpty().Length, parameters != null);
    }

    // The same selected ancestor determines the spelling on both a
    // declaration and its call sites, regardless of the caller's storage types.
    static string ResolveSlot(SlotOverride[] overrides, ReferenceMetadataIndex refs, CallableSlot callable)
    {
        // A single class slot owns the inherited virtual name. Interface
        // obligations can use MethodImpl independently of source edge order.
        foreach (var marker in overrides)
        {
            if (marker.Kind == "method" && marker.NativeMethodKey is { } classKey
                && refs.ResolveNetType(marker.Owner) is { IsClass: true } classOwner
                && ClrDeclarationMatching.OverrideForNativeKey(refs, classOwner, classKey, declaredOnly: true)
                    is { IsVirtual: true, IsFinal: false } classSlot)
                return classSlot.Name;
        }
        foreach (var marker in overrides)
        {
            var owner = marker.Owner;
            var member = marker.Member;
            // Property spelling belongs to its exact MethodSemantics association.
            if (marker.Kind is "getter" or "setter")
            {
                if (callable.Declaration && callable.Signature != null
                    && TryExactPropertySlot(callable.Signature, callable.MethodArity, refs,
                        owner, member, marker.Kind, marker.DeclarationId, marker.NativeMethodKey, marker.InheritedTargets,
                        out _, out _, out var accessor, out _, out _)) return accessor;
                continue;
            }
            if (marker.Kind == "method" && marker.NativeMethodKey is { } key)
                return ClrDeclarationMatching.OverrideForNativeKey(refs, refs.ResolveNetType(owner), key, declaredOnly: true).Name;
            if (marker.DeclarationId is { } declarationId)
            {
                if (refs.TryDeclarationClrBinding(declarationId, owner, out var selectedBinding)
                    && selectedBinding.Intrinsic is { } intrinsic) return intrinsic;
                continue;
            }
        }
        return null;
    }
}
