using System;
using System.Collections.Generic;
using System.Linq;
using System.Collections.Immutable;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CollectionHelperBinding
{
    // Representation facts belong to the selected source declaration.
    internal sealed record CollectionSourceContext
    {
        readonly record struct LocalFact(TypeNode Type, bool Projected = false, TypeNode.Fqn View = null);
        ImmutableDictionary<BirLocalBinding, LocalFact> Locals { get; set; } = ImmutableDictionary<BirLocalBinding, LocalFact>.Empty;
        internal Dictionary<string, List<TypeNode>> Constraints { get; init; } = new(StringComparer.Ordinal);
        internal NullableRepresentationFrame OwnerFrame;
        internal NullableRepresentationFrame MethodFrame;
        (BirLocalBinding Receiver, BirLocalBinding Preference)? receiverView;
        internal CollectionSourceContext WithReceiverView(BirFunctionDeclaration method)
            => this with { receiverView = (method.Params.Value[0].Binding.Value, method.Params.Value[^1].Binding.Value) };

        internal BirLocal ReceiverPreference(IBirExpression receiver) =>
            receiverView is { } view && receiver is BirLocal local && local.Binding.OrDefault() == view.Receiver
                ? new BirLocal { Binding = view.Preference, Sty = ReceiverPreferenceType } : null;
        readonly Func<string, SourceModuleIndex.Declaration?> selectedDeclaration;
        internal CollectionSourceContext(Func<string, SourceModuleIndex.Declaration?> selectedDeclaration = null)
            => this.selectedDeclaration = selectedDeclaration;

        internal TypeNode LocalType(BirLocalBinding binding) => binding == null ? null : Locals.GetValueOrDefault(binding).Type;
        internal bool IsProjected(BirLocalBinding binding) => binding != null && Locals.GetValueOrDefault(binding).Projected;
        internal TypeNode.Fqn ClosedView(BirLocalBinding binding) => binding == null ? null : Locals.GetValueOrDefault(binding).View;

        internal TypeNode.Fqn PreferredView(IBirExpression receiver, TypeNode.Fqn owner, ReferenceMetadataIndex refs)
            => receiver is BirLocal { Binding.HasValue: true } local
                && ClosedView(local.Binding.Value) is { } view && refs.SameNominalTypeDefinition(owner, view) ? view : null;

        // The receiver determines the representation (e.g. MutableList); the
        // selected declaration, possibly inherited from List, owns the operation.
        internal string SelectedMember(BirCallInstance call, TypeNode.Fqn owner, BirOverride adapter = null)
        {
            string Name(string id, string declaring, BirOverride[] lineage = null)
            {
                if (id == null || selectedDeclaration?.Invoke(id) is not { Static: false } selected ||
                    selected.ParameterCount != call.Args.OrEmpty().Length)
                    return null;
                var definition = ReferenceMetadataIndex.BareOwnerFqn(selected.Owner);
                // A lifted reference keeps the dispatch type and identifies the
                // declaring ancestor by the same ID on its override edge.
                return definition == ReferenceMetadataIndex.BareOwnerFqn(declaring) ||
                    lineage?.Any(edge => edge.DeclarationId.OrDefault() == id &&
                        edge.Owner.OrDefault() is TypeNode.Fqn ancestor &&
                        ReferenceMetadataIndex.BareOwnerFqn(ancestor.Name) == definition) == true
                    ? selected.Name : null;
            }
            string Edge(BirOverride edge) => edge.Owner.OrDefault() is TypeNode.Fqn ancestor
                ? Name(edge.DeclarationId.OrDefault(), ancestor.Name) : null;

            if (adapter != null) return Edge(adapter);
            if (call.DeclarationId.HasValue) return Name(call.DeclarationId.Value, owner.Name, call.Overrides.OrEmpty());
            if (call.Target.Kind.OrDefault() != "inherited") return null;
            var edges = call.Overrides.OrEmpty();
            if (edges.SingleOrDefault(edge => edge.SelectedPublicDeclaration.OrDefault()) is { } selected)
                return Edge(selected);
            var roles = edges.Where(edge => edge.DeclarationId.HasValue).Select(Edge).Distinct().ToArray();
            return roles is [var role] ? role : null;
        }

        internal CollectionSourceContext ExtendFrame(BirGraphValue node)
        {
            var typeParameters = node switch {
                BirFunctionDeclaration value => value.TypeParams.OrEmpty(),
                BirClassDefinition value => value.TypeParams.OrEmpty(),
                BirInterfaceDefinition value => value.TypeParams.OrEmpty(),
                BirEnumDefinition value => value.TypeParams.OrEmpty(),
                BirRefTypeDeclaration value => value.TypeParams.OrEmpty(),
                BirInheritedClassMethod value => value.TypeParams.OrEmpty(),
                BirClosureDefinition value => value.TypeParams.OrEmpty(),
                BirNewSuspendLambda value => value.TypeParams.OrEmpty(),
                BirMethodImpl value => value.TypeParams.OrEmpty(),
                _ => Array.Empty<BirTypeParameter>(),
            };
            if (typeParameters.Length == 0 && node is not (IBirTypeDeclaration or BirFunctionDeclaration or BirConstructor or BirClosureDefinition))
                return this;
            var result = this with { Constraints = new(Constraints, StringComparer.Ordinal) };
            if (node is IBirTypeDeclaration owner && owner.Kind.OrDefault() is "class" or "interface")
            {
                result.OwnerFrame = NullableRepresentationViews.TypeFacts(node)?.NullableFrame;
                result.MethodFrame = null;
            }
            else if (node is BirFunctionDeclaration { Params.HasValue: true } method)
            {
                result.MethodFrame = method.NullableRepresentationFrame.OrDefault();
                if (method.CollectionReceiverView.OrDefault())
                {
                    result = result.WithReceiverView(method);
                    method.CollectionReceiverView = default;
                }
            }
            else if (node is BirConstructor { Params.HasValue: true } or BirClosureDefinition { Params.HasValue: true })
                result.MethodFrame = null;
            var typeScope = node switch {
                BirClassDefinition value => value.Kind.OrDefault(),
                BirInterfaceDefinition value => value.Kind.OrDefault(),
                BirEnumDefinition value => value.Kind.OrDefault(), _ => null,
            } is "class" or "interface" ? "type" : "method";
            for (var index = 0; index < typeParameters.Length; index++)
                if (typeParameters[index].Constraints.HasValue)
                    result.Constraints[typeScope + ":" + index] = typeParameters[index].Constraints.Value.Where(type => type != null).ToList();
            return result;
        }

        internal void VisitChildren(BirGraphValue node, Action<BirGraphSlot, CollectionSourceContext> visit,
            SourceGraphRewrite.LocalWrites writes = null, ReferenceMetadataIndex refs = null)
        {
            var frame = ExtendFrame(node);
            Locals = SourceGraphRewrite.VisitChildren(node, Locals, (slot, scope) => {
                var current = frame with { Locals = scope };
                if (slot.Value is BirVariable { Binding.HasValue: true } variable)
                {
                    // Read the authored initializer before rewriting consumes its markers.
                    // Only the following statement sees the resulting declaration.
                    var view = writes == null ? null : ForeignStarProjectionBinding.DeclaredClosedView(
                        variable, node, writes, current.ClosedView, refs);
                    var fact = new LocalFact(
                        MemberCallSubstitution.CollectionVariableType(variable.Type.OrDefault()),
                        ProducesProjectedCollection(variable.Init.OrDefault() as BirGraphValue), view);
                    visit(slot, current);
                    return current.Locals.SetItem(variable.Binding.Value, fact);
                }
                visit(slot, current);
                return current.Locals;
            }, parameterFact: type => new LocalFact(MemberCallSubstitution.CollectionVariableType(type)));
        }

        // Provenance follows only the value-producing spine, never an arbitrary
        // argument containing a projected collection inside an unrelated call.
        internal static bool ProducesProjectedCollection(BirGraphValue node) => node switch {
            BirCast value when value.DotktProjectedCollection.OrDefault() => true,
            BirCallStatic value when value.DotktProjectedCollection.OrDefault() => true,
            BirValueBlock value => ProducesProjectedCollection(value.Result.OrDefault() as BirGraphValue),
            BirConditional value => ProducesProjectedCollection(value.Then.OrDefault() as BirGraphValue)
                || ProducesProjectedCollection(value.Else.OrDefault() as BirGraphValue),
            BirNullableWrap value => ProducesProjectedCollection(value.E.OrDefault() as BirGraphValue),
            _ => false,
        };

        internal TypeNode Receiver(IBirExpression expression, bool allowExprShapes = true)
        {
            if (expression is not BirGraphNode node) return null;
            var stamp = node switch {
                BirLocal value => value.Sty.OrDefault(), BirFieldGet value => value.Sty.OrDefault(),
                BirCallInstance value => value.Sty.OrDefault(), BirCallStatic value => value.Sty.OrDefault(),
                BirCallLocal value => value.Sty.OrDefault(), BirStaticFieldGet value => value.Sty.OrDefault(),
                BirFieldSetExpression => null, BirConstrainedCall value => value.Sty.OrDefault(),
                BirGenericStatic value => value.Sty.OrDefault(), BirGenericInstance value => value.Sty.OrDefault(),
                BirNativeStatic value => value.Sty.OrDefault(), BirNativeInstance value => value.Sty.OrDefault(),
                BirPropertyGet value => value.Sty.OrDefault(), BirCast value => value.Sty.OrDefault(),
                _ => node.ResultTypeStamp,
            };
            // The receiver policy recognizes specific declaration facts, not
            // every result shape admitted by the general Surface reader.
            var fallback = node switch {
                BirFieldGet value => value.Ret.OrDefault(), BirCallInstance value => value.Ret.OrDefault(),
                BirArrayGet value => value.Elem.OrDefault(), BirCast value => value.Type.OrDefault(), _ => null,
            };
            return MemberCallSubstitution.CollectionReceiverType(node.Tag, stamp,
                expression is BirLocal local ? LocalType(local.Binding.OrDefault()) : null, fallback, allowExprShapes);
        }
    }
}
