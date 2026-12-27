using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using static ConstrainedReceiverPolicy;

static partial class ConstrainedTypeParameterReceiverBinding
{
    // Phase 1 only: do not author constrained dispatch or align arguments. The
    // inherited-owner walk still needs the receiver's constructed direct bound.
    internal static void CloseOpenOwners(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs = null,
        bool retainFieldReceiverBounds = false)
    {
        var hierarchy = retainFieldReceiverBounds ? SupertypeGraph.CollectSource(roots) : null;
        foreach (var file in roots)
        {
            foreach (var method in file.Methods.OrEmpty()) CloseMethod(method, Array.Empty<ConstraintSlot>(), refs, hierarchy);
            foreach (var type in file.Types.OrEmpty())
            {
                var facts = NullableRepresentationViews.TypeFacts((BirGraphValue)type);
                var frame = ResolvedConstraintFrame(TypeParameterFrame.Declarations(type).ToArray(),
                    DispatchBounds((BirGraphValue)type), facts?.Bounds, facts?.NullableFrame);
                foreach (var constructor in type.Ctors.OrEmpty())
                    CloseBody(constructor.Params.OrEmpty(), constructor.Body.OrEmpty(), frame, Array.Empty<ConstraintSlot>(), refs, hierarchy);
                foreach (var method in type.Methods.OrEmpty()) CloseMethod(method, frame, refs, hierarchy);
            }
        }
        // The current property vocabulary contains accessor names/signatures,
        // not executable getter/setter records. Actual accessors are methods.
    }

    static void CloseMethod(BirFunctionDeclaration method, ConstraintSlot[] owner, ReferenceMetadataIndex refs = null,
        IReadOnlyDictionary<string, SupertypeGraph.Def> hierarchy = null)
    {
        var frame = ResolvedConstraintFrame(method.TypeParams.OrEmpty(), method._ownerConstraintDispatchBounds.OrDefault(),
            method.MethodTypeParameterBoundsPre.OrDefault()?.Bounds, null);
        CloseBody(method.Params.OrEmpty(), method.Body.OrEmpty(), owner, frame, refs, hierarchy);
    }

    static void CloseBody(BirParameter[] parameters, IBirStatement[] body, ConstraintSlot[] owner, ConstraintSlot[] method,
        ReferenceMetadataIndex refs, IReadOnlyDictionary<string, SupertypeGraph.Def> hierarchy)
        => CloseBody(parameters.Select(parameter => (parameter.Binding.OrDefault(), parameter.Type.OrDefault())), body, owner, method, refs, hierarchy);

    static void CloseBody(IEnumerable<(BirLocalBinding Binding, TypeNode Type)> parameters, IBirStatement[] body,
        ConstraintSlot[] owner, ConstraintSlot[] method, ReferenceMetadataIndex refs,
        IReadOnlyDictionary<string, SupertypeGraph.Def> hierarchy = null)
    {
        var locals = new Dictionary<BirLocalBinding, TypeNode>();
        foreach (var parameter in parameters) RecordLocal(locals, parameter.Binding, parameter.Type);
        void Collect(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            if (node is BirVariable variable) RecordLocal(locals, variable.Binding.OrDefault(), variable.Type.OrDefault());
            node.VisitChildren(Collect);
        }
        foreach (var statement in body) Collect((BirGraphValue)statement);

        TypeNode.Tv Receiver(IBirExpression expression)
        {
            if (expression is BirGraphValue value && value.ErasedValueVariableFact.OrDefault() is TypeNode.Tv retained) return retained;
            var type = expression is BirLocal { Binding.HasValue: true } local
                && locals.TryGetValue(local.Binding.Value, out var declared)
                    ? declared : BirGraphStaticType.Surface(expression, locals);
            return Peel(type) as TypeNode.Tv;
        }
        void Bind(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            if (node is BirNewSuspendLambda suspend)
            {
                foreach (var value in suspend.CapValues.OrEmpty())
                    if (value is BirGraphValue capture) Bind(capture);
                return;
            }
            if (hierarchy != null)
            {
                var (fieldOwner, fieldReceiver, visibility) = node switch {
                    BirFieldGet n => (n.OwnerType.OrDefault(), n.Recv.OrDefault(), n.MemberVisibility.OrDefault()),
                    BirSetField n => (n.OwnerType.OrDefault(), n.Recv.OrDefault(), n.MemberVisibility.OrDefault()),
                    BirFieldSetExpression n => (n.OwnerType.OrDefault(), n.Recv.OrDefault(), n.MemberVisibility.OrDefault()),
                    BirLateinitGet n when !n.Static.OrDefault() => (n.OwnerType.OrDefault(), n.Recv.OrDefault(), n.MemberVisibility.OrDefault()),
                    _ => ((TypeNode)null, (IBirExpression)null, (string)null),
                };
                if (fieldOwner is TypeNode.Fqn field && fieldReceiver != null
                    && visibility == "protected" && Receiver(fieldReceiver) is { } fieldVariable)
                {
                    var bounds = ConstraintDeclarations(fieldVariable, owner, method)
                        .Where(candidate => !candidate.Erased && !ContainsProjection(candidate.Constraint))
                        .Select(candidate => candidate.Constraint)
                        .Where(bound => SupertypeGraph.ReachesClassDeclaration(bound, field, hierarchy, refs))
                        .DistinctBy(SupertypeGraph.TypeKey).Take(2).ToArray();
                    // The qualifier (not the field's declaring type) carries
                    // the family proof. Let ordinary carrier projection rewrite
                    // its construction, so a value access can select an existing
                    // exact FieldDef slot even after the original local erases.
                    // An address must keep a real class qualifier instead.
                    if (bounds is [var bound] && (node is not BirFieldGet read || !read._nativeFieldAddress.OrDefault()
                        || bound.Args is not { Length: > 0 }))
                        SetSourceReceiver(node, SourceDispatchCast(fieldReceiver, bound));
                }
            }
            var (selectedOwner, receiver) = node switch {
                BirCallInstance call => (call.OwnerType.OrDefault(), call.Recv.OrDefault()),
                BirNativeInstance call => (call.Type.OrDefault(), call.Recv.OrDefault()),
                BirGenericInstance call => (call.Type.OrDefault(), call.Recv.OrDefault()),
                BirPropertyGet call => (call.Type.OrDefault(), call.Recv.OrDefault()),
                BirPropertySet call => (call.Type.OrDefault(), call.Recv.OrDefault()),
                _ => ((TypeNode)null, (IBirExpression)null),
            };
            if (selectedOwner is TypeNode.Fqn named && receiver != null && Receiver(receiver) is { } variable)
            {
                var route = ConstrainedReceiverPolicy.SelectOwner(ConstraintDeclarations(variable, owner, method), named, refs);
                if (route.Application is { } application)
                {
                    var erased = route.Erased;
                    var closed = (named.Args == null || erased) && application.Args != null ? application : named;
                    // Preserve the actual node and every unrelated call fact. Only
                    // the direct owner and selected-route provenance belong here.
                    switch (node)
                    {
                        case BirCallInstance call: call.Target = call.Target.WithOwnerType(closed); call._erasedConstraintDispatch = erased; break;
                        case BirNativeInstance call: call.Type = closed; call._erasedConstraintDispatch = erased; break;
                        case BirGenericInstance call: call.Type = closed; call._erasedConstraintDispatch = erased; break;
                        case BirPropertyGet call: call.Type = closed; call._erasedConstraintDispatch = erased; break;
                        case BirPropertySet call: call.Type = closed; call._erasedConstraintDispatch = erased; break;
                    }
                }
            }
            node.VisitChildren(Bind);
        }
        foreach (var statement in body) Bind((BirGraphValue)statement);
    }
}
