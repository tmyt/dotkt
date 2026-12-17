using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class MemberCallSubstitution
{
    // The selected Kotlin declaration and its current lexical operands remain
    // the owning occurrences. This stage alone chooses their CLR call shape;
    // no projected DOM graph is re-read to recover the source decision.
    internal static BirFileDeclaration Apply(BirFileDeclaration root, ReferenceMetadataIndex refs,
        ValueTypeOracle isValue,
        IReadOnlyDictionary<string, string> localPropertyAccessors,
        GenericRepresentationPolicy representations, IReadOnlyDictionary<string, LocalFactory> localFactories,
        IReadOnlySet<string> localDeclarationIds, IReadOnlyDictionary<string, LocalIntrinsic> localIntrinsics,
        RangeConstructionLowering.SelectsStdlibDeclaration selectsStdlib = null)
    {
        _isValue = isValue ?? (_ => false);
        _representations = representations;
        _localFactories = localFactories;
        _localDeclarationIds = localDeclarationIds;
        _localPropertyAccessors = localPropertyAccessors ?? new Dictionary<string, string>();
        RewriteSource(root, refs, new CollectionHelperBinding.CollectionSourceContext(), localIntrinsics, selectsStdlib);
        return root;
    }

    static BirGraphValue RewriteSource(BirGraphValue node, ReferenceMetadataIndex refs,
        CollectionHelperBinding.CollectionSourceContext context, IReadOnlyDictionary<string, LocalIntrinsic> localIntrinsics,
        RangeConstructionLowering.SelectsStdlibDeclaration selectsStdlib)
    {
        if (node is IBirExecutablePayload) return node;
        var childContext = context.Extend(node);
        node.VisitChildSlots(slot => slot.Replace(RewriteSource(slot.Value, refs, childContext, localIntrinsics, selectsStdlib)));
        // Declaration-wide capture already consumed value-spine provenance.
        // Only the chosen physical helper, not this transient marker, continues.
        if (node is BirCast cast) cast.DotktProjectedCollection = default;
        if (node is BirCallStatic call) call.DotktProjectedCollection = default;
        return node switch {
            BirNew value => TransformNew(value, refs) as BirGraphValue ?? value,
            BirSpreadConcat value => (BirGraphValue)TransformSpread(value),
            BirPrimitiveOperation value when IntegralComparison(value, refs) is { } comparison => comparison,
            BirCallInstance value => TransformCall(value, refs, childContext, selectsStdlib) ?? value,
            BirCallStatic value => TransformCall(value, refs, childContext, localIntrinsics) ?? value,
            BirStaticFieldGet value => TransformStaticField(value, refs) as BirGraphValue ?? value,
            BirFieldGet value => TransformStorageField(value) as BirGraphValue ?? value,
            _ => node,
        };
    }
    static BirGraphValue IntegralComparison(BirPrimitiveOperation call, ReferenceMetadataIndex refs)
    {
        if (call.Args.OrDefault() is not [{ } argument] || PrimitiveComparisonDomain(call) is not { } domain
            || CompareToBclTarget(domain) is not { } primitive) return null;
        var owner = ClrMemberResolution.CoreOwner(refs, primitive);
        var receiver = ComparisonOperand(call.Recv.Value, call.OwnerType.Value, domain);
        return ClrMemberResolution.Authored(refs, new BirNativeInstance {
            Type = owner, Method = "CompareTo", ArgTypes = new TypeNode[] { owner },
            Ret = new TypeNode.Fqn("System.Int32"), Recv = OptionalField<IBirExpression>.Of(receiver),
            Args = new[] { ComparisonOperand(argument, call.Sig.Value[0], domain) },
        });
    }
}
