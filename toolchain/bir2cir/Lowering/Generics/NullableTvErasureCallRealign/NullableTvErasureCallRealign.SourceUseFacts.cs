using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class NullableTvErasureCallRealign
{
    enum DerivedResultAction { Keep, Stamp, Return, Cast }
    readonly record struct DerivedResult(TypeNode Type, DerivedResultAction Action, bool Dynamic = false);

    // Result selection is independent of owning replacement construction.
    // A return stamp is a current physical claim, not a historical source hint.
    static DerivedResult SelectDerivedResult(TypeNode derived, TypeNode stamped, bool erasureApplied,
        bool ownershipKnown, bool companion)
    {
        if (derived == null) return new(stamped, DerivedResultAction.Keep);
        if (companion) return new(derived, DerivedResultAction.Return, true);
        if (stamped == null) return erasureApplied
            ? new(derived, DerivedResultAction.Return) : new(null, DerivedResultAction.Keep);
        if (derived.Equals(stamped)) return new(stamped,
            erasureApplied ? DerivedResultAction.Stamp : DerivedResultAction.Keep);
        if (!IsObjectErasureOf(derived, stamped) || ownershipKnown && !erasureApplied)
            return new(stamped, DerivedResultAction.Keep);
        return CanNarrowReferenceArrayProjection(derived, stamped)
            ? new(stamped, DerivedResultAction.Cast) : new(derived, DerivedResultAction.Return, true);
    }

    // A selected use's scalar declaration facts. Neither representation invents
    // a declaration or rebuilds a graph to ask the common lookup policy.
    sealed record UseSelection(string Identity, string PropertyName, string AccessorKind,
        string CalleeOwner, TypeNode[] Signature, string NativeKey = null, string[] Reached = null,
        LocalRuntimeStaticSlot RuntimeMethod = null)
    {
        internal bool Property => PropertyName != null;
    }

    readonly record struct SelectedUse(DeclSig Declaration, bool ExactProperty, TypeNode[] OwnerArguments, bool Local = false);

    // Selection is independent of the graph renderer. A semantic property
    // never falls back to a method, and an exact identity never permits the
    // file-class name/arity fallback when its declaration is unavailable.
    static SelectedUse SelectUseDeclaration(UseSelection selection, TypeNode.Fqn owner, string method,
        int argumentCount, int methodArity, bool isStatic, DeclIndex index)
    {
        if (method == null) return default;
        if (selection.Identity is { } identity)
        {
            // A selected use may arrive before its declaring application is
            // available. Wait for owner binding instead of using a namesake.
            var local = LookupDeclarationIdentity(identity, owner, index);
            var localOwner = owner is { DeclarationAssembly: null }
                && (index.ByOwner.ContainsKey(owner.Name) || index.FileClasses.Contains(owner.Name));
            var declaration = local ?? (localOwner ? null
                : LookupReferencedDeclaration(selection, owner, isStatic, argumentCount, methodArity));
            return new(declaration, selection.Property && declaration != null, OwnerArguments(owner), Local: local != null);
        }
        if (!isStatic || owner != null && (owner.DeclarationAssembly != null || !index.FileClasses.Contains(owner.Name)))
        {
            var declaration = selection.Property ? LookupPropertyDecl(selection, owner, argumentCount, methodArity, isStatic, index)
                : LookupDecl(owner, method, argumentCount, methodArity, isStatic, index, selection);
            return new(declaration, selection.Property && declaration != null, OwnerArguments(owner));
        }
        if (selection.Property)
        {
            var property = LookupLocalPropertyDecl(selection, owner, argumentCount, methodArity, true, index);
            return new(property, property != null, null);
        }
        return new(index.TopLevel.GetValueOrDefault(method + "|" + argumentCount), false, null);
    }

    static (TypeNode[] Parameters, TypeNode[] OwnerArguments) SelectConstructorUse(TypeNode.Fqn owner,
        string declaration, OptionalField<int> ordinal, DeclIndex index)
    {
        if (owner == null) return default;
        if (owner.DeclarationAssembly == null && index.Ctors.TryGetValue(owner.Name, out var local))
        {
            if (!index.IsVisibleOwner(owner.Name)) return (null, OwnerArguments(owner));
            var selected = ordinal.HasValue
                ? (uint)ordinal.Value < (uint)local.Length ? local[ordinal.Value] : null
                : declaration == null ? null : local.SingleOrDefault(row => row.Identity == declaration);
            var parameters = declaration == null || selected?.Identity == declaration ? selected?.Parameters : null;
            return (parameters, OwnerArguments(owner));
        }
        // An unscoped row that is not visible locally may be a not-yet-admitted
        // generated declaration. Its ID alone does not authorize a PE lookup.
        var slots = owner.DeclarationAssembly != null && declaration != null
            ? _refs?.SelectedNullableGenericConstructorSlots(owner, declaration) : null;
        return (slots, OwnerArguments(owner));
    }

    static TypeNode SelectFieldSlot(BirGraphValue operand, TypeNode type, DeclIndex index)
        => type is TypeNode.Fqn owner && index.FieldStorage(operand.LocalFieldDefinition) is { } declaration
                ? Subst(NullableGenericErasure.EraseNullableTv(declaration, _isValue), OwnerArguments(owner), null) : null;


    static UseSelection ReadUseSelection(BirGraphValue node)
    {
        var (name, role, method, prop, owner, signature) = node switch {
            BirCallStatic call => (call.PropertyName.OrDefault(), call.PropertyAccessor.OrDefault(), call.Method.OrDefault(),
                call.Prop.OrDefault(), call.CalleeOwner.OrDefault(), call.ShapeTypes.OrDefault() ?? call.Sig.OrDefault() ?? call.ArgTypes.OrDefault()),
            BirCallInstance call => (call.PropertyName.OrDefault(), call.PropertyAccessor.OrDefault(), call.Method.OrDefault(),
                call.Prop.OrDefault(), (TypeNode)null, call.ShapeTypes.OrDefault() ?? call.Sig.OrDefault() ?? call.ArgTypes.OrDefault()),
            _ => ((string)null, null, null, null, (TypeNode)null, (TypeNode[])null),
        };
        KotlinPropertyAccessors.TryCallIdentity(name, role, method, prop, out var property, out var accessor);
        var (nativeKey, overrides, runtime) = node switch {
            BirCallStatic call => (call.NativeMethodKey.OrDefault(), (BirOverride[])null, call.RuntimeStaticSlot),
            BirCallInstance call => (call.NativeMethodKey.OrDefault(), call.Overrides.OrDefault(), (LocalRuntimeStaticSlot)null),
            _ => ((string)null, (BirOverride[])null, (LocalRuntimeStaticSlot)null),
        };
        var edgeRole = accessor switch { "get" => "getter", "set" => "setter", _ => "method" };
        return new(node.DeclarationIdentityFact.OrDefault(), property, accessor,
            (owner as TypeNode.Fqn)?.Name, signature, nativeKey,
            ReferenceMetadataIndex.DeclaredPropertyChain(null, overrides, edgeRole), runtime);
    }

    static TypeNode SourceOwnType(BirGraphValue node, string field)
    {
        TypeNode result = null;
        node.VisitOwnTypeFields((name, value) => { if (name == field) result = value; });
        return result;
    }

    static void SourceRestamp(BirGraphValue node, TypeNode type) =>
        node.RewriteOwnTypeFieldsInPlace((field, _, current) => field == "sty" ? BirGraphValue.CopyType(type) : current);

    static void SourceWriteReturn(BirGraphValue node, TypeNode type)
    {
        type = BirGraphValue.CopyType(type);
        switch (node) {
            case BirCallStatic call: call.Ret = type; break;
            case BirCallInstance call: call.Ret = type; break;
            case BirNativeStatic call: call.Ret = type; break;
            case BirNativeInstance call: call.Ret = type; break;
            case BirGenericStatic call: call.Ret = type; break;
            case BirGenericInstance call: call.Ret = type; break;
            default: throw new InvalidOperationException("Nullable use cannot stamp this call's return");
        }
    }

    static void SourceWriteDynamicReturn(BirGraphValue node, TypeNode type) =>
        node.RewriteOwnTypeFieldsInPlace((field, _, current) => field == "dynRet" ? BirGraphValue.CopyType(type) : current);

    static IBirExpression[] SourceArguments(BirGraphValue node) => node switch {
        BirCallStatic call => call.Args.OrDefault(), BirCallInstance call => call.Args.OrDefault(),
        BirNew call => call.Args.OrDefault(), BirNewClr call => call.Args.OrDefault(),
        BirNativeStatic call => call.Args.OrDefault(), BirNativeInstance call => call.Args.OrDefault(),
        BirGenericStatic call => call.Args.OrDefault(), BirGenericInstance call => call.Args.OrDefault(),
        BirDelegateInvoke call => call.Args.OrDefault(), _ => null,
    };

    // This descriptor precedence is specific to nullable-use argument flow; it
    // is not the final emitter/memberRef parameter selection policy.
    static TypeNode[] SourceDescriptor(BirGraphValue node) => node switch {
        BirCallStatic call => call.Sig.OrDefault() ?? call.ArgTypes.OrDefault() ?? call.ResolvedMemberParams.OrDefault(),
        BirCallInstance call => call.Sig.OrDefault() ?? call.ArgTypes.OrDefault() ?? call.ResolvedMemberParams.OrDefault(),
        BirNew call => call.ArgTypes.OrDefault() ?? call.ResolvedMemberParams.OrDefault(),
        BirNewClr call => call.ArgTypes.OrDefault() ?? call.ResolvedMemberParams.OrDefault(),
        BirNativeStatic call => call.Sig.OrDefault() ?? call.ArgTypes.OrDefault() ?? call.ResolvedMemberParams.OrDefault(),
        BirNativeInstance call => call.Sig.OrDefault() ?? call.ArgTypes.OrDefault() ?? call.ResolvedMemberParams.OrDefault(),
        BirGenericStatic call => call.ResolvedMemberParams.OrDefault(),
        BirGenericInstance call => call.ResolvedMemberParams.OrDefault(),
        _ => null,
    };

    static TypeNode SourceStaticOwner(BirCallStatic call) =>
        call.OwnerType.OrDefault() ?? call.Owner.OrDefault() ?? call.CalleeOwner.OrDefault();

    static TypeNode.Fqn SourceClrOwner(BirGraphValue node) => ClrOwner(node switch {
        BirNativeStatic call => call.Type.OrDefault(), BirNativeInstance call => call.Type.OrDefault(),
        BirGenericStatic call => call.Type.OrDefault(), BirGenericInstance call => call.Type.OrDefault(),
        BirNewClr call => call.Type.OrDefault(), BirBoundClrDelegate call => call.ClrType.OrDefault(),
        BirClrStaticDelegate call => call.ClrType.OrDefault(), BirPropertyGet call => call.Type.OrDefault(),
        BirPropertySet call => call.Type.OrDefault(), BirEventAdd call => call.Type.OrDefault(),
        BirEventRemove call => call.Type.OrDefault(), _ => null,
    });
}
