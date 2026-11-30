using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class BottomCollectionNativeViews
{
    // Closed nullable value elements are a native representation choice at an
    // explicit view, not a new erasure rule for Kotlin generic declarations.
    internal static void CaptureNullableTargets(BirGraphValue root, ValueTypeOracle isValue)
    {
        if (root is IBirExecutablePayload) return;
        TypeNode target = root switch {
            BirCast cast => cast.Type.OrDefault(),
            BirInstanceOrNull safe => safe.Type.OrDefault(),
            _ => null,
        };
        if (TryTarget(target, out _, out var element)
            && element is TypeNode.Nullable { Of: TypeNode.Fqn value } && isValue(value)
            && Closed(value))
        {
            var face = (TypeNode.Fqn)Unwrap(target);
            var exact = face with { Args = [new TypeNode.Fqn("System.Nullable`1", [value])] };
            if (root is BirCast cast) cast.ExactNativeCollectionTarget = exact;
            else ((BirInstanceOrNull)root).ExactNativeCollectionTarget = exact;
        }
        root.VisitChildren(child => CaptureNullableTargets(child, isValue));
    }

    static bool Closed(TypeNode type) => type switch {
        TypeNode.Fqn f => f.Args == null || f.Args.All(Closed),
        _ => false,
    };

    static TypeNode Unwrap(TypeNode type) => type switch {
        TypeNode.Nullable n => Unwrap(n.Of), TypeNode.Oblivious o => Unwrap(o.Of), _ => type,
    };

    internal static bool TryNullableTarget(TypeNode type, out TypeNode.Fqn target)
    {
        target = null;
        if (!TryTarget(type, out _, out var element)) return false;
        var value = element switch {
            TypeNode.Fqn { Name: "System.Nullable" or "System.Nullable`1", Args.Length: 1 } f => f.Args[0],
            TypeNode.Nullable n => n.Of,
            _ => null,
        };
        if (value is not TypeNode.Fqn || !Closed(value)) return false;
        target = (TypeNode.Fqn)Unwrap(type);
        return true;
    }

    internal static bool SameView(TypeNode left, TypeNode right) => left != null && right != null
        && BirTypeLowering.CanonicalPhysicalSlotType(left) == BirTypeLowering.CanonicalPhysicalSlotType(right);

    // This operation's object ABI is authored by the same compiler that emits
    // Source below. Binding can select its MemberRef later; bootstrap/reference
    // preparation does not need to reflect an as-yet-unemitted runtime class.
    internal static BirCallStatic RecoverCall(IBirExpression value, TypeNode result) => new() {
        Owner = Face(Runtime), Method = "Source", Ret = result, Sig = new[] { Obj },
        CalleeParams = new[] { Obj }, CalleeRet = Obj, Args = new[] { value }, CollectionSourceRecovery = true,
    };

    internal static BirGenericStatic ViewCall(ReferenceMetadataIndex refs, IBirExpression value,
        TypeNode target, bool safe = false, bool sourceStorage = false, bool crossingCheck = false)
    {
        if (value == null || refs == null || !TryTarget(target, out var helper, out var element)
            || !refs.HasDotKtOwner("kotlin.collections.Collection")) return null;
        helper = sourceStorage ? (safe ? "TrySource" : "Source") + helper : safe ? "Try" + helper : helper;
        if (sourceStorage)
            element = element switch {
                TypeNode.Nullable n => n.Of,
                TypeNode.Fqn { Name: "System.Nullable" or "System.Nullable`1", Args.Length: 1 } nullable => nullable.Args[0],
                _ => throw new InvalidOperationException("A source-storage view requires a closed nullable native element"),
            };
        var owner = refs.ResolveRefType(Runtime);
        var method = owner.GetMethods().Single(method => method.Name == helper);
        var result = sourceStorage ? ((TypeNode.Fqn)Unwrap(target)) with { Args = [Obj] } : target;
        var selected = BirMemberReference.FromPhysical(ClrMemberResolution.MemberRefOf(null, refs, method, "method", owner, null));
        return new BirGenericStatic { Type = new TypeNode.Fqn(Runtime), Method = helper,
            TypeArgs = new[] { element }, Ret = result, Args = new[] { value },
            ExportedCollectionView = sourceStorage ? null : target,
            MemberRef = selected, ResolvedMemberReturn = crossingCheck ? selected.ReturnType : default };
    }

    // The native declaration still supplies the exact type. This materializes
    // checked physical edges before the crossing validator; no source catalog
    // or implementing-slot policy is changed.
    internal static void MaterializeNullableCrossings(BirFileDeclaration root, ReferenceMetadataIndex refs)
    {
        if (!refs.HasDotKtOwner("kotlin.collections.Collection")) return;
        Walk(new BirGraphSlot(() => root, _ => throw new InvalidOperationException("Cannot replace a file")), false, false);
        void Walk(BirGraphSlot slot, bool sourceRecovery, bool opaque)
        {
            var node = slot.Value;
            if (node is null or IBirExecutablePayload) return;
            if (node is BirFunctionDeclaration or BirConstructor or IBirTypeDeclaration)
                sourceRecovery = opaque = false;
            var recoveryCall = KotlinCollectionClassifierLowering.IsSourceRecoveryCall(node);
            var recovery = sourceRecovery || recoveryCall;
            opaque |= recoveryCall;
            // Only an actual object slot can carry an unchanged native result.
            // A typed temporary still requires the checked source-storage view.
            if (node is BirVariable variable && !ObjectSlot(variable.Type.OrDefault())
                || node is BirValueBlock block && block.Type.HasValue && !ObjectSlot(block.Type.Value)) opaque = false;
            var hereOpaque = opaque;
            node.VisitOwnChildSlots((_, role, child) => Walk(child,
                role == BirGenericFrameRole.Lexical && recovery, role == BirGenericFrameRole.Lexical && hereOpaque));
            var declaration = ForeignDeclarationFacts.Read(node);
            var args = TypedPhysicalValueCoercion.Arguments(node);
            if (args != null && declaration?.MemberRef?.ParameterTypes.OrDefault() is { } parameters
                && args.Length == parameters.Length)
                for (var index = 0; index < args.Length; index++)
                    if (TryNullableTarget(parameters[index], out var target))
                        args[index] = ViewCall(refs, args[index], target, crossingCheck: true);
            if (!sourceRecovery || node is not IBirExpression || declaration?.DeclaredReturn is not { } result
                || !TryNullableTarget(result, out var native)) return;
            // The checked source-recovery edge consumes the real native result
            // as object. Do not first restate it as the erased source interface.
            node.RewriteOwnTypeFieldsInPlace((field, _, type) => field is "ret" or "dynRet" or "sty" ? native : type);
            if (opaque)
            {
                node.OpaqueCollectionResult = native;
                return;
            }
            var imported = ViewCall(refs, (IBirExpression)node, native, sourceStorage: true, crossingCheck: true);
            imported.ImportedCollectionView = native;
            slot.Replace(imported);
        }
    }

    static bool ObjectSlot(TypeNode type) => Unwrap(type) is TypeNode.Fqn { Name: "object" or "System.Object" };
}
