using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class PrimitiveOperatorLowering
{
    // Realize integral comparison after portable payload capture, but before
    // reference and implementation builds diverge: base arguments survive stripping.
    internal static BirGraphValue Apply(BirGraphValue root, RangeConstructionLowering.SelectsStdlibDeclaration selectsStdlib,
        ReferenceMetadataIndex refs)
        => SourceGraphRewrite.Rewrite(root, (node, scope) =>
            SelectedOperation(node, selectsStdlib, "compareTo") is { } comparison
                && IntegralComparison(comparison, refs) is { } result ? result : RewriteNode(node, scope, selectsStdlib, refs));

    // Kotlin compares in the wider numeric type of the two (Int.compareTo(Double) as Double, Long.compareTo(Float) as
    // Float, and Byte/Short widen to Int); Char and Boolean compare only with themselves. Null when the pair is not a
    // primitive overload, so the receiver alone never picks the domain.
    internal static string PrimitiveComparisonDomain(BirGraphValue node,
        RangeConstructionLowering.SelectsStdlibDeclaration selectsStdlib = null)
    {
        static int Rank(string name) => name switch {
            "kotlin.Byte" => 1, "kotlin.Short" => 2, "kotlin.Int" => 3, "kotlin.Long" => 4,
            "kotlin.Float" => 5, "kotlin.Double" => 6, _ => 0,
        };
        if (SelectedOperation(node, selectsStdlib, "compareTo") is not { } call
            || call.OwnerType.Value is not TypeNode.Fqn receiver
            || call.Sig.OrDefault() is not [TypeNode.Fqn { DeclarationAssembly: null, Args: null, ProducerRelative: not true } argument])
            return null;
        var name = receiver.Name;
        if (name == argument.Name && name is "kotlin.Char" or "kotlin.Boolean") return name;
        var (left, right) = (Rank(name), Rank(argument.Name));
        if (left == 0 || right == 0) return null;
        return Math.Max(3, Math.Max(left, right)) switch {
            3 => "kotlin.Int", 4 => "kotlin.Long", 5 => "kotlin.Float", _ => "kotlin.Double",
        };
    }

    // An operand of a primitive comparison widens to the selected overload's domain.
    internal static IBirExpression ComparisonOperand(IBirExpression value, TypeNode declared, string domain)
        => declared is TypeNode.Fqn { Name: var name } && ReferenceMetadataIndex.BareOwnerFqn(name) == domain ? value
            : new BirConvert { To = new TypeNode.Fqn(domain), E = OptionalField<IBirExpression>.Of(value) };

    // The physical target for the already selected Kotlin comparison domain.
    static string CompareToBclTarget(string name) => name switch
    {
        "kotlin.Int" => "System.Int32",
        "kotlin.Long" => "System.Int64",
        "kotlin.Char" => "System.Char",
        "kotlin.Boolean" => "System.Boolean",
        _ => null,
    };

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

    internal static BirGraphValue RewriteNode(BirGraphValue node, IReadOnlyDictionary<string, TypeNode> locals,
        RangeConstructionLowering.SelectsStdlibDeclaration selectsStdlib, ReferenceMetadataIndex refs)
        // Imported defaults materialize between the early and post-splice walks.
        => FailureIntrinsicLowering.Rewrite(node, refs) ?? (BirGraphValue)TypedOperator(node, locals, selectsStdlib) ?? node;

    // A primitive recipe belongs to Kotlin vocabulary, never to a selected native or bound method.
    // For a declared stdlib operation the ID, not its display spelling, must authorize that role.
    internal static BirPrimitiveOperation SelectedOperation(BirGraphValue node,
        RangeConstructionLowering.SelectsStdlibDeclaration selectsStdlib, string role = null)
    {
        if (node is BirPrimitiveOperation op)
            return op.OwnerType.OrDefault() is TypeNode.Fqn { DeclarationAssembly: null, ProducerRelative: not true,
                Args: null } primitive && PrimitiveOpFq.Contains(primitive.Name)
                && (role == null || op.Op.OrDefault() == role) ? op : null;
        if (node is not BirCallInstance call || call.DeclarationId.OrDefault() is not { } id
            || call.NativeMethodKey.HasValue || call.MemberRef.HasValue || call.ExternalMember.HasValue
            || call.LocalMethodDefinition != null || call.LocalMethodDefinitionSlot.HasValue
            || call.OwnerType.OrDefault() is not TypeNode.Fqn { DeclarationAssembly: null,
                ProducerRelative: not true, Args: null } owner
            || owner.Name != "kotlin.String" && !PrimitiveOpFq.Contains(owner.Name)) return null;
        role ??= call.Method.OrDefault();
        if (role == null || selectsStdlib?.Invoke(id, owner.Name, role, call.Sig.OrEmpty().Length, false) != true)
            return null;
        return new BirPrimitiveOperation {
            Op = role, OwnerType = owner, Recv = call.Recv, Args = call.Args, Sig = call.Sig,
            Ret = call.DynRet.HasValue ? call.DynRet : call.Ret, Sty = call.Sty,
        };
    }

    internal enum OperatorForm { Binary, Unary, Step }

    internal static (string Symbol, OperatorForm Form)? PrimitiveMemberOperator(string owner, string member, int arity)
    {
        if (member == null || !PrimitiveOpFq.Contains(owner)) return null;
        if (arity == 1 && ArithOp.TryGetValue(member, out var binary))
            return (ArithmeticSymbol(owner, member, binary), OperatorForm.Binary);
        if (arity == 0 && UnaryOp.TryGetValue(member, out var unary))
            return (unary, OperatorForm.Unary);
        if (arity == 0 && member is "inc" or "dec")
            return (member == "inc" ? "+" : "-", OperatorForm.Step);
        return null;
    }

    static IBirExpression TypedOperator(BirGraphValue node, IReadOnlyDictionary<string, TypeNode> locals,
        RangeConstructionLowering.SelectsStdlibDeclaration selectsStdlib = null)
    {
        if (node is BirIrOperation call) return TypedIntrinsic(call, locals);
        if (SelectedOperation(node, selectsStdlib) is not { } memberCall
            || memberCall.Op.OrDefault() is not { } member) return null;
        var args = memberCall.Args.OrEmpty();
        var owner = (TypeNode.Fqn)memberCall.OwnerType.Value;
        var ownerName = owner.Name;
        var receiver = memberCall.Recv.OrDefault();
        if (ownerName == "kotlin.String" && member == "plus" && args.Length == 1)
            return new BirConcat { Parts = new[] { CloneOperand(receiver), CloneOperand(args[0]) } };
        if (PrimitiveMemberOperator(ownerName, member, args.Length) is not { } operation) return null;
        var (symbol, form) = operation;
        if (form == OperatorForm.Binary)
        {
            var left = TypedOperand(receiver, owner);
            var right = TypedOperand(args[0], memberCall.Sig.OrEmpty().ElementAtOrDefault(0));
            if (symbol is "<<" or ">>" or ">>>")
                right = Binary("&", right, Integer(ShiftMask(ownerName)));
            // A binOp has no result slot: its type is its left operand's. A receiver narrower than the declared
            // result (Int + Long) widens here, while the selected operation still states that result.
            else if (!NarrowResultFq.Contains(ownerName) && memberCall.Ret.OrDefault() is TypeNode.Fqn result)
                left = ComparisonOperand(left, owner, result.Name);
            return TypedDeclaredReturn(memberCall, ownerName, Binary(symbol, left, right));
        }
        return TypedDeclaredReturn(memberCall, ownerName, form == OperatorForm.Unary
            ? new BirUnaryOperation { Op = symbol, E = OptionalField<IBirExpression>.Of(TypedOperand(receiver, owner)) }
            : Binary(symbol, TypedOperand(receiver, owner), Integer(1)));
    }

    static IBirExpression TypedIntrinsic(BirIrOperation call, IReadOnlyDictionary<string, TypeNode> locals)
    {
        var args = call.Args.OrEmpty();
        if (args.Length != 2) return null;
        var left = args[0];
        var right = args[1];
        var member = call.Op.Value;
        if (CompareOp.TryGetValue(member, out var comparison))
            return Binary(comparison, TypedCompareOperand(left, right, locals), TypedCompareOperand(right, left, locals));
        if (member == "EQEQ")
        {
            if (KotlinEqualityLowering.NullComparison(left, right) is { } nullCheck) return nullCheck;
            var leftSurface = BirGraphStaticType.Surface(left, locals);
            var rightSurface = BirGraphStaticType.Surface(right, locals);
            if (leftSurface is TypeNode.Fqn ls && EqEqPrimFq.Contains(ls.Name)
                && rightSurface is TypeNode.Fqn rs && EqEqPrimFq.Contains(rs.Name))
                return Binary("==", Cast(leftSurface, CloneOperand(left)), Cast(rightSurface, CloneOperand(right)));
            var leftValue = BirGraphStaticType.Value(left, locals);
            var rightValue = BirGraphStaticType.Value(right, locals);
            if (leftValue != null && rightValue != null)
            {
                if (FaithfulHints.IsNonNullFqn(leftValue, "kotlin.Double") && FaithfulHints.IsNonNullFqn(rightValue, "kotlin.Double"))
                    return FaithfulHints.FloatCall("clrDoubleEquals", CloneOperand(FaithfulHints.StripAnyCast(left)),
                        CloneOperand(FaithfulHints.StripAnyCast(right)));
                if (FaithfulHints.IsNonNullFqn(leftValue, "kotlin.Float") && FaithfulHints.IsNonNullFqn(rightValue, "kotlin.Float"))
                    return FaithfulHints.FloatCall("clrFloatEquals", CloneOperand(FaithfulHints.StripAnyCast(left)),
                        CloneOperand(FaithfulHints.StripAnyCast(right)));
                if (NullableFloatElem(leftValue) is string element && NullableFloatElem(rightValue) == element)
                    return TypedNullableFloatEquality(left, true, right, true, element, totalOrder: true);
            }
            return KotlinEqualityLowering.Call(left, right, nullSafe: true);
        }
        if (member == "EQEQEQ") return Binary("===", CloneOperand(left), CloneOperand(right));
        if (member == "ieee754equals")
        {
            var leftFloat = FloatOperand(BirGraphStaticType.Surface(left, locals));
            var rightFloat = FloatOperand(BirGraphStaticType.Surface(right, locals));
            if (leftFloat is { } lf && rightFloat is { } rf && (lf.nullable || rf.nullable))
                return TypedNullableFloatEquality(left, lf.nullable, right, rf.nullable,
                    lf.nullable ? lf.elem : rf.elem, totalOrder: false);
            return Binary("==", TypedCompareOperand(left, right, locals), TypedCompareOperand(right, left, locals));
        }
        return null;
    }

    static IBirExpression TypedCompareOperand(IBirExpression operand, IBirExpression other,
        IReadOnlyDictionary<string, TypeNode> locals)
    {
        var type = BirGraphStaticType.Surface(operand, locals);
        if (type is TypeNode.Nullable nullable && nullable.Of is TypeNode.Fqn named && ComparePrimFq.Contains(named.Name))
            return new BirNullableValue { Elem = nullable.Of, E = OptionalField<IBirExpression>.Of(CloneOperand(operand)) };
        if (type is TypeNode.Fqn primitive && ComparePrimFq.Contains(primitive.Name))
            return Cast(type, CloneOperand(operand));
        if (type is TypeNode.Fqn { Name: "kotlin.Any" })
        {
            var otherType = BirGraphStaticType.Surface(other, locals);
            if (otherType != null && otherType is not TypeNode.Fqn { Name: "kotlin.Any" })
                return Cast(otherType, CloneOperand(operand));
        }
        return CloneOperand(operand);
    }

    static BirValueBlock TypedNullableFloatEquality(IBirExpression left, bool leftNullable,
        IBirExpression right, bool rightNullable, string elementName, bool totalOrder)
        => LiftNullableEquality(CloneOperand(left), leftNullable, CloneOperand(right), rightNullable,
            new TypeNode.Fqn(elementName), new TypeNode.Fqn("kotlin.Boolean"), totalOrder);

    // Evaluate both sides exactly once. Physical identity uses the same lifted
    // primitive comparison, but binds new Nullable accesses at creation time.
    internal static BirValueBlock LiftNullableEquality(IBirExpression left, bool leftNullable,
        IBirExpression right, bool rightNullable, TypeNode.Fqn element, TypeNode flag,
        bool totalOrder, Action<BirGraphValue> bind = null)
    {
        var leftName = FreshNullableEqualityTemporary();
        var rightName = FreshNullableEqualityTemporary();
        BirConstant Boolean(bool value) => new() { Type = flag, Value = new BirLiteral.BooleanLiteral(value) };
        IBirExpression Access(BirGraphValue node)
        {
            bind?.Invoke(node);
            return (IBirExpression)node;
        }
        BirLocal Local(string name) => new() { Name = name };
        BirVariable Variable(string name, IBirExpression init, bool nullable) => new() {
            Name = name, Type = nullable ? new TypeNode.Nullable(element) : element,
            Init = OptionalField<IBirExpression>.Of(init),
        };
        IBirExpression HasValue(string name, bool nullable) => nullable
            ? Access(new BirNullableHasValue { Elem = element, E = Local(name) }) : Boolean(true);
        IBirExpression Value(string name, bool nullable) => nullable
            ? Access(new BirNullableValue { Elem = element, E = Local(name) }) : Local(name);
        var present = totalOrder
            ? (IBirExpression)FaithfulHints.FloatCall(element.Name == "kotlin.Double" ? "clrDoubleEquals" : "clrFloatEquals",
                Value(leftName, leftNullable), Value(rightName, rightNullable))
            : Binary("==", Value(leftName, leftNullable), Value(rightName, rightNullable));
        return new BirValueBlock {
            Type = flag,
            Stmts = new IBirStatement[] { Variable(leftName, left, leftNullable), Variable(rightName, right, rightNullable) },
            Result = new BirConditional {
                Cond = Binary("==", HasValue(leftName, leftNullable), HasValue(rightName, rightNullable)),
                Then = new BirConditional {
                    Cond = OptionalField<IBirExpression>.Of(HasValue(leftName, leftNullable)),
                    Then = OptionalField<IBirExpression>.Of(present), Else = Boolean(true),
                },
                Else = Boolean(false),
            },
        };
    }

    static IBirExpression TypedDeclaredReturn(BirPrimitiveOperation call, string owner, IBirExpression bare)
        => NarrowResultFq.Contains(owner) && call.Ret.OrDefault() is TypeNode.Fqn declared
            ? new BirConvert { To = new TypeNode.Fqn(declared.Name), E = OptionalField<IBirExpression>.Of(bare) } : bare;

    static IBirExpression CloneOperand(IBirExpression expression)
        => expression == null ? null : (IBirExpression)((BirGraphValue)expression).DeepClone();
    // Preserve the selected primitive receiver/parameter boundary even before
    // inline expansion or source erasure changes the operand's physical type.
    static IBirExpression TypedOperand(IBirExpression expression, TypeNode target)
        => target == null ? CloneOperand(expression) : Cast(target, CloneOperand(expression));
    static BirCast Cast(TypeNode type, IBirExpression expression)
        => new() { Type = type, E = OptionalField<IBirExpression>.Of(expression) };
    static BirBinaryOperation Binary(string op, IBirExpression left, IBirExpression right)
        => new() { Op = op, Lhs = OptionalField<IBirExpression>.Of(left), Rhs = OptionalField<IBirExpression>.Of(right) };
    static BirConstant Integer(int value)
        => new() { Type = new TypeNode.Fqn("kotlin.Int"), Value = new BirLiteral.IntegerLiteral(value) };
}
