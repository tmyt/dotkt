using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ExactMutableViewDispatch
{
    // One guard/evaluation plan. The receiver is captured
    // before eligibility and the native test. The owning renderer can then
    // capture ordinary arguments once before the selected branch reads them.
    static T RenderView<T>(ViewRenderer<T> render, ReferenceMetadataIndex refs, T receiver, TypeNode.Fqn view, int? family, TypeNode result,
        Func<T, T> direct, Func<T, T> fallback, TypeNode authoredSlot)
    {
        var binding = new BirLocalBinding();
        T Local() => render.Local(binding);
        T Is(TypeNode type) => render.Is(type, Local());
        var native = Is(view);
        if (family == 4)
        {
            var collection = refs.CoreType("System.Collections.Generic.ICollection`1")
                ?? throw new InvalidOperationException("The target framework has no mutable collection contract");
            native = render.Binary("&&", Is(ReferenceMetadataIndex.ClrDefinitionType(collection) with { Args = view.Args }),
                render.Binary("||", native, Is(refs.CompilerRuntimePhysicalDeclaration(KotlinCollectionIdentitySynthesis.MutableSetIdentity))));
        }
        if (authoredSlot != null) native = render.Binary("&&", render.Not(Is(authoredSlot)), native);
        var condition = family is int interfaceFamily ? render.Binary("&&", render.NonNull(Local()),
            render.Binary("&&", render.Eligible(Local(), view, interfaceFamily), native)) : native;
        condition = render.CaptureCondition(condition);
        // Unit can itself be a List element. Only a void slot discards the result.
        var isVoid = SignatureValueTypes.IsVoid(result);
        return render.Finish(binding, receiver, condition, result, isVoid, direct(Local()), fallback(Local()));
    }

    abstract class ViewRenderer<T>
    {
        internal abstract T Local(BirLocalBinding binding);
        internal abstract T Is(TypeNode type, T value);
        internal abstract T Binary(string op, T left, T right);
        internal abstract T Not(T value);
        internal abstract T NonNull(T value);
        internal abstract T Eligible(T receiver, TypeNode.Fqn view, int family);
        internal virtual T CaptureCondition(T condition) => condition;
        internal abstract T Finish(BirLocalBinding binding, T receiver, T condition, TypeNode result, bool isVoid, T direct, T fallback);
    }


    internal static BirValueBlock Wrap(ReferenceMetadataIndex refs, IBirExpression receiver, TypeNode.Fqn view, int family, TypeNode resultType,
        Func<BirLocal, IBirExpression> direct, Func<BirLocal, IBirExpression> fallback, TypeNode authoredSlot = null)
        => (BirValueBlock)RenderView(new SourceViewRenderer(), refs, receiver, view, family, resultType,
            value => direct((BirLocal)value), value => fallback((BirLocal)value), authoredSlot);

    // Both dispatch branches use the same actual argument initializers. Cache
    // the already-evaluated guard before boxing these ordinary value-ABI slots;
    // moving them before the guard would change failure/evaluation order.
    internal static BirValueBlock Wrap(ReferenceMetadataIndex refs, IBirExpression receiver, TypeNode.Fqn view, int? family, TypeNode resultType,
        IReadOnlyList<IBirExpression> arguments,
        Func<BirLocal, IReadOnlyList<IBirExpression>, IBirExpression> direct,
        Func<BirLocal, IReadOnlyList<IBirExpression>, IBirExpression> fallback, TypeNode authoredSlot = null)
    {
        var renderer = new SourceViewRenderer(arguments);
        return (BirValueBlock)RenderView(renderer, refs, receiver, view, family, resultType,
            value => direct((BirLocal)value, renderer.ArgumentReads()),
            value => fallback((BirLocal)value, renderer.ArgumentReads()), authoredSlot);
    }

    sealed class SourceViewRenderer : ViewRenderer<IBirExpression>
    {
        readonly IReadOnlyList<IBirExpression> _arguments;
        readonly List<IBirStatement> _postGuard = new();
        BirLocalBinding[] _argumentBindings;
        internal SourceViewRenderer(IReadOnlyList<IBirExpression> arguments = null) => _arguments = arguments;
        internal IReadOnlyList<IBirExpression> ArgumentReads()
            => _argumentBindings.Select(binding => (IBirExpression)new BirLocal { Binding = binding }).ToArray();
        static OptionalField<IBirExpression> E(IBirExpression value) => OptionalField<IBirExpression>.Of(value);
        static TypeNode Copy(TypeNode type) => BirGraphValue.CopyType(type);
        internal override IBirExpression Local(BirLocalBinding binding) => new BirLocal { Binding = binding };
        internal override IBirExpression Is(TypeNode type, IBirExpression value) => new BirIsInstance { Type = Copy(type), E = E(value) };
        internal override IBirExpression Binary(string op, IBirExpression left, IBirExpression right)
            // This owner runs after source short-circuit lowering. Its guard
            // therefore authors the explicit conditional directly.
            => new BirConditional { Type = Copy(Bool), Cond = E(left),
                Then = E(op == "&&" ? right : new BirConstant { Type = Copy(Bool), Value = new BirLiteral.BooleanLiteral(true) }),
                Else = E(op == "||" ? right : new BirConstant { Type = Copy(Bool), Value = new BirLiteral.BooleanLiteral(false) }),
            };
        internal override IBirExpression Not(IBirExpression value) => new BirUnaryOperation { Op = "!", E = E(value) };
        internal override IBirExpression NonNull(IBirExpression value) => new BirBinaryOperation { Op = "!=", Lhs = E(value),
            Rhs = E(new BirConstant { Type = new TypeNode.Nullable(Copy(Any)), Value = new BirLiteral.NullLiteral() }) };
        internal override IBirExpression Eligible(IBirExpression receiver, TypeNode.Fqn view, int family)
            => LocalRuntimeStaticCalls.KotlinCall("DotKt.Runtime.CompilerServices.ExactMutableViewCacheKt",
                "canUseExactView", new TypeNode.Fn(false, Bool, [Any, Any, KotlinInt]),
                new TypeNode.Fqn("System.Boolean"), [Object, Object, new TypeNode.Fqn("System.Int32")],
                receiver, new BirClassReference { Type = Copy(view) },
                new BirConstant { Type = KotlinInt, Value = new BirLiteral.IntegerLiteral(family) });
        static readonly TypeNode KotlinInt = new TypeNode.Fqn("kotlin.Int");
        static readonly TypeNode Object = new TypeNode.Fqn("System.Object");
        internal override IBirExpression CaptureCondition(IBirExpression condition)
        {
            if (_arguments == null) return condition;
            var guard = new BirVariable { Type = Copy(Bool), Init = E(condition) };
            _postGuard.Add(guard);
            _argumentBindings = new BirLocalBinding[_arguments.Count];
            for (var index = 0; index < _arguments.Count; index++)
            {
                // The reflection ABI already owns this boxed object slot; no
                // foreign declaration TV is interpreted as a caller variable.
                // The direct branch also reads this explicit boxed slot. Its
                // extra boxing cost belongs in the eventual paired benchmark;
                // it is not hidden by guessing an unstamped argument's type.
                // This is a transport slot, not a Kotlin widening to Any. A
                // selected function view must reach the actual member slot.
                var captured = new BirVariable { Type = new TypeNode.Nullable(Copy(Any)), Init = E(_arguments[index]), BoxPhysical = true };
                _postGuard.Add(captured);
                _argumentBindings[index] = captured.Binding.Value;
            }
            return new BirLocal { Binding = guard.Binding };
        }
        internal override IBirExpression Finish(BirLocalBinding binding, IBirExpression receiver, IBirExpression condition,
            TypeNode result, bool isVoid, IBirExpression direct, IBirExpression fallback)
        {
            // A nested registered declaration remains the same occurrence; it
            // moves into this sole initializer rather than being cloned.
            var statements = new List<IBirStatement> { new BirVariable { Binding = binding, Type = Copy(Any), Init = E(receiver) } };
            statements.AddRange(_postGuard);
            IBirExpression expression;
            if (isVoid)
            {
                statements.Add(new BirIf { Branches = new[] {
                    new BirBranch { Cond = E(condition), Body = new IBirStatement[] { new BirExpressionStatement { Expr = E(direct) } } },
                    new BirBranch { Else = true, Body = new IBirStatement[] { new BirExpressionStatement { Expr = E(fallback) } } },
                } });
                expression = ClrMemberResolution.RequestUnitSingleton();
            }
            else expression = new BirConditional { Type = Copy(result), Cond = E(condition),
                Then = E(new BirCast { Type = Copy(result), E = E(direct) }), Else = E(fallback) };
            return new BirValueBlock { Stmts = statements.ToArray(), Result = E(expression) };
        }
    }
}
