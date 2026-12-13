using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Value-position primitive ranges are realized after membership has consumed
// eligible endpoints; user range operators remain ordinary method calls.
static class RangeConstructionLowering
{
    internal static Func<string, (TypeNode.Fqn Owner, string ConstructorId)> SelectConstructors(
        IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex references, bool local)
    {
        var owners = local ? roots.SelectMany(root => root.Types.OrEmpty())
            .ToLookup(type => type.Name.OrDefault(), StringComparer.Ordinal) : null;
        var selected = new Dictionary<string, (TypeNode.Fqn Owner, string ConstructorId)>(StringComparer.Ordinal);
        return name => {
            if (selected.TryGetValue(name, out var constructor)) return constructor;
            var owner = local ? new TypeNode.Fqn(name) : references.SelectedStdlibKotlinType(name, null);
            var id = local
                ? owners[name].Single().Ctors.OrEmpty().Single(ctor => ctor.Primary.OrDefault()).DeclarationId.Value
                : references.SelectedPrimaryConstructorId(owner);
            constructor = (owner, id);
            selected.Add(name, constructor);
            return constructor;
        };
    }

    public static BirFileDeclaration Apply(BirFileDeclaration root, Func<string, (TypeNode.Fqn Owner, string ConstructorId)> select)
        => (BirFileDeclaration)SourceGraphRewrite.Rewrite(root, (node, _) => Rewrite(node, select));

    internal delegate bool SelectsStdlibDeclaration(string id, string owner, string name, int parameters, bool isStatic);

    // The range a primitive `rangeTo`/`rangeUntil` builds is the one its SELECTED overload returns. Kotlin primitive
    // members are bodyless in application BIR, so the selection is the exact builtin reference owner + member + the
    // selected parameter type; in the stdlib itself the same member also carries its source declaration ID, which must
    // name that member. The result follows the overload, never the receiver alone: `Int.rangeTo(Long)` is a LongRange.
    internal static string IntrinsicRange(BirCallInstance call, SelectsStdlibDeclaration selectsStdlib = null)
    {
        var member = call.Method.OrDefault();
        if (member is not ("rangeTo" or "rangeUntil")
            || call.ExternalMember.HasValue
            || call.OwnerType.OrDefault() is not TypeNode.Fqn { DeclarationAssembly: null, Args: null } owner
            || owner.ProducerRelative == true
            || call.Sig.OrDefault() is not [TypeNode.Fqn { DeclarationAssembly: null, Args: null } parameter]
            || call.DeclarationId.OrDefault() is { } id && selectsStdlib?.Invoke(id, owner.Name, member, 1, false) != true) return null;
        static bool Integral(string name) => name is "kotlin.Byte" or "kotlin.Short" or "kotlin.Int" or "kotlin.Long";
        return (owner.Name, parameter.Name) switch {
            ("kotlin.Char", "kotlin.Char") => "kotlin.ranges.CharRange",
            var (left, right) when Integral(left) && Integral(right) =>
                left == "kotlin.Long" || right == "kotlin.Long" ? "kotlin.ranges.LongRange" : "kotlin.ranges.IntRange",
            _ => null,
        };
    }

    internal static TypeNode.Fqn RangeEndpoint(string range) => new(range switch {
        "kotlin.ranges.LongRange" => "kotlin.Long",
        "kotlin.ranges.CharRange" => "kotlin.Char",
        _ => "kotlin.Int",
    });

    // An endpoint whose selected parameter type is narrower than the range's element widens to it.
    internal static IBirExpression Endpoint(IBirExpression value, TypeNode declared, TypeNode.Fqn endpoint)
        => declared is TypeNode.Fqn { Name: var name } && name == endpoint.Name ? value
            : new BirConvert { To = endpoint, E = OptionalField<IBirExpression>.Of(value) };

    static BirGraphValue Rewrite(BirGraphValue node, Func<string, (TypeNode.Fqn Owner, string ConstructorId)> select)
    {
        if (node is not BirCallInstance call || IntrinsicRange(call) is not { } range || !call.Recv.HasValue
            || call.Args.OrDefault() is not { Length: 1 } args) return node;
        var endpoint = RangeEndpoint(range);
        var start = Endpoint(call.Recv.Value, call.OwnerType.Value, endpoint);
        var end = Endpoint(args[0], call.Sig.Value[0], endpoint);
        if (call.Method.Value == "rangeUntil")
            end = new BirBinaryOperation {
                Op = "-", Lhs = OptionalField<IBirExpression>.Of(end),
                Rhs = OptionalField<IBirExpression>.Of(new BirConstant {
                    Type = new TypeNode.Fqn(endpoint.Name == "kotlin.Long" ? "kotlin.Long" : "kotlin.Int"),
                    Value = new BirLiteral.IntegerLiteral(1),
                }),
            };
        var target = select(range);
        return new BirNew { Type = target.Owner, ConstructorDeclarationId = target.ConstructorId,
            ArgTypes = new TypeNode[] { endpoint, endpoint }, Args = new[] { start, end } };
    }
}
