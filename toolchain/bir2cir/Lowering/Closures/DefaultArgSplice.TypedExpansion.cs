using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DefaultArgSplice
{
    // Omission selection and planned value filling are shared by the independent
    // demand view and the actual source preparation. Inline defaults deliberately
    // have different owning destinations in those two consumers.
    sealed class TypedDefaultExpansion
    {
        readonly Instances instances;
        readonly ReferenceMetadataIndex refs;
        readonly List<BirFunctionDeclaration> hoist;
        readonly string owner;
        readonly string diagnosticContext;
        readonly LocalDefaults locals;
        internal TypedDefaultExpansion(Instances instances, ReferenceMetadataIndex refs, List<BirFunctionDeclaration> hoist, string owner,
            string diagnosticContext, LocalDefaults locals = null)
        {
            this.refs = refs; this.hoist = hoist; this.owner = owner; this.diagnosticContext = diagnosticContext;
            this.locals = locals;
            this.instances = instances;
        }
        internal void ExpandNode(BirGraphValue node)
        {
            if (node is BirCallEvaluation evaluation && evaluation.Expr.HasValue)
                ExpandPlan((BirGraphValue)evaluation.Expr.Value, evaluation.Bindings.OrEmpty(), evaluation.SemanticOwner.OrDefault());
            if (node is IBirTypeDeclaration declaration)
            foreach (var constructor in declaration.Ctors.OrEmpty())
            {
                Delegation(constructor.BaseArgs.OrDefault(), declaration.Base.OrDefault() as TypeNode.Fqn, constructor, declaration.Name.OrDefault());
                Delegation(constructor.ThisArgs.OrDefault(), locals?.OpenApplication(declaration), constructor, declaration.Name.OrDefault());
            }
            ExpandTrailing(node);
        }
        internal void ExpandAttribute(BirAttribute attribute)
        {
            if (attribute.Args.OrDefault() is not { } arguments || !arguments.Any(arg => arg is BirDefaultArgument)) return;
            var attributeOwner = (TypeNode.Fqn)attribute.Attr.Value;
            var name = attributeOwner.Name;
            var defaults = refs.DefaultValuesForSelectedConstructor(attributeOwner,
                attribute.ConstructorDeclarationId.OrDefault(), attribute.ConstructorNativeKey.OrDefault());
            for (var i = 0; i < arguments.Length; i++)
                if (arguments[i] is BirDefaultArgument)
                    arguments[i] = defaults != null && defaults.TryGetValue(i, out var expression)
                        ? expression : throw new InvalidOperationException(UnrepresentableDefault(diagnosticContext, name, i, null));
        }
        void Fill(List<IBirExpression> arguments, BirCallBinding[] bindings, int count,
            Func<BirDefaultArgument, (Dictionary<int, IBirExpression> Values, TypeNode[] Owners)> provider,
            IBirExpression dispatch, IBirExpression extension, IBirExpression enclosing, string semantic,
            TypeNode[] methods, string label)
        {
            BirCallBinding Binding(IBirExpression argument) => argument is BirBindingReference { Id.HasValue: true } read
                ? bindings.FirstOrDefault(binding => binding.Id.OrDefault() == read.Id.Value) : null;
            for (var index = 0; index < arguments.Count; index++)
            {
                var binding = Binding(arguments[index]);
                if (binding?.Expr.OrDefault() is not BirDefaultArgument omitted) continue;
                var (defaults, owners) = provider(omitted);
                // Leave an unrepresentable omission in place for the final
                // source-context assertion. The demand view has no authored
                // use-site location and must not diagnose it prematurely.
                if (defaults?.TryGetValue(index, out var expression) != true) continue;
                var fill = SpliceOne(instances, expression, dispatch, extension, enclosing, arguments, hoist, owner, semantic, methods, owners, label, index);
                if (fill == null) continue;
                binding.Expr = OptionalField<IBirExpression>.Of(fill);
                binding.Stable = ValueStability.IsReReadable(((BirGraphNode)fill).Tag,
                    fill is BirEnumValue { PhysicalValue.HasValue: true, Underlying.HasValue: true });
            }
            for (var index = arguments.Count; index < count; index++)
            {
                var (defaults, owners) = provider(null);
                if (defaults?.TryGetValue(index, out var expression) != true) break;
                var fill = SpliceOne(instances, expression, dispatch, extension, enclosing, arguments, hoist, owner, semantic, methods, owners, label, index);
                if (fill == null) break;
                arguments.Add(fill);
            }
        }
        void ExpandPlan(BirGraphValue call, BirCallBinding[] bindings, string semantic)
        {
            var arguments = call switch {
                BirNew value => value.Args.OrDefault(), BirCallStatic value => value.Args.OrDefault(),
                BirCallInstance value => value.Args.OrDefault(), _ => null,
            };
            if (arguments == null || !arguments.OfType<BirBindingReference>().Any(read =>
                bindings.FirstOrDefault(binding => binding.Id.OrDefault() == read.Id.OrDefault())?.Expr.OrDefault() is BirDefaultArgument)) return;
            var facts = CallFacts(call);
            var constructor = call as BirNew;
            var signature = constructor?.ArgTypes.OrDefault() ?? facts.Signature;
            var calledOwner = constructor?.Type.OrDefault() ?? facts.Owner;
            if (signature == null || (constructor == null ? facts.Method == null : calledOwner is not TypeNode.Fqn)) return;
            if (constructor != null && arguments.Length != signature.Length)
                throw new InvalidOperationException(ConstructorDefaultPosition(((TypeNode.Fqn)calledOwner).Name, arguments.Length, signature.Length));
            var label = constructor == null ? facts.Method : ((TypeNode.Fqn)calledOwner).Name + " constructor";
            // A default can read earlier positions supplied by different declarations.
            // Resolve only its own carrier and close it in its provider's owner frame.
            (Dictionary<int, IBirExpression>, TypeNode[]) Provider(BirDefaultArgument omitted)
            {
                var identity = omitted?.DeclarationId.OrDefault() ?? constructor?.ConstructorDeclarationId.OrDefault() ?? facts.Identity;
                var application = omitted?.OwnerType.OrDefault() ?? calledOwner;
                if (locals?.Read(identity) is { } local) return (local, locals.DeclarationArguments(application));
                if (omitted?.OwnerType.OrDefault() is TypeNode.Fqn provider)
                {
                    var inherited = omitted.DeclarationId.HasValue
                        ? refs.DefaultValuesForInheritedKotlinMethod(provider, omitted.DeclarationId.Value)
                        : refs.DefaultValuesForNativeMethod(provider, facts.Method, facts.Arity, facts.Static,
                            omitted.NativeMethodKey.OrDefault(), out _);
                    return (inherited, refs.SourceDeclarationArguments(provider));
                }
                var direct = constructor == null ? DefaultValuesForCall(facts, refs, out _)
                    : refs.DefaultValuesForSelectedConstructor((TypeNode.Fqn)calledOwner,
                        constructor.ConstructorDeclarationId.OrDefault(), constructor.ConstructorNativeKey.OrDefault());
                return (direct, refs.SourceDeclarationArguments(calledOwner));
            }
            var methodArguments = call switch {
                BirCallStatic value => value.TypeArgs.OrDefault(), BirCallInstance value => value.TypeArgs.OrDefault(), _ => null,
            };
            var values = arguments.ToList();
            Fill(values, bindings, signature.Length, Provider, (call as BirCallInstance)?.Recv.OrDefault(),
                arguments.FirstOrDefault(), constructor == null ? null : arguments.FirstOrDefault(), semantic, methodArguments, label);
            switch (call)
            {
                case BirNew value: value.Args = values.ToArray(); break;
                case BirCallStatic value: value.Args = values.ToArray(); break;
                case BirCallInstance value: value.Args = values.ToArray(); break;
            }
        }
        void Delegation(IBirExpression[] arguments, TypeNode.Fqn calledOwner, BirConstructor constructor, string semantic)
        {
            var bindings = constructor.DelegationBindings.OrDefault();
            if (arguments == null || calledOwner == null || bindings == null || !arguments.OfType<BirBindingReference>().Any(read =>
                bindings.FirstOrDefault(binding => binding.Id.OrDefault() == read.Id.OrDefault())?.Expr.OrDefault() is BirDefaultArgument)) return;
            var identity = constructor.DelegationDeclarationId.OrDefault();
            var local = locals?.Read(identity);
            var defaults = local ?? refs.DefaultValuesForSelectedConstructor(calledOwner, identity, constructor.DelegationNativeKey.OrDefault());
            if (defaults == null) return;
            var application = local == null ? refs.SourceDeclarationArguments(calledOwner) : locals.DeclarationArguments(calledOwner);
            Fill(arguments.ToList(), bindings, arguments.Length, _ => (defaults, application), null, null,
                arguments.FirstOrDefault(), semantic, null, calledOwner.Name + " constructor");
        }
        void ExpandTrailing(BirGraphValue node)
        {
            var facts = CallFacts(node);
            var arguments = node switch { BirCallStatic call => call.Args.OrDefault(), BirCallInstance call => call.Args.OrDefault(), _ => null };
            if (arguments == null || facts.Signature == null || arguments.Length >= facts.Signature.Length
                || facts.Owner is not TypeNode.Fqn || facts.Method == null) return;
            var defaults = DefaultValuesForCall(facts, refs, out var parameterNames);
            var label = ((TypeNode.Fqn)facts.Owner).Name + "." + facts.Method;
            var values = arguments.ToList();
            for (var index = arguments.Length; index < facts.Signature.Length; index++)
            {
                if (defaults?.TryGetValue(index, out var expression) != true)
                    throw new InvalidOperationException(UnrepresentableDefault(diagnosticContext, label, index, parameterNames));
                var fill = (IBirExpression)ObjectSlotRename.Apply((BirGraphValue)Clone(expression));
                var methodArguments = node is BirCallStatic staticCall ? staticCall.TypeArgs.OrEmpty() : ((BirCallInstance)node).TypeArgs.OrEmpty();
                fill = (IBirExpression)TypedExecutableFrames.Substitute((BirGraphValue)fill, methodArguments, methodArguments.Length,
                    refs.SourceDeclarationArguments(facts.Owner));
                if (!IsMetadataConstant(fill))
                    throw new InvalidOperationException(UnrepresentableDefault(diagnosticContext, label, index, parameterNames));
                values.Add(fill);
            }
            if (node is BirCallStatic target) target.Args = values.ToArray();
            else ((BirCallInstance)node).Args = values.ToArray();
        }
    }

}
