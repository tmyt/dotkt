using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FaithfulHints
{
    // Owning producers transfer each operand once. The shared specification owns
    // helper selection/signatures, independently of either graph representation.
    internal static BirCallStatic ValueDescription(IBirExpression operand, CollKind? family, TypeNode.Fqn view)
    {
        IBirExpression preference = new BirConstant { Type = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")), Value = new BirLiteral.NullLiteral() };
        if (view != null)
        {
            if (family == CollKind.Map)
                preference = MemberCallSubstitution.StaticMapPreferenceValue(view, null, MemberCallSubstitution.CollectionOperationPhase.Source);
            else if (MemberCallSubstitution.CollectionPreferenceType(view, null,
                family == CollKind.Set ? "System.Collections.Generic.IReadOnlySet`1" : "System.Collections.Generic.IReadOnlyCollection`1",
                MemberCallSubstitution.CollectionOperationPhase.Source) is { } token)
                preference = new BirClassReference { Type = token };
        }
        return Helper(DescriptionRenderer(), new[] { operand, preference, new BirConstant {
            Type = new TypeNode.Fqn("kotlin.Int"),
            Value = new BirLiteral.IntegerLiteral(family switch { CollKind.Coll => 0, CollKind.Set => 1, CollKind.Map => 2, _ => -1 }),
        } });
    }

    static BirCallStatic Helper(HelperSpecification specification, IBirExpression[] arguments)
    {
        var call = new BirCallStatic {
            Owner = new TypeNode.Fqn(specification.Owner), Method = specification.Method,
            Sig = specification.Signature, Args = arguments,
            TypeArgs = specification.TypeArguments == null ? default : OptionalField<TypeNode[]>.Of(specification.TypeArguments),
        };
        return _bindHelper?.Invoke(call) ?? call;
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

    static IBirExpression Render(IBirExpression operand, Rendering rendering) => rendering.Kind switch {
        Renderer.Description => TextResult(FaithfulHints.ValueDescription(operand, rendering.Collection, rendering.View)),
        _ => operand,
    };

    static BirCallStatic TextResult(BirCallStatic call) => call with { Ret = new TypeNode.Fqn("kotlin.String") };

    static string ReinterpretElement(string method, TypeNode receiver, IReadOnlySet<string> localTopLevelFns)
    {
        var (source, element) = method switch {
            "toByteArray" => ("kotlin.UByteArray", "kotlin.Byte"),
            "toUByteArray" => ("kotlin.ByteArray", "kotlin.UByte"),
            _ => ((string)null, null),
        };
        return source != null && !localTopLevelFns.Contains(method) && receiver is TypeNode.Fqn owner && owner.Name == source
            ? element : null;
    }

    static string CompareHelper(string method, TypeNode owner) => method == "compareTo" && owner is TypeNode.Fqn named
        ? ReferenceMetadataIndex.BareOwnerFqn(named.Name) switch {
            "kotlin.Double" => "clrDoubleCompare", "kotlin.Float" => "clrFloatCompare", _ => null,
        } : null;

    internal static BirGraphValue Apply(BirGraphValue root, IReadOnlySet<string> localTopLevelFns,
        NumericTextOperands numericText = null, Func<BirCallStatic, bool> selectsConsolePrint = null)
        => SourceGraphRewrite.Rewrite(root, (node, scope) => node switch {
            BirObjectMethod value => Transform(value, scope, numericText),
            BirCallInstance value when AnySlotRebind.IsVirtualToString(value)
                && value.Recv.HasValue && value.Args.OrEmpty().Length == 0 =>
                Transform(new BirObjectMethod { Method = "ToString", Recv = value.Recv, Sty = value.Sty }, scope, numericText),
            BirCallStatic value => Transform(value, scope, localTopLevelFns, selectsConsolePrint),
            BirConcat value => Transform(value, scope),
            BirCallInstance value when CompareHelper(value.Method.OrDefault(), value.OwnerType.OrDefault()) is { } method
                && value.Recv.HasValue && value.Args.HasValue && value.Args.Value.Length == 1 =>
                FaithfulHints.FloatCall(method, value.Recv.Value, value.Args.Value[0]),
            _ => node,
        });

    static BirGraphValue Transform(BirObjectMethod call, IReadOnlyDictionary<string, TypeNode> scope, NumericTextOperands numericText)
    {
        if (call.Method.OrDefault() != "ToString" || !call.Recv.HasValue) return call;
        var rendering = SelectRendering(RenderSite.Object, BirGraphStaticType.Surface(call.Recv.Value, scope), null);
        if (rendering.Kind != Renderer.None) return (BirGraphValue)Render(call.Recv.Value, rendering);
        if (numericText != null) call.Recv = OptionalField<IBirExpression>.Of(numericText.Select(call.Recv.Value, scope));
        return call;
    }

    static BirGraphValue Transform(BirCallStatic call, IReadOnlyDictionary<string, TypeNode> scope,
        IReadOnlySet<string> localTopLevelFns, Func<BirCallStatic, bool> selectsConsolePrint)
    {
        if (call.Owner.OrDefault() == null && call.OwnerType.OrDefault() == null && call.Args.HasValue && call.Args.Value.Length == 1
            && ReinterpretElement(call.Method.OrDefault(), BirGraphStaticType.Surface(call.Args.Value[0], scope), localTopLevelFns) is { } element)
            return new BirCast { Type = new TypeNode.Array(new TypeNode.Fqn(element)), E = OptionalField<IBirExpression>.Of(call.Args.Value[0]) };
        if (selectsConsolePrint?.Invoke(call) != true || !call.Args.HasValue) return call;
        for (var index = 0; index < call.Args.Value.Length; index++)
        {
            var argument = call.Args.Value[index];
            call.Args.Value[index] = Render(argument,
                SelectRendering(RenderSite.Print, BirGraphStaticType.Surface(argument, scope), BirGraphStaticType.Value(argument, scope)));
        }
        return call;
    }

    static BirGraphValue Transform(BirConcat concat, IReadOnlyDictionary<string, TypeNode> scope)
    {
        if (concat.Parts.HasValue)
            for (var index = 0; index < concat.Parts.Value.Length; index++)
            {
                var part = concat.Parts.Value[index];
                concat.Parts.Value[index] = Render(part, SelectRendering(RenderSite.Concat,
                    BirGraphStaticType.Surface(part, scope), BirGraphStaticType.Value(part, scope)));
            }
        return concat;
    }
}
