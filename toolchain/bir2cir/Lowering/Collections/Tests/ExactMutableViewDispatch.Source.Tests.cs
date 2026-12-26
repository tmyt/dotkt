using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ExactMutableViewDispatch
{
    internal static void SelfTestSource()
    {
        static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Owning exact view dispatch: " + message); }
        static bool BooleanConstant(IBirExpression expression, bool expected) => expression is BirConstant constant
            && constant.Type.OrDefault() == Bool && constant.Value.OrDefault() is BirLiteral.BooleanLiteral literal
            && literal.Value == expected;
        using var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location], runtimeStdlibBuild: true);
        refs.SetLocalEmittedTypes(new HashSet<string> { KotlinCollectionIdentitySynthesis.MutableSetIdentity,
            ProjectedCollectionSlot.Get.AuthoredSlot, ProjectedCollectionSlot.Empty.AuthoredSlot });
        var integer = new TypeNode.Fqn("System.Int32");
        foreach (var (family, owner) in new[] { (0, "IReadOnlyCollection"), (1, "IReadOnlySet"), (3, "IReadOnlyList"),
            (4, "ISet"), (5, "ICollection"), (6, "IList") })
        foreach (var read in new[] { ProjectedCollectionSlot.Count, ProjectedCollectionSlot.Get, ProjectedCollectionSlot.Empty })
        {
            if (read == ProjectedCollectionSlot.Get && family is not (3 or 6)) continue;
            var view = ReferenceMetadataIndex.ClrDefinitionType(refs.CoreType("System.Collections.Generic." + owner + "`1"))
                with { Args = [integer] };
            var source = new BirLocal { Binding = new BirLocalBinding() };
            var index = new BirLocal { Binding = new BirLocalBinding() };
            var args = new List<IBirExpression> { source, new BirClassReference { Type = view },
                new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(family) } };
            if (read.HasIndex) args.Add(index);
            var call = new BirCallStatic { Args = args.ToArray(), Ret = read == ProjectedCollectionSlot.Empty ? Bool : integer };
            Require(TryFamilyOperation(call, refs, read, out var lowered) && lowered is BirValueBlock block
                && block.Stmts.Value[0] is BirVariable recv && ReferenceEquals(recv.Init.Value, source)
                && (!read.HasIndex || block.Stmts.Value[1] is BirVariable i && ReferenceEquals(i.Init.Value, index))
                && block.Result.Value is BirConditional { Then.Value: BirCast cast }
                && (cast.E.Value is BirBinaryOperation comparison ? comparison.Lhs.Value : cast.E.Value)
                    is BirCallInstance native && native.MemberRef.HasValue && native.Method.Value == read.Native,
                $"closed {owner} {read.Helper} lost its selected native slot or evaluated an operand after eligibility");
        }
        foreach (var family in new[] { 4, 5, 6 })
        foreach (var isVoid in new[] { false, true })
        {
            var text = new TypeNode.Fqn("kotlin.String");
            var view = new TypeNode.Fqn(family == 4 ? "System.Collections.Generic.ISet`1"
                : family == 5 ? "System.Collections.Generic.ICollection`1" : "System.Collections.Generic.IList`1", new[] { text });
            var declaration = new BirFunctionDeclaration { Name = "captured", DeclarationId = "exact-view-owned-local",
                Params = Array.Empty<BirParameter>(), Ret = text, Body = new IBirStatement[] {
                    new BirReturn { Value = OptionalField<IBirExpression>.Of(new BirConstant { Type = text, Value = new BirLiteral.TextLiteral("value") }) },
                } };
            var receiver = new BirCallStatic {
                Target = BirStaticTarget.Lowered(new TypeNode.Fqn("probe.Calls")),
                Method = "receiver", Ret = Any,
                Sig = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>() };
            var first = new BirValueBlock { Stmts = new IBirStatement[] { new BirLocalFunction { Id = "captured", Decl = declaration } },
                Result = OptionalField<IBirExpression>.Of(new BirConstant { Type = text, Value = new BirLiteral.TextLiteral("argument") }) };
            // A throwing argument still occupies its original position AFTER
            // the cached guard and preceding argument. No executable is cloned.
            var second = new BirThrowExpression { Value = OptionalField<IBirExpression>.Of(new BirLocal { Binding = new BirLocalBinding() }) };
            var resultType = isVoid ? MemberRefNode.Void : text;
            BirCallStatic Branch(string name, BirLocal recv, IReadOnlyList<IBirExpression> args) => new() {
                Target = BirStaticTarget.Lowered(new TypeNode.Fqn("probe.Calls")), Method = name, Ret = resultType,
                Args = new[] { (IBirExpression)recv }.Concat(args).ToArray(),
            };
            var block = Wrap(refs, receiver, view, family, resultType, new IBirExpression[] { first, second },
                (recv, args) => Branch("direct", recv, args), (recv, args) => Branch("fallback", recv, args),
                new TypeNode.Fqn("probe.AuthoredSlot"));
            var statements = block.Stmts.Value;
            Require(statements.Length == (isVoid ? 5 : 4)
                && statements[0] is BirVariable capture && ReferenceEquals(capture.Init.Value, receiver)
                && statements[1] is BirVariable { Type.HasValue: true, Init.Value: BirConditional } guard
                && guard.Type.Value == Bool
                && statements[2] is BirVariable argument0 && ReferenceEquals(argument0.Init.Value, first)
                && statements[3] is BirVariable argument1 && ReferenceEquals(argument1.Init.Value, second),
                "receiver/guard/argument order or actual operand identity changed");
            var receiverBinding = ((BirVariable)statements[0]).Binding.Value;
            var guardBinding = ((BirVariable)statements[1]).Binding.Value;
            var argumentBindings = statements.Skip(2).Take(2).Cast<BirVariable>().Select(v => v.Binding.Value).ToArray();
            var guardExpression = (BirConditional)((BirVariable)statements[1]).Init.Value;
            Require(guardExpression.Type.Value == Bool
                && guardExpression.Cond.Value is BirBinaryOperation { Op.Value: "!=", Lhs.Value: BirLocal nonNullReceiver, Rhs.Value: BirConstant nullValue }
                && nonNullReceiver.Binding.Value == receiverBinding && nullValue.Value.OrDefault() is (null or BirLiteral.NullLiteral)
                && BooleanConstant(guardExpression.Else.Value, false)
                && guardExpression.Then.Value is BirConditional eligibility
                && eligibility.Type.Value == Bool && eligibility.Cond.Value is BirCallStatic { Method.Value: "canUseExactView" }
                && BooleanConstant(eligibility.Else.Value, false),
                "native interface probing was not short-circuited behind null and metadata eligibility");
            var eligible = (BirConditional)guardExpression.Then.Value;
            Require(eligible.Then.Value is BirConditional authored
                && authored.Type.Value == Bool && BooleanConstant(authored.Else.Value, false)
                && authored.Cond.Value is BirUnaryOperation { Op.Value: "!", E.Value: BirIsInstance test }
                && test.Type.Value is TypeNode.Fqn { Name: "probe.AuthoredSlot" },
                "authored-slot exclusion no longer short-circuits native dispatch");
            if (family == 4)
            {
                var native = (BirConditional)((BirConditional)eligible.Then.Value).Then.Value;
                Require(native.Type.Value == Bool && BooleanConstant(native.Else.Value, false)
                    && native.Cond.Value is BirIsInstance collection
                    && collection.Type.Value is TypeNode.Fqn { Name: "System.Collections.Generic.ICollection`1", DeclarationAssembly: not null }
                    && native.Then.Value is BirConditional alternatives && alternatives.Type.Value == Bool
                    && alternatives.Cond.Value is BirIsInstance set && set.Type.Value == view
                    && BooleanConstant(alternatives.Then.Value, true)
                    && alternatives.Else.Value is BirIsInstance classifier && classifier.Type.Value is TypeNode.Fqn { Name: "DotKt.Runtime.CompilerServices.KotlinMutableSetClassifier" },
                    "mutable-set native alternatives lost their conditional AND/OR ordering");
            }
            IBirExpression condition, direct, fallback;
            if (isVoid)
            {
                var branches = ((BirIf)statements[4]).Branches.Value;
                Require(branches.Length == 2 && branches[1].Else.Value && !branches[1].Cond.IsPresent,
                    "Unit dispatch lost its explicit discard branches");
                condition = branches[0].Cond.Value;
                direct = ((BirExpressionStatement)branches[0].Body.Value.Single()).Expr.Value;
                fallback = ((BirExpressionStatement)branches[1].Body.Value.Single()).Expr.Value;
                Require(block.Result.Value is BirStaticFieldGet { PendingStdlibSingleton.Value: ClrMemberResolution.UnitFqn, Name.IsPresent: false },
                    "void branch did not request the compiler's Unit value");
            }
            else
            {
                var conditional = (BirConditional)block.Result.Value;
                condition = conditional.Cond.Value;
                direct = ((BirCast)conditional.Then.Value).E.Value;
                fallback = conditional.Else.Value;
                Require(conditional.Type.Value == resultType, "value dispatch lost its result carrier");
            }
            Require(condition is BirLocal local && local.Binding.Value == guardBinding,
                "dispatch reevaluated eligibility after evaluating an argument");
            foreach (var call in new[] { (BirCallStatic)direct, (BirCallStatic)fallback })
                Require(call.Args.Value[0] is BirLocal recv && recv.Binding.Value == receiverBinding
                    && call.Args.Value.Skip(1).Cast<BirLocal>().Select(value => value.Binding.Value).SequenceEqual(argumentBindings),
                    "branches did not read the same ordered argument initializers");
            Require(!ReferenceEquals(((BirCallStatic)direct).Args.Value[1], ((BirCallStatic)fallback).Args.Value[1]),
                "branch local reads shared a mutable occurrence");
            var declarations = 0;
            var receivers = 0;
            var throwingArguments = 0;
            var classifiers = 0;
            block.Visit(node => {
                if (ReferenceEquals(node, declaration)) declarations++;
                if (ReferenceEquals(node, receiver)) receivers++;
                if (ReferenceEquals(node, second)) throwingArguments++;
                if (node is BirIsInstance) classifiers++;
                if (node is BirBinaryOperation binary && binary.Op.OrDefault() is "&&" or "||")
                    throw new InvalidOperationException("Owning exact view left a source short-circuit operator after its lowering phase");
            });
            Require(declarations == 1 && receivers == 1 && throwingArguments == 1,
                "a registered declaration, receiver, or throwing argument was cloned/multiplied");
            Require(classifiers == (family == 4 ? 4 : 2), "set-family or authored-slot eligibility guard changed");
        }
        Console.WriteLine("[owning exact mutable view] self-test OK (families4/5/6, Unit/value, explicit conditional short circuits, guard-before-arguments, actual declaration identity)");
    }
}
