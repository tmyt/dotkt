using System;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Realize the remaining Kotlin forIn sources. Native iteration is lowered
// earlier, from the selected protocol in the authored iterator initializer.
static partial class ForInLowering
{
    const string IntRangeFqn = "kotlin.ranges.IntRange";
    internal const string IntProgressionFqn = "kotlin.ranges.IntProgression";
    static int _tmp;

    internal const string RangesFacade = "kotlin.ranges._RangesKt";

    public static BirFileDeclaration Apply(BirFileDeclaration root, bool stdlibBuild, RangeConstructionLowering.SelectsStdlibDeclaration selectsStdlibRanges,
        Func<TypeNode.Fqn, TypeNode.Fqn> selectStdlibType)
    {
        Walk(root);
        return root;

        // Preorder preserves outer-before-inner allocation.
        BirGraphValue Walk(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return node;
            var current = node is BirForIn loop
                ? Rewrite(loop, stdlibBuild, selectsStdlibRanges, selectStdlibType) : node;
            current.VisitChildSlots(slot => slot.Replace(Walk(slot.Value)));
            return current;
        }
    }

    static BirGraphValue Rewrite(BirForIn loop, bool stdlibBuild, RangeConstructionLowering.SelectsStdlibDeclaration selectsStdlibRanges,
        Func<TypeNode.Fqn, TypeNode.Fqn> selectStdlibType)
    {
        // Only a direct initializer exposes its receiver as an independent
        // range operand. Never discard a call's evaluation prelude.
        if (loop.Iterator.Value.Init.OrDefault() is not BirCallInstance { Recv.HasValue: true } iterator)
            return Protocol(loop);
        var type = loop.SrcType.OrDefault();
        if (type is TypeNode.Fqn owner && (owner.Name == IntRangeFqn || stdlibBuild && owner.Name == IntProgressionFqn))
        {
            var selected = stdlibBuild
                ? owner.DeclarationAssembly == null && owner.ProducerRelative != true ? owner : null
                : selectStdlibType(owner);
            if (selected != null) return BuildForRange(loop, iterator.Recv, selected);
        }
        if (!stdlibBuild && TryBuildDownTo(loop, iterator.Recv.Value, selectsStdlibRanges, selectStdlibType) is { } descending) return descending;
        return Protocol(loop);
    }

    internal static BirBlock Protocol(BirForIn loop) => new() {
        Body = new IBirStatement[] {
            loop.Iterator.Value,
            new BirWhile {
                Label = loop.Label, Cond = loop.HasNext,
                Body = new IBirStatement[] {
                    new BirVariable { Name = loop.Var, Type = loop.Elem, Init = loop.Next },
                }.Concat(loop.Body.OrEmpty()).ToArray(),
            },
        },
    };

    static BirBlock TryBuildDownTo(BirForIn loop, IBirExpression receiver, RangeConstructionLowering.SelectsStdlibDeclaration selectsStdlibRanges, Func<TypeNode.Fqn, TypeNode.Fqn> selectStdlibType)
    {
        // The counter is Int32, so wider progressions keep their authored loop.
        if (loop.SrcType.OrDefault() is not TypeNode.Fqn { Name: IntProgressionFqn } owner || selectStdlibType(owner) == null
            || receiver is not BirCallStatic source
            || source.Args.OrDefault() is not { Length: 2 } args
            || source.Sig.OrDefault() is not { Length: 2 } sig
            // The selected stdlib `downTo` decides the loop shape; a same-named extension is an ordinary call.
            || source.DeclarationId.OrDefault() is not { } selected || !selectsStdlibRanges(selected, RangesFacade, "downTo", 2, true))
            return null;
        var id = System.Threading.Interlocked.Increment(ref _tmp);
        var from = "$downTo$" + id + "$from";
        var to = "$downTo$" + id + "$to";
        return new BirBlock { Body = new IBirStatement[] {
            new BirVariable { Name = from, Type = OptionalField<TypeNode>.Of(sig[0]), Init = OptionalField<IBirExpression>.Of(args[0]) },
            new BirVariable { Name = to, Type = OptionalField<TypeNode>.Of(sig[1]), Init = OptionalField<IBirExpression>.Of(args[1]) },
            new BirFor {
                Label = loop.Label.IsPresent ? loop.Label : OptionalField<string>.Null,
                Var = loop.Var.IsPresent ? loop.Var : OptionalField<string>.Null,
                From = OptionalField<IBirExpression>.Of(new BirLocal { Name = from }),
                To = OptionalField<IBirExpression>.Of(new BirLocal { Name = to }),
                Cmp = ">=", Step = -1, Body = loop.Body.IsPresent ? loop.Body : OptionalField<IBirStatement[]>.Null,
            },
        } };
    }

    static BirForRange BuildForRange(BirForIn loop, OptionalField<IBirExpression> receiver, TypeNode.Fqn selectedRange) => new() {
        Label = loop.Label.IsPresent ? loop.Label : OptionalField<string>.Null,
        Var = loop.Var.IsPresent ? loop.Var : OptionalField<string>.Null,
        Range = receiver,
        RangeType = selectedRange,
        Body = loop.Body.IsPresent ? loop.Body : OptionalField<IBirStatement[]>.Null,
    };

}
