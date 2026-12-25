using System;
using System.Collections.Generic;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class PrimitiveOperatorLowering
{
    internal static void TypedSelfTest()
    {
        var locals = new Dictionary<BirLocalBinding, TypeNode>();
        BirIrOperation Intrinsic(string name, IBirExpression left, IBirExpression right) => new() {
            Op = name, Args = new[] { left, right },
        };
        BirLocal Local(TypeNode type) => new() { Binding = new BirLocalBinding(), Sty = type };
        foreach (var owner in new[] { "kotlin.Int", "kotlin.Long", "kotlin.UInt", "kotlin.ULong" })
        foreach (var member in owner is "kotlin.UInt" or "kotlin.ULong"
                     ? new[] { "shl", "shr" } : new[] { "shl", "shr", "ushr" })
        {
            var distance = new BirCallStatic { Method = "distance", Args = Array.Empty<IBirExpression>() };
            var call = new BirPrimitiveOperation {
                OwnerType = new TypeNode.Fqn(owner), Op = member, Recv = new BirLocal { Binding = new BirLocalBinding() },
                Args = new IBirExpression[] { distance },
            };
            var before = call.DeepClone();
            var actual = (BirGraphValue)TypedOperator(call, locals);
            var mask = owner is "kotlin.Long" or "kotlin.ULong" ? 63 : 31;
            var symbol = member == "shl" ? "<<" : member == "ushr" || owner is "kotlin.UInt" or "kotlin.ULong" ? ">>>" : ">>";
            if (actual is not BirBinaryOperation shifted || shifted.Op.Value != symbol
                || shifted.Lhs.Value is not BirCast { E.HasValue: true, Type.HasValue: true } receiver
                || receiver.Type.Value != call.OwnerType.Value
                || !((BirGraphValue)receiver.E.Value).StructurallyEquals((BirGraphValue)call.Recv.Value)
                || shifted.Rhs.Value is not BirBinaryOperation { Op.Value: "&" } masked
                || !((BirGraphValue)masked.Lhs.Value).StructurallyEquals(distance)
                || masked.Rhs.Value is not BirConstant { Type.Value: TypeNode.Fqn { Name: "kotlin.Int" }, Value.Value: BirLiteral.IntegerLiteral literal }
                || literal.Value != mask || ReferenceEquals(masked.Lhs.Value, distance)
                || !call.StructurallyEquals(before) || !ReferenceEquals(call.Args.Value[0], distance))
                throw new InvalidOperationException("Typed primitive shift changed masking, evaluation count, or source ownership");
            var distances = 0;
            actual.Visit(node => { if (node is BirCallStatic { Method.Value: "distance" }) distances++; });
            if (distances != 1) throw new InvalidOperationException("Typed primitive shift evaluates its distance more than once");
        }
        var integer = new TypeNode.Fqn("kotlin.Int");
        var floating = new TypeNode.Fqn("kotlin.Double");
        var plus = new BirCallInstance {
            Target = BirInstanceTarget.Lowered(integer), Method = "plus", Recv = Local(integer),
            Args = new IBirExpression[] { Integer(1) }, Sig = new TypeNode[] { integer },
        };
        var text = new TypeNode.Fqn("kotlin.String");
        var concat = plus with { Target = BirInstanceTarget.Kotlin(text, "string-plus"), Recv = Local(text),
            Sig = new TypeNode[] { new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")) } };
        bool Selected(string id, string owner, string name, int parameters, bool isStatic) =>
            id == "string-plus" && owner == text.Name && name == "plus" && parameters == 1 && !isStatic;
        if (TypedOperator(concat, locals, Selected) is not BirConcat {
                Parts.Value: [BirLocal concatInput, BirConstant { Value.Value: BirLiteral.IntegerLiteral { Value: 1 } }] }
            || concatInput.Binding.Value != ((BirLocal)concat.Recv.Value).Binding.Value
            || TypedOperator(concat with { Target = concat.Target.WithDeclarationId("other") }, locals, Selected) != null
            || TypedOperator(concat with { Target = concat.Target.WithOwnerType(text with { KotlinAssembly = "Other" }) }, locals, Selected) != null)
            throw new InvalidOperationException("Primitive operation selection ignored the declaration or its scope");
        foreach (var selected in new[] {
            plus with { Target = plus.Target.WithOwnerType(integer with { Assembly = "Other" }) },
            plus with { Target = plus.Target.WithNativeMethodKey("selected") },
            plus with { LocalMethodDefinitionSlot = 0 },
            plus with { Target = plus.Target.WithExternalMember(new BirExternalMemberBinding { Owner = SourceDeclarationType.Create(integer), Member = "Add" }) },
        })
            if (TypedOperator(selected, locals, Selected) != null ||
                RangeConstructionLowering.IntrinsicRange(selected with { Method = "rangeTo" }) != null ||
                PrimitiveOperatorLowering.PrimitiveComparisonDomain(selected with { Method = "compareTo" }) != null)
                throw new InvalidOperationException("A selected method was lowered as a built-in operation");
        void Check(BirGraphValue call, Func<BirGraphValue, bool> expected, string context)
        {
            var before = call.DeepClone();
            var actual = (BirGraphValue)TypedOperator(call, locals);
            if (actual == null || !expected(actual) || !call.StructurallyEquals(before)
                || !LocalUses(actual).SequenceEqual(LocalUses(call)))
                throw new InvalidOperationException("Typed primitive recognition changed " + context);
        }
        static IEnumerable<BirLocalBinding> LocalUses(BirGraphValue node)
        {
            var uses = new List<BirLocalBinding>();
            node.Visit(value => { if (value is BirLocal local) uses.Add(local.Binding.Value); });
            return uses;
        }
        Check(new BirPrimitiveOperation { OwnerType = new TypeNode.Fqn("kotlin.Byte"), Op = "unaryMinus", Recv = new BirLocal { Binding = new BirLocalBinding() }, Ret = integer },
            node => node is BirConvert { To.Value: TypeNode.Fqn { Name: "kotlin.Int" }, E.Value: BirUnaryOperation { Op.Value: "-", E.Value: BirCast { Type.Value: TypeNode.Fqn { Name: "kotlin.Byte" }, E.Value: BirLocal } } },
            "narrow unary return conversion");
        Check(new BirPrimitiveOperation { OwnerType = new TypeNode.Fqn("kotlin.Byte"), Op = "inc", Recv = new BirLocal { Binding = new BirLocalBinding() }, Ret = new TypeNode.Fqn("kotlin.Byte") },
            node => node is BirConvert { To.Value: TypeNode.Fqn { Name: "kotlin.Byte" }, E.Value: BirBinaryOperation { Op.Value: "+", Lhs.Value: BirCast { Type.Value: TypeNode.Fqn { Name: "kotlin.Byte" }, E.Value: BirLocal },
                Rhs.Value: BirConstant { Value.Value: BirLiteral.IntegerLiteral { Value: 1 } } } }, "narrow increment conversion");
        foreach (var (owner, argument, result) in new[] {
            ("kotlin.Int", "kotlin.Long", "kotlin.Long"), ("kotlin.Long", "kotlin.Int", "kotlin.Long"),
            ("kotlin.Long", "kotlin.Float", "kotlin.Float"), ("kotlin.Float", "kotlin.Double", "kotlin.Double"),
            ("kotlin.UInt", "kotlin.ULong", "kotlin.ULong"), ("kotlin.Short", "kotlin.Long", "kotlin.Long"),
            ("kotlin.Int", "kotlin.Int", "kotlin.Int"),
        })
        {
            TypeNode receiver = new TypeNode.Fqn(owner), parameter = new TypeNode.Fqn(argument), declared = new TypeNode.Fqn(result);
            var sum = new BirPrimitiveOperation { OwnerType = receiver, Op = "plus", Recv = Local(receiver),
                Args = new IBirExpression[] { Local(parameter) }, Sig = new[] { parameter }, Ret = declared };
            Check(sum, node => BirGraphStaticType.Surface(node, locals) == declared, $"the result type of {owner} + {argument}");
            if (result is "kotlin.UInt" or "kotlin.ULong") continue; // unsigned values compare through their own members
            Check(Intrinsic("less", (IBirExpression)TypedOperator(sum, locals), Local(declared)),
                node => node is BirBinaryOperation { Op.Value: "<", Lhs.Value: BirCast cast } && cast.Type.Value == declared,
                $"the comparison of {owner} + {argument}");
        }
        Check(Intrinsic("less", Local(new TypeNode.Nullable(integer)), Integer(1)),
            node => node is BirBinaryOperation { Op.Value: "<", Lhs.Value: BirNullableValue { Elem.Value: TypeNode.Fqn { Name: "kotlin.Int" }, E.Value: BirLocal } },
            "nullable comparison operand");
        Check(Intrinsic("less", Cast(integer, Local(new TypeNode.Fqn("kotlin.Any"))), Integer(1)),
            node => node is BirBinaryOperation { Op.Value: "<", Lhs.Value: BirCast { Type.Value: TypeNode.Fqn { Name: "kotlin.Int" }, E.Value: BirLocal } },
            "boxed comparison operand");
        Check(Intrinsic("EQEQ", Local(integer), Local(integer)),
            node => node is BirBinaryOperation { Op.Value: "==", Lhs.Value: BirCast { Type.Value: TypeNode.Fqn { Name: "kotlin.Int" }, E.Value: BirLocal },
                Rhs.Value: BirCast { Type.Value: TypeNode.Fqn { Name: "kotlin.Int" }, E.Value: BirLocal } }, "primitive equality boundaries");
        Check(Intrinsic("EQEQ", Local(floating), Local(floating)),
            node => node is BirCallStatic { Method.Value: "clrDoubleEquals", Args.Value: [BirLocal, BirLocal] }, "floating structural equality");
        Check(Intrinsic("EQEQ", Local(new TypeNode.Fqn("kotlin.Any")), Local(integer)),
            node => node is BirCallStatic { Method.Value: "kotlinEquals", Args.Value: [BirLocal, BirLocal] }, "null-safe object equality");
        Check(Intrinsic("ieee754equals", Local(floating), Local(floating)),
            node => node is BirBinaryOperation { Op.Value: "==", Lhs.Value: BirCast { Type.Value: TypeNode.Fqn { Name: "kotlin.Double" }, E.Value: BirLocal }, Rhs.Value: BirCast { Type.Value: TypeNode.Fqn { Name: "kotlin.Double" }, E.Value: BirLocal } }, "direct IEEE equality");
        foreach (var right in new TypeNode[] { new TypeNode.Tv("method", 0), new TypeNode.Tv("method", 1),
                     new TypeNode.Tv("type", 0), new TypeNode.Nullable(new TypeNode.Tv("method", 0)) })
        {
            var left = new BirCallStatic { Method = "value", Sty = new TypeNode.Tv("method", 0), Ret = new TypeNode.Fqn("object") };
            var identity = Intrinsic("EQEQEQ", left, Local(right));
            if (TypedOperator(identity, locals) is not BirBinaryOperation { Op.Value: "===" } lowered
                || !((BirGraphValue)lowered.Lhs.Value).StructurallyEquals(left)
                || !((BirGraphValue)lowered.Rhs.Value).StructurallyEquals((BirGraphValue)identity.Args.Value[1])
                || ReferenceEquals(lowered.Lhs.Value, left) || ReferenceEquals(lowered.Rhs.Value, identity.Args.Value[1]))
                throw new InvalidOperationException("Typed identity lowering inferred an early physical generic slot");
        }
        foreach (var name in new[] { "kotlin.Double", "kotlin.Float" })
        foreach (var structural in new[] { false, true })
        foreach (var mixed in structural ? new[] { false } : new[] { false, true })
        {
            TypeNode element = new TypeNode.Fqn(name);
            var nullable = new TypeNode.Nullable(element);
            var left = new BirCallStatic { Method = "leftOperand", Sty = nullable };
            var right = new BirCallStatic { Method = "rightOperand", Sty = mixed ? element : nullable };
            var call = Intrinsic(structural ? "EQEQ" : "ieee754equals", left, right);
            if (TypedOperator(call, locals) is not BirValueBlock block || block.Stmts.Value.Length != 2
                || ((BirVariable)block.Stmts.Value[0]).Type.Value != nullable
                || ((BirVariable)block.Stmts.Value[1]).Type.Value != (mixed ? element : nullable))
                throw new InvalidOperationException("Typed nullable float equality lost its exact once-only operand storage");
            var helpers = 0;
            var calls = 0;
            block.Visit(node => {
                if (node is BirCallStatic target)
                {
                    if (target.Method.OrDefault() is "leftOperand" or "rightOperand") calls++;
                    if (target.Method.OrDefault() == (name == "kotlin.Double" ? "clrDoubleEquals" : "clrFloatEquals")) helpers++;
                }
            });
            if (calls != 2 || helpers != (structural ? 1 : 0))
                throw new InvalidOperationException("Typed float equality duplicated an operand or confused IEEE and total order");
        }
        var sourceType = new TypeNode.Fqn("kotlin.Int");
        var castOperand = new BirCast { Type = sourceType, E = new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Fqn("kotlin.Any") } };
        if (TypedOperator(Intrinsic("EQEQ", castOperand, Local(sourceType)), locals)
            is not BirBinaryOperation { Lhs.Value: BirCast { Type.Value: TypeNode.Fqn { Name: "kotlin.Int" } } })
            throw new InvalidOperationException("Typed primitive equality ignored the cast's source-surface type");

        var number = new BirVariable { Name = "number", Type = sourceType, Init = Integer(1) };
        var body = new BirBlock { Body = new IBirStatement[] {
            number,
            new BirExpressionStatement { Expr = Intrinsic("EQEQ", new BirLocal { Binding = number.Binding }, Integer(1)) },
        } };
        var rewritten = (BirBlock)Apply(body, selectsStdlib: null, refs: null);
        if (((BirExpressionStatement)rewritten.Body.Value[1]).Expr.Value is not BirBinaryOperation { Op.Value: "==" })
            throw new InvalidOperationException("Typed primitive traversal did not receive the preceding local's lexical type");
        Console.WriteLine("[typed primitive operators] self-test OK (shift masking, identity slots, primitive shapes, mixed-width results, nullable IEEE/total-order, lexical surface)");
    }
}
