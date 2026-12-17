using System;
using System.Collections.Generic;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Primitive membership evaluates lo, hi, subject once in Kotlin order. Only
// common Q1 re-readable values may move/duplicate; other values use the existing
// declared slot types, not a reconstructed static type.
static class RangeMembershipLowering
{
    static int _counter;
    static readonly HashSet<string> RangeOwners = new(System.StringComparer.Ordinal)
    { "kotlin.ranges.IntRange", "kotlin.ranges.LongRange", "kotlin.ranges.CharRange" };
    public static BirFileDeclaration Apply(BirFileDeclaration root, RangeConstructionLowering.SelectsStdlibDeclaration selectsStdlibMember,
        Func<TypeNode.Fqn, bool> selectsStdlibType)
        => (BirFileDeclaration)SourceGraphRewrite.Rewrite(root, (node, _) => Rewrite(node, selectsStdlibMember, selectsStdlibType));

    // Only the selected stdlib `contains` of a primitive range, over bounds from a selected primitive range operator
    // or the stdlib `until`, expands; a member merely spelled `contains`/`until` keeps its own declaration.
    static BirGraphValue Rewrite(BirGraphValue node, RangeConstructionLowering.SelectsStdlibDeclaration selectsStdlibMember,
        Func<TypeNode.Fqn, bool> selectsStdlibType)
    {
        if (node is not BirCallInstance call
            || call.OwnerType.OrDefault() is not TypeNode.Fqn owner || !RangeOwners.Contains(owner.Name)
            || call.DeclarationId.OrDefault() is not { } selected || !selectsStdlibMember(selected, owner.Name, "contains", 1, false)
            || !selectsStdlibType(owner)
            || call.Args.OrDefault() is not { Length: 1 } args || args[0] == null
            || ExtractBounds(call.Recv.OrDefault(), selectsStdlibMember) is not { } bounds)
            return node;
        var statements = new List<IBirStatement>();
        var site = System.Threading.Interlocked.Increment(ref _counter);
        var lo = Bind(bounds.Lo, bounds.LoType, "lo", site, statements);
        var hi = Bind(bounds.Hi, bounds.HiType, "hi", site, statements);
        var subjectType = call.Sig.OrDefault() is { Length: > 0 } signature ? signature[0] : null;
        var subject = Bind(args[0], subjectType, "in", site, statements);
        // Incomplete current source remains with its validation/resolution owner.
        if (lo == null || hi == null || subject == null) return node;
        var core = new BirConditional {
            Cond = OptionalField<IBirExpression>.Of(Binary(">=", Clone(subject), Clone(lo))),
            Then = OptionalField<IBirExpression>.Of(Binary(bounds.Comparison, Clone(subject), Clone(hi))),
            Else = OptionalField<IBirExpression>.Of(new BirConstant {
                Type = new TypeNode.Fqn("kotlin.Boolean"), Value = new BirLiteral.BooleanLiteral(false),
            }),
        };
        return statements.Count == 0 ? core : new BirValueBlock {
            Stmts = statements.ToArray(), Result = OptionalField<IBirExpression>.Of(core),
        };
    }

    static IBirExpression Bind(IBirExpression value, TypeNode slotType, string role, int site,
        List<IBirStatement> statements)
    {
        if (ValueStability.IsReReadable(((BirGraphNode)value).Tag,
            value is BirEnumValue { Underlying.HasValue: true, PhysicalValue.HasValue: true })) return value;
        if (slotType == null) return null;
        var name = "__range" + role + "$" + site;
        statements.Add(new BirVariable { Name = name, Type = OptionalField<TypeNode>.Of(slotType),
            Init = OptionalField<IBirExpression>.Of(value) });
        return new BirLocal { Name = name };
    }

    readonly record struct Bounds(IBirExpression Lo, IBirExpression Hi, TypeNode LoType, TypeNode HiType, string Comparison);

    static Bounds? ExtractBounds(IBirExpression receiver, RangeConstructionLowering.SelectsStdlibDeclaration selectsStdlibMember)
    {
        if (PrimitiveOperatorLowering.SelectedOperation((BirGraphValue)receiver, selectsStdlibMember) is { } member
            && RangeConstructionLowering.IntrinsicRange(member) is { } range
            && member.Recv.HasValue && member.Args.OrDefault() is { Length: 1 } args && args[0] != null)
        {
            // Both bounds take the selected overload's range element, as the constructed range would.
            var endpoint = RangeConstructionLowering.RangeEndpoint(range);
            return new(RangeConstructionLowering.Endpoint(member.Recv.Value, member.OwnerType.Value, endpoint),
                RangeConstructionLowering.Endpoint(args[0], member.Sig.Value[0], endpoint), endpoint, endpoint,
                member.Op.Value == "rangeUntil" ? "<" : "<=");
        }
        if (receiver is BirCallStatic extension
            && extension.DeclarationId.OrDefault() is { } id && selectsStdlibMember(id, ForInLowering.RangesFacade, "until", 2, true)
            && extension.Sig.OrDefault() is { Length: 2 } slots
            && extension.Args.OrDefault() is { Length: 2 } values && values[0] != null && values[1] != null)
            return new(values[0], values[1], slots[0], slots[1], "<");
        return null;
    }

    static IBirExpression Clone(IBirExpression value) => (IBirExpression)((BirGraphValue)value).DeepClone();
    static BirBinaryOperation Binary(string op, IBirExpression left, IBirExpression right) => new() {
        Op = op, Lhs = OptionalField<IBirExpression>.Of(left), Rhs = OptionalField<IBirExpression>.Of(right),
    };
}
