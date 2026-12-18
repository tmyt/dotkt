using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class BottomCollectionNativeViews
{
    // Closed nullable value elements are a native representation choice at an
    // explicit view, not a new erasure rule for Kotlin generic declarations.
    internal static void CaptureNullableTargets(ReferenceMetadataIndex refs, BirGraphValue root, ValueTypeOracle isValue)
    {
        if (root is IBirExecutablePayload) return;
        TypeNode target = root switch {
            BirCast cast => cast.Type.OrDefault(),
            BirInstanceOrNull safe => safe.Type.OrDefault(),
            _ => null,
        };
        if (TryTarget(refs, target, out _, out var element)
            && element is TypeNode.Nullable { Of: TypeNode.Fqn value } && isValue(value)
            && Closed(value))
        {
            var face = (TypeNode.Fqn)Unwrap(target);
            var exact = face with { Args = [new TypeNode.Fqn("System.Nullable`1", [value])] };
            if (root is BirCast cast) cast.ExactNativeCollectionTarget = exact;
            else ((BirInstanceOrNull)root).ExactNativeCollectionTarget = exact;
        }
        root.VisitChildren(child => CaptureNullableTargets(refs, child, isValue));
    }

    static bool Closed(TypeNode type) => type switch {
        TypeNode.Fqn f => f.Args == null || f.Args.All(Closed),
        _ => false,
    };

    static TypeNode Unwrap(TypeNode type) => type switch {
        TypeNode.Nullable n => Unwrap(n.Of), TypeNode.Oblivious o => Unwrap(o.Of), _ => type,
    };

    static bool TryNullableTarget(ReferenceMetadataIndex refs, TypeNode type, out TypeNode.Fqn target)
    {
        target = null;
        if (!TryTarget(refs, type, out _, out var element)) return false;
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

    internal readonly record struct ViewTarget(TypeNode Type, string Helper, TypeNode Element);

    internal static ViewTarget? SelectView(ReferenceMetadataIndex refs, IBirExpression value, TypeNode target) =>
        value != null && refs != null && TryTarget(refs, target, out var helper, out var element)
            && refs.HasDotKtOwner("kotlin.collections.Collection") ? new(target, helper, element) : null;

    internal static BirGenericStatic ViewCall(ReferenceMetadataIndex refs, IBirExpression value,
        ViewTarget view, bool safe = false, bool sourceStorage = false, bool crossingCheck = false)
    {
        var (target, helper, element) = view;
        helper = sourceStorage ? (safe ? "TrySource" : "Source") + helper : safe ? "Try" + helper : helper;
        if (sourceStorage)
            element = element switch {
                TypeNode.Nullable n => n.Of,
                TypeNode.Fqn { Name: "System.Nullable" or "System.Nullable`1", Args.Length: 1 } nullable => nullable.Args[0],
                _ => throw new InvalidOperationException("A source-storage view requires a closed nullable native element"),
            };
        var method = refs.SelectedStdlibPublishedMethod(Runtime, ExportId(helper))
            ?? throw new InvalidOperationException($"bir2cir: no selected collection-view export for '{helper}'");
        var result = sourceStorage ? ((TypeNode.Fqn)Unwrap(target)) with { Args = [Obj] } : target;
        var reference = ClrMemberResolution.MemberRefOf(null, refs, method, "method", method.DeclaringType, null);
        if (!IsRuntimeExport(reference))
            throw new InvalidOperationException($"bir2cir: collection-view export '{helper}' is not owned by the compiler stdlib");
        var selected = BirMemberReference.FromPhysical(reference);
        return new BirGenericStatic { Type = ClrMemberResolution.ExactDeclaringOwner(reference), Method = reference.Name,
            TypeArgs = new[] { element }, Ret = result, Args = new[] { value },
            ExportedCollectionView = crossingCheck ? target : null,
            MemberRef = selected, ResolvedMemberReturn = crossingCheck ? selected.ReturnType : default };
    }

    // The native declaration still supplies the exact type. This materializes
    // checked physical edges before the crossing validator; no source catalog
    // or implementing-slot policy is changed.
    internal static void MaterializeNullableCrossings(BirFileDeclaration root, ReferenceMetadataIndex refs)
    {
        if (!refs.HasDotKtOwner("kotlin.collections.Collection")) return;
        Walk(root);
        void Walk(BirGraphValue node)
        {
            if (node is null or IBirExecutablePayload) return;
            node.VisitChildren(Walk);
            if (KotlinCollectionClassifierLowering.IsSourceRecoveryCall(node)
                && TypedPhysicalValueCoercion.Arguments(node) is { Length: > 0 } recovered)
                PlanOpaqueCollectionOperand(refs, (BirGraphValue)recovered[0]);
            var declaration = ForeignDeclarationFacts.Read(node);
            var args = TypedPhysicalValueCoercion.Arguments(node);
            if (args != null && declaration?.MemberRef?.ParameterTypes.OrDefault() is { } parameters
                && args.Length == parameters.Length)
                for (var index = 0; index < args.Length; index++)
                    if (TryNullableTarget(refs, parameters[index], out var target)
                        && SelectView(refs, args[index], target) is {} view)
                        args[index] = ViewCall(refs, args[index], view, crossingCheck: true);
        }
    }

    static bool ObjectSlot(TypeNode type) => Unwrap(type) is TypeNode.Fqn { Name: "object" or "System.Object" };
}
