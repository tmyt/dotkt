using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DefaultArgSplice
{
    internal sealed class LocalDefaults
    {
        readonly Dictionary<string, Dictionary<int, IBirExpression>> declarations = new(StringComparer.Ordinal);
        readonly InnerApplicationOrder order;

        internal LocalDefaults(IReadOnlyList<BirFileDeclaration> roots)
        {
            order = new InnerApplicationOrder(roots, null);
            foreach (var root in roots)
            {
                foreach (var method in root.Methods.OrEmpty()) Add(method.DeclarationId.OrDefault(), method.Params.OrEmpty());
                foreach (var owner in root.Types.OrEmpty())
                {
                    foreach (var method in owner.Methods.OrEmpty()) Add(method.DeclarationId.OrDefault(), method.Params.OrEmpty());
                    foreach (var constructor in owner.Ctors.OrEmpty()) Add(constructor.DeclarationId.OrDefault(), constructor.Params.OrEmpty());
                }
            }
        }

        void Add(string identity, BirParameter[] parameters)
        {
            if (identity != null && DefaultBirCarrier.ForDeclaration(parameters) is { Count: > 0 } values)
                declarations.Add(identity, values);
        }

        internal Dictionary<int, IBirExpression> Read(string identity) =>
            identity == null ? null : declarations.GetValueOrDefault(identity);

        internal TypeNode[] DeclarationArguments(TypeNode owner) => order.DeclarationArguments(owner as TypeNode.Fqn);

        internal TypeNode.Fqn OpenApplication(IBirTypeDeclaration owner)
        {
            var declaration = new TypeNode.Fqn(owner.Name.Value, Enumerable.Range(0, TypeParameterFrame.Count(owner))
                .Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray());
            return declaration with { Args = order.SemanticArguments(declaration) };
        }
    }

    static IBirExpression Clone(IBirExpression value) => value == null ? null : (IBirExpression)((BirGraphValue)value).DeepClone();

    static IBirExpression ParameterDefault(BirParameter parameter) => DefaultBirCarrier.OfParameter(parameter);

    // Preparation already selected representation and type arguments. Expansion
    // consumes that exact occurrence; repeating SpliceOne would substitute twice.
    internal static IBirExpression InstantiatePreparedInlineDefault(IBirExpression prepared,
        string semanticOwner, long spliceCloneId, IBirExpression dispatch, IBirExpression extension,
        IReadOnlyList<IBirExpression> arguments)
    {
        var expression = Rehome(ExecutableLocalBindings.Instantiate((BirGraphValue)prepared), semanticOwner, spliceCloneId);
        expression = TypedExecutableFrames.Prebind(expression);
        return SubstituteTokens((IBirExpression)expression, dispatch, extension, null, arguments);
    }

    internal static IBirExpression MaterializeDefault(Instances instances, IBirExpression source, List<BirFunctionDeclaration> hoist, string localOwner)
    {
        // The body and any attached lifted declaration are one detached
        // instance. Preserve free inputs; restore their call-site operands
        // only after allocating the owned local bindings.
        var parsed = (IBirExpression)ObjectSlotRename.Apply(ExecutableLocalBindings.Instantiate((BirGraphValue)source));
        AssertPlanned((BirGraphValue)parsed, false);
        if (parsed is BirDefaultCarrier carrier)
        {
            var methods = carrier.Lifted.OrEmpty();
            parsed = carrier.Expr.OrDefault();
            if (parsed == null) return null;
            if (methods.Length == 0) parsed = AnchorDefault(parsed);
            else
            {
                if (localOwner == null) throw new InvalidOperationException("default carrier has no authored consumer file owner");
                parsed = (IBirExpression)LexicalDeclarationIds.RelocateLifts((BirGraphValue)parsed, methods, localOwner,
                    () => "__dflt$lambda$" + instances.Allocate());
            }
            foreach (var method in methods)
                hoist.Add((BirFunctionDeclaration)Rehome(method, localOwner, instances.Allocate()));
        }
        else if (parsed != null) parsed = AnchorDefault(parsed);
        if (parsed != null) CallEvalLowering.FreshenPlanIds((BirGraphValue)parsed);
        return parsed;

        static IBirExpression AnchorDefault(IBirExpression value)
        {
            var owned = LocalCallableOwnership.AnchorShared((BirGraphValue)value);
            LexicalDeclarationIds.Freshen(owned);
            return (IBirExpression)owned;
        }
    }

    static void AssertPlanned(BirGraphValue node, bool bindingExpression)
    {
        if (node is BirDefaultArgument && !bindingExpression)
            throw new InvalidOperationException(UnplannedDefault());
        if (node is BirCallBinding binding)
        {
            if (binding.Expr.HasValue) AssertPlanned((BirGraphValue)binding.Expr.Value, binding.Id.IsPresent && binding.Phase.IsPresent);
            return;
        }
        node.VisitChildren(child => AssertPlanned(child, false));
    }

    static IBirExpression SubstituteTokens(IBirExpression source, IBirExpression dispatch, IBirExpression extension,
        IBirExpression enclosing, IReadOnlyList<IBirExpression> arguments)
    {
        // Imported formal tokens name a selected call-plan input. They are
        // not local bindings; copying an operand retains its selected source.
        BirGraphValue Rewrite(BirGraphValue node)
        {
            if (node is BirDefaultReceiver receiver)
            {
                var replacement = receiver.Kind.OrDefault() switch { "dispatch" => dispatch, "extension" => extension, "enclosing" => enclosing, _ => null };
                return (BirGraphValue)(Clone(replacement) ?? (IBirExpression)node.DeepClone());
            }
            if (node is BirDefaultParameter parameter && parameter.Idx.HasValue
                && parameter.Idx.Value >= 0 && parameter.Idx.Value < arguments.Count && arguments[parameter.Idx.Value] != null)
                return (BirGraphValue)Clone(arguments[parameter.Idx.Value]);
            return node.RewriteChildren(Rewrite);
        }
        return (IBirExpression)Rewrite((BirGraphValue)source);
    }

    static IBirExpression SpliceOne(Instances instances, IBirExpression source, IBirExpression dispatch, IBirExpression extension,
        IBirExpression enclosing, IReadOnlyList<IBirExpression> arguments, List<BirFunctionDeclaration> hoist,
        string localOwner, string semanticOwner, TypeNode[] methodArguments, TypeNode[] ownerArguments, string method, int slot)
    {
        var expression = MaterializeDefault(instances, source, hoist, localOwner);
        if (expression == null) return null;
        if (semanticOwner == null) throw new InvalidOperationException(MissingDefaultOwner(method));
        expression = (IBirExpression)Rehome((BirGraphValue)expression, semanticOwner, instances.Allocate());
        expression = (IBirExpression)TypedExecutableFrames.Prebind((BirGraphValue)expression);
        expression = (IBirExpression)TypedExecutableFrames.Substitute((BirGraphValue)expression,
            methodArguments ?? Array.Empty<TypeNode>(), methodArguments?.Length ?? 0, ownerArguments);
        expression = SubstituteTokens(expression, dispatch, extension, enclosing, arguments);
        string unbound = null;
        ((BirGraphValue)expression).Visit(node => { if (node is BirDefaultReceiver receiver) unbound ??= receiver.Kind.OrDefault() ?? "unknown"; });
        if (unbound != null) throw new InvalidOperationException(UnavailableDefaultReceiver(method, slot, unbound));
        return expression;
    }

    static BirGraphValue Rehome(BirGraphValue root, string owner, long clone) =>
        InlineExpansion.RehomeOwnedSyntheticTypes(root, "$dflt" + clone, owner);
}
