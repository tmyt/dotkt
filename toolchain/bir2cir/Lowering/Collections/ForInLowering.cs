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

    public static BirFileDeclaration Apply(BirFileDeclaration root, bool stdlibBuild, ReferenceMetadataIndex references) =>
        Apply(root, stdlibBuild, id =>
            references.SelectedReferenceMemberOwner(id) is { Name: "kotlin.ranges._RangesKt", KotlinAssembly: { } scope } &&
            string.Equals(scope, references.CompileStdlibName, StringComparison.OrdinalIgnoreCase),
            references.TrySelectStdlibType);

    static BirFileDeclaration Apply(BirFileDeclaration root, bool stdlibBuild, Func<string, bool> selectsStdlibRanges,
        Func<TypeNode.Fqn, TypeNode.Fqn> selectStdlibType)
    {
        Walk(root);
        return root;

        // Preorder preserves outer-before-inner allocation and does not walk
        // the fallback of a loop whose source has selected a different form.
        BirGraphValue Walk(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return node;
            var current = node is BirForIn loop
                ? Rewrite(loop, stdlibBuild, selectsStdlibRanges, selectStdlibType) : node;
            current.VisitChildSlots(slot => slot.Replace(Walk(slot.Value)));
            return current;
        }
    }

    static BirGraphValue Rewrite(BirForIn loop, bool stdlibBuild, Func<string, bool> selectsStdlibRanges,
        Func<TypeNode.Fqn, TypeNode.Fqn> selectStdlibType)
    {
        var type = loop.SrcType.OrDefault();
        if (type is TypeNode.Fqn owner && (owner.Name == IntRangeFqn || stdlibBuild && owner.Name == IntProgressionFqn))
        {
            var selected = stdlibBuild
                ? owner.DeclarationAssembly == null && owner.ProducerRelative != true ? owner : null
                : selectStdlibType(owner);
            if (selected != null) return BuildForRange(loop, selected);
        }
        if (!stdlibBuild && TryBuildDownTo(loop, selectsStdlibRanges, selectStdlibType) is { } descending) return descending;
        return loop.Fallback.HasValue ? loop.Fallback.Value : loop;
    }

    static BirBlock TryBuildDownTo(BirForIn loop, Func<string, bool> selectsStdlibRanges, Func<TypeNode.Fqn, TypeNode.Fqn> selectStdlibType)
    {
        // The counter is Int32, so wider progressions keep their authored loop.
        if (loop.SrcType.OrDefault() is not TypeNode.Fqn { Name: IntProgressionFqn } owner || selectStdlibType(owner) == null
            || loop.Src.OrDefault() is not BirCallStatic source
            || source.Method.OrDefault() != "downTo" || source.Args.OrDefault() is not { Length: 2 } args
            || source.Sig.OrDefault() is not { Length: 2 } sig
            || source.DeclarationId.OrDefault() is not { } selected || !selectsStdlibRanges(selected))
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

    static BirForRange BuildForRange(BirForIn loop, TypeNode.Fqn selectedRange) => new() {
        Label = loop.Label.IsPresent ? loop.Label : OptionalField<string>.Null,
        Var = loop.Var.IsPresent ? loop.Var : OptionalField<string>.Null,
        Range = loop.Src.IsPresent ? loop.Src : OptionalField<IBirExpression>.Null,
        RangeType = selectedRange,
        Body = loop.Body.IsPresent ? loop.Body : OptionalField<IBirStatement[]>.Null,
    };

}
