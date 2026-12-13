using System;
using System.Linq;
using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;

// CLR OVERRIDE ALLOCATION. kotc tags each emitted declaration/call with a pure-Kotlin `overrides` marker (the
// transitive override closure). This pass resolves the external slot from reference metadata. Ordinary functions may
// adopt that physical name; property accessors prefer the selected contract name and retain the exact
// external base operand for MethodImpl wiring. The `overrides` marker is stripped later by BirTypeLowering.
static partial class DeclarationRename
{
    // bir2cir-internal hand-off from semantic declaration identity to physical allocation. Ordinary methods may
    // adopt an external CLR name in this pass, but later representation passes still have to consume frontend facts
    // expressed in Kotlin identity. Preserve that identity explicitly until BirTypeLowering strips the carrier;
    // never recover it from the physical spelling or an override hierarchy.
    internal const string SourceMemberKey = "kotlinSourceMember";

    static bool HasOverridableAccessor(Type owner, string propertyName, string overrideKind)
    {
        try
        {
            var p = owner.GetProperty(propertyName,
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
            var accessor = overrideKind == "setter" ? p?.GetSetMethod(true) : p?.GetGetMethod(true);
            return accessor?.IsVirtual == true && !accessor.IsFinal;
        }
        catch { return false; }
    }

    static bool TryExactPropertySlot(TypeNode[] signature, int methodArity, ReferenceMetadataIndex refs,
        TypeNode.Fqn owner, string member, string overrideKind, string selectedDeclarationId, string nativeMethodKey,
        out string physicalOwner, out string physicalProperty, out string physicalMethod, out TypeNode slotReturn,
        out MethodInfo selectedNativeMethod)
    {
        physicalOwner = physicalProperty = physicalMethod = null;
        slotReturn = null;
        selectedNativeMethod = null;
        if (overrideKind is not ("getter" or "setter")) return false;
        if (owner.Assembly != null)
        {
            var native = refs.ResolveNetType(owner);
            var selected = refs.SelectedNativePropertyOverride(native,
                overrideKind == "setter" ? "set" : "get", nativeMethodKey, out var property);
            if (selected == null) return false;
            physicalOwner = native.FullName;
            physicalProperty = property.Name;
            physicalMethod = selected.Name;
            selectedNativeMethod = selected;
            slotReturn = SupertypeGraph.SubstOwnerTvs(refs.LinkMethodSignature(selected, required: true).Return, owner.Args ?? []);
            return true;
        }
        if (selectedDeclarationId != null)
        {
            if (!refs.TrySelectedNullableDeclaration(owner, selectedDeclarationId, overrideKind == "setter" ? "set" : "get",
                    false, signature.Length, methodArity, out var selected)) return false;
            if (refs.IsAliasedOwner(owner))
            {
                if (refs.SelectAliasedPropertyOverride(owner, owner, selected, out var nativeOwner, out var property)
                        is not { } nativeAccessor) return false;
                physicalOwner = nativeOwner.Name;
                physicalProperty = property.Name;
                physicalMethod = nativeAccessor.Name;
                selectedNativeMethod = nativeAccessor;
                slotReturn = SupertypeGraph.SubstOwnerTvs(refs.LinkMethodSignature(nativeAccessor, required: true).Return,
                    nativeOwner.Args ?? []);
                return true;
            }
            if (selected.AssociatedPropertyName == null
                || !refs.NullableSlotsOfSelectedDeclaration(selected, property: true, includeClosedPropertyReturn: true,
                    out var result, out _, out var refusals) || result == null || refusals?.Any(value => value) == true)
                return false;
            physicalOwner = selected.DeclaringReference?.MetadataName ?? selected.DeclarationPhysicalOwner;
            physicalProperty = selected.AssociatedPropertyName;
            physicalMethod = selected.Name;
            slotReturn = SupertypeGraph.SubstOwnerTvs(result, owner.Args ?? []);
            return true;
        }
        // A scoped Kotlin edge without an accessor identity is an inherited
        // view, not a declaration. The closure also carries the real accessor;
        // do not build a CLR descriptor from this edge's projected signature.
        if (owner.KotlinAssembly != null) return false;
        if (!refs.TryExternalPropertyAccessor(owner, member,
            overrideKind == "setter" ? "set" : "get", signature.Length, methodArity, signature,
            owner.Args ?? Array.Empty<TypeNode>(), out var accessorOwner, out physicalProperty, out physicalMethod)
            || !refs.TryNullableGenericPropertySlot(owner.Name, member,
                overrideKind == "setter" ? "set" : "get", isStatic: false, signature.Length, methodArity,
                signature, owner.Args ?? Array.Empty<TypeNode>(), out var declaredReturn, out _, out var refused,
                includeUnchanged: true, selectedOwner: owner)
            || declaredReturn == null || refused?.Any(value => value) == true)
            return false;
        physicalOwner = accessorOwner.Name;
        slotReturn = SupertypeGraph.SubstOwnerTvs(declaredReturn, owner.Args ?? Array.Empty<TypeNode>());
        return true;
    }
}
