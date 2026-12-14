using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FaithfulHints
{
    // Select the same source declaration at every rendering clock.
    internal static BirCallStatic ValueDescription(IBirExpression operand, CollKind? family, TypeNode.Fqn view,
        Func<BirCallStatic, BirCallStatic> bindRuntimeHelper, ReferenceMetadataIndex refs)
    {
        IBirExpression preference = new BirConstant { Type = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")), Value = new BirLiteral.NullLiteral() };
        if (view != null)
        {
            if (family == CollKind.Map)
                preference = MemberCallSubstitution.StaticMapPreferenceValue(view, refs, MemberCallSubstitution.CollectionOperationPhase.Source);
            else if (MemberCallSubstitution.CollectionPreferenceType(view, refs,
                family == CollKind.Set ? "System.Collections.Generic.IReadOnlySet`1" : "System.Collections.Generic.IReadOnlyCollection`1",
                MemberCallSubstitution.CollectionOperationPhase.Source) is { } token)
                preference = new BirClassReference { Type = token };
        }
        var any = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any"));
        var familyType = new TypeNode.Fqn("kotlin.Int");
        return bindRuntimeHelper(new BirCallStatic {
            Owner = new TypeNode.Fqn("DotKt.Runtime.CompilerServices.ValueDescriptionRuntimeKt"), Method = "kotlinValueDescription",
            Sig = new TypeNode[] { any, any, familyType }, Ret = new TypeNode.Fqn("kotlin.String"),
            Args = new IBirExpression[] { operand, preference, new BirConstant {
                Type = familyType,
                Value = new BirLiteral.IntegerLiteral(family switch { CollKind.Coll => 0, CollKind.Set => 1, CollKind.Map => 2, _ => -1 }),
            } },
        });
    }
}

static partial class FaithfulHintRecognition
{
    enum RenderSite { Object, Print, Concat }
    enum Renderer { None, Description }
    readonly record struct Rendering(Renderer Kind, FaithfulHints.CollKind? Collection = null, TypeNode.Fqn View = null);

    static Rendering SelectRendering(RenderSite site, TypeNode surface, TypeNode value)
    {
        // Convert each template operand before evaluating the next. Deferring a
        // concrete object's ToString to CLR Concat would reorder it past a generic operand.
        if (surface is TypeNode.Fqn { Name: "kotlin.String" or "System.String" or "string" }) return default;
        if (!(site == RenderSite.Print && FaithfulHints.IsStarProjectedColl(surface)))
        {
            foreach (var view in new[] { surface, site == RenderSite.Object ? null : value })
                if (FaithfulHints.ClassifyColl(view) is { } collection)
                    return new(Renderer.Description, collection.kind, FaithfulHints.Unwrap(view) as TypeNode.Fqn);
        }
        return new(Renderer.Description);
    }

    static IBirExpression Render(IBirExpression operand, Rendering rendering, Func<BirCallStatic, BirCallStatic> bindRuntimeHelper,
        ReferenceMetadataIndex refs) => rendering.Kind switch {
        Renderer.Description => FaithfulHints.ValueDescription(operand, rendering.Collection, rendering.View, bindRuntimeHelper, refs),
        _ => operand,
    };

    // A selected primitive `compareTo` overload whose domain is Double or Float keeps Kotlin's total order (NaN
    // greatest, -0.0 below 0.0) through the runtime helper; the domain follows the overload, not the receiver.
    static BirCallStatic FloatComparison(BirCallInstance call, RangeConstructionLowering.SelectsStdlibDeclaration selectsStdlib)
    {
        if (!call.Recv.HasValue || call.Args.OrDefault() is not [{ } argument]) return null;
        var domain = MemberCallSubstitution.PrimitiveComparisonDomain(call, selectsStdlib);
        if (domain is not ("kotlin.Double" or "kotlin.Float")) return null;
        return FaithfulHints.FloatCall(domain == "kotlin.Double" ? "clrDoubleCompare" : "clrFloatCompare",
            MemberCallSubstitution.ComparisonOperand(call.Recv.Value, call.OwnerType.Value, domain),
            MemberCallSubstitution.ComparisonOperand(argument, call.Sig.Value[0], domain));
    }

    internal static BirGraphValue Apply(BirGraphValue root, Func<BirCallStatic, BirCallStatic> bindRuntimeHelper,
        ReferenceMetadataIndex refs, NumericTextOperands numericText = null, Func<BirCallStatic, bool> selectsConsolePrint = null,
        RangeConstructionLowering.SelectsStdlibDeclaration selectsStdlib = null)
        => SourceGraphRewrite.Rewrite(root, (node, scope) => node switch {
            BirObjectMethod value => Transform(value, scope, numericText, bindRuntimeHelper, refs),
            BirCallInstance value when AnySlotRebind.IsVirtualToString(value)
                && value.Recv.HasValue && value.Args.OrEmpty().Length == 0 =>
                Transform(new BirObjectMethod { Method = "ToString", Recv = value.Recv, Sty = value.Sty }, scope, numericText, bindRuntimeHelper, refs),
            BirCallStatic value => Transform(value, scope, selectsConsolePrint, bindRuntimeHelper, refs),
            BirConcat value => Transform(value, scope, bindRuntimeHelper, refs),
            BirCallInstance value when FloatComparison(value, selectsStdlib) is { } comparison => comparison,
            _ => node,
        });

    static BirGraphValue Transform(BirObjectMethod call, IReadOnlyDictionary<string, TypeNode> scope, NumericTextOperands numericText,
        Func<BirCallStatic, BirCallStatic> bindRuntimeHelper, ReferenceMetadataIndex refs)
    {
        if (call.Method.OrDefault() != "ToString" || !call.Recv.HasValue) return call;
        var rendering = SelectRendering(RenderSite.Object, BirGraphStaticType.Surface(call.Recv.Value, scope), null);
        if (rendering.Kind != Renderer.None) return (BirGraphValue)Render(call.Recv.Value, rendering, bindRuntimeHelper, refs);
        if (numericText != null) call.Recv = OptionalField<IBirExpression>.Of(numericText.Select(call.Recv.Value, scope));
        return call;
    }

    static BirGraphValue Transform(BirCallStatic call, IReadOnlyDictionary<string, TypeNode> scope,
        Func<BirCallStatic, bool> selectsConsolePrint, Func<BirCallStatic, BirCallStatic> bindRuntimeHelper,
        ReferenceMetadataIndex refs)
    {
        if (selectsConsolePrint?.Invoke(call) != true || !call.Args.HasValue) return call;
        for (var index = 0; index < call.Args.Value.Length; index++)
        {
            var argument = call.Args.Value[index];
            call.Args.Value[index] = Render(argument,
                SelectRendering(RenderSite.Print, BirGraphStaticType.Surface(argument, scope), BirGraphStaticType.Value(argument, scope)), bindRuntimeHelper, refs);
        }
        return call;
    }

    static BirGraphValue Transform(BirConcat concat, IReadOnlyDictionary<string, TypeNode> scope,
        Func<BirCallStatic, BirCallStatic> bindRuntimeHelper, ReferenceMetadataIndex refs)
    {
        if (concat.Parts.HasValue)
            for (var index = 0; index < concat.Parts.Value.Length; index++)
            {
                var part = concat.Parts.Value[index];
                concat.Parts.Value[index] = Render(part, SelectRendering(RenderSite.Concat,
                    BirGraphStaticType.Surface(part, scope), BirGraphStaticType.Value(part, scope)), bindRuntimeHelper, refs);
            }
        return concat;
    }
}
