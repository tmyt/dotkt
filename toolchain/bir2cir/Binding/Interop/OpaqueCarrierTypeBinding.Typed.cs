using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class OpaqueCarrierTypeBinding
{
    // The real codec returns a fresh owning occurrence. Only executable
    // structured type slots and explicitly carried default expressions are rewritten.
    static void BindExecutablePayload(BirGraphValue payload, IReadOnlyDictionary<string, string> physicalBySemantic,
        IReadOnlySet<string> enclosingCarried = null, Action<BirGraphValue> publishField = null)
    {
        var carried = enclosingCarried == null ? new HashSet<string>(StringComparer.Ordinal)
            : new HashSet<string>(enclosingCarried, StringComparer.Ordinal);
        payload.Visit(node => {
            var name = node switch {
                IBirTypeDeclaration { Name.HasValue: true } declaration => declaration.Name.Value,
                BirNewClosure { SynthClass.HasValue: true } closure => closure.SynthClass.Value.Name.OrDefault(),
                BirNewSam { SynthClass.HasValue: true } sam => sam.SynthClass.Value.Name.OrDefault(),
                _ => null,
            };
            if (name != null) carried.Add(name);
        });
        var parameters = payload is BirInlinePayload inline
            ? inline.Params.OrEmpty().ToHashSet(ReferenceEqualityComparer.Instance) : null;
        var lifted = payload switch {
            BirInlinePayload value => value.Lifted.OrEmpty(),
            BirDefaultCarrier value => value.Lifted.OrEmpty(),
            _ => Array.Empty<BirFunctionDeclaration>(),
        };
        var liftIds = lifted.Where(method => method.DeclarationId.HasValue).Select(method => method.DeclarationId.Value)
            .ToHashSet(StringComparer.Ordinal);
        TypeNode.Fqn Bind(TypeNode.Fqn classifier) =>
            classifier.DeclarationAssembly == null && classifier.ProducerRelative == null && !carried.Contains(classifier.Name)
            && physicalBySemantic.TryGetValue(classifier.Name, out var physical)
                ? classifier with { Name = physical, ProducerRelative = true } : classifier;
        TypeNode Rewrite(TypeNode type) => SourceDeclarationSignature.RewriteType(type, Bind);
        if (payload is BirInlinePayload carrier)
        {
            var parameterTypes = carrier.Params.OrEmpty().Select(parameter => parameter.Type.OrDefault()).ToArray();
            var storage = parameterTypes.Select(type => type == null ? null : Rewrite(type)).ToArray();
            if (!storage.SequenceEqual(parameterTypes)) carrier.ParameterStorage = storage;
            if (!carrier.Static.OrDefault() && carrier.Owner.OrDefault() is string owner
                && Bind(new TypeNode.Fqn(owner)) is { ProducerRelative: true } dispatch)
                carrier.DispatchType = dispatch;
        }
        Walk(payload);

        void Walk(BirGraphValue node)
        {
            if (node is BirDefaultCarrier && !ReferenceEquals(node, payload))
            {
                BindExecutablePayload(node, physicalBySemantic, carried, publishField);
                return;
            }
            if (node is BirAttribute attribute && attribute.Attr.OrDefault() is TypeNode.Fqn { Name: DefaultBirCarrier.AttributeName })
            {
                DefaultBirCarrier.Rewrite(attribute, expression => {
                    BindExecutablePayload((BirGraphValue)expression, physicalBySemantic, carried, publishField);
                    return expression;
                });
                return;
            }
            // A selected declaration carried along with this body is relocated at the
            // consumer. Its original semantic owner is not a reference to the producer.
            if (LexicalDeclarationIds.LocalLiftTarget(node) is string id && liftIds.Contains(id))
                node.RewriteOwnTypeFieldsInPlace((field, _, type) => type is TypeNode.Fqn local
                    && (field == "calleeOwner" || node is BirCallStatic && field is ("owner" or "ownerType"))
                    ? local with { Args = local.Args?.Select(Rewrite).ToArray() } : Rewrite(type));
            else RewriteExecutableTypes(node, Rewrite);
            publishField?.Invoke(node);
            node.VisitChildren(child => {
                // The root parameter Type is a source overload key. Neither the
                // storage type nor an omitted argument's body uses that key.
                if (ReferenceEquals(node, payload) && child is BirParameter parameter
                    && parameters?.Contains(parameter) == true)
                {
                    if (parameter.Default.HasValue) Walk((BirGraphValue)parameter.Default.Value);
                    foreach (var annotation in parameter.Attrs.OrEmpty())
                        if (annotation.Attr.OrDefault() is TypeNode.Fqn { Name: DefaultBirCarrier.AttributeName }) Walk(annotation);
                    return;
                }
                Walk(child);
            });
        }
    }

    internal static void BindImportedExecutablePayload(BirGraphValue payload, string producerAssembly)
    {
        if (string.IsNullOrEmpty(producerAssembly)) throw new ArgumentException("Missing executable carrier assembly", nameof(producerAssembly));
        Walk(payload);
        void Walk(BirGraphValue node)
        {
            if (node is BirAttribute attribute && attribute.Attr.OrDefault() is TypeNode.Fqn { Name: DefaultBirCarrier.AttributeName })
            {
                DefaultBirCarrier.Rewrite(attribute, expression => { Walk((BirGraphValue)expression); return expression; });
                return;
            }
            RewriteExecutableTypes(node, type => SourceDeclarationSignature.RewriteType(type, classifier => classifier switch {
                { ProducerRelative: null } => classifier,
                { ProducerRelative: true, DeclarationAssembly: null } => classifier with { ProducerRelative = null, KotlinAssembly = producerAssembly },
                _ => throw new InvalidDataException("Invalid producer-relative type scope in executable carrier"),
            }));
            node.VisitChildren(Walk);
        }
    }

    static void RewriteExecutableTypes(BirGraphValue node, Func<TypeNode, TypeNode> rewrite)
    {
        if (node is BirMemberReference reference)
        {
            // Only the application belongs to the carrier's Kotlin type frame.
            // The CLR declaration and its open signature are already selected.
            if (reference.DeclaringType.OrDefault() is TypeNode.Fqn { Args: { } arguments } owner)
                reference.DeclaringType = owner with { Args = arguments.Select(rewrite).ToArray() };
            return;
        }
        node.RewriteTypeFieldsInPlace(rewrite);
        // A carried class brings its pre-projection hierarchy into the consumer
        // with it. Scope its classifiers on the same export/import path as the
        // live interface, without changing the source argument layout.
        if (node is BirClassDefinition) RewriteSourceRecords(node, rewrite);
    }
}
