using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class LocalFunctionLowering
{
    // Solve alias obligations before hoisting mutates lexical declarations.
    // Edges are actual callLocal IDs and borrowed parameter/source records, not
    // generated names. Value arguments do not alias their source locations.
    static HashSet<BirGraphValue> NativeCaptureLocations(BirFileDeclaration file)
    {
        var locals = new Dictionary<string, BirFunctionDeclaration>(StringComparer.Ordinal);
        LexicalDeclarationIds.WalkBody(file, node => {
            if (node is BirLocalFunction { Id.HasValue: true, Decl.HasValue: true } local)
                locals.Add(local.Id.Value, local.Decl.Value);
        });
        var native = new HashSet<BirGraphValue>(ReferenceEqualityComparer.Instance);
        if (locals.Count == 0) return native;
        // Each use already selects its declaration. An inventory answers that
        // question even across deferred bodies, without a lexical name lookup.
        var storage = new Dictionary<BirLocalBinding, BirGraphValue>();
        LexicalDeclarationIds.WalkBody(file, node => node.VisitLocalBindings((role, binding) => {
            if (role == BirLocalBindingRole.Binder) storage.TryAdd(binding, node);
        }));
        var aliases = new Dictionary<BirGraphValue, List<BirGraphValue>>(ReferenceEqualityComparer.Instance);
        void Link(BirGraphValue left, BirGraphValue right)
        {
            if (left == null || right == null) return;
            if (!aliases.TryGetValue(left, out var forward)) aliases[left] = forward = new();
            if (!aliases.TryGetValue(right, out var reverse)) aliases[right] = reverse = new();
            forward.Add(right);
            reverse.Add(left);
        }
        void Walk(BirGraphValue node, Dictionary<string, BirGraphValue> evaluations)
        {
            if (node is null or IBirExecutablePayload or BirDefaultCarrier or BirDefaultBody) return;
            BirGraphValue Location(BirGraphValue expression) => expression switch {
                BirLocal { Binding.HasValue: true } local => storage.GetValueOrDefault(local.Binding.Value),
                BirByRefOf address => Location(address.Inner.OrDefault() as BirGraphValue),
                BirBindingReference { Id.HasValue: true } binding => evaluations.GetValueOrDefault(binding.Id.Value),
                _ => null,
            };
            if (node is BirCallEvaluation plan)
            {
                evaluations = new(evaluations, StringComparer.Ordinal);
                Bind(plan.Bindings.OrEmpty());
                Walk(plan.Expr.OrDefault() as BirGraphValue, evaluations);
                return;
            }
            if (node is BirConstructor constructor && constructor.DelegationBindings.HasValue)
            {
                var incoming = evaluations;
                evaluations = new(incoming, StringComparer.Ordinal);
                Bind(constructor.DelegationBindings.Value);
                constructor.VisitOwnChildSlots((field, _, slot) => {
                    if (field != "delegationBindings") Walk(slot.Value, field is "baseArgs" or "thisArgs" ? evaluations : incoming);
                });
                return;
            }
            void Bind(BirCallBinding[] bindings)
            {
                foreach (var binding in bindings)
                {
                    Walk(binding.Expr.OrDefault() as BirGraphValue, evaluations);
                    var location = Location(binding.Expr.OrDefault() as BirGraphValue);
                    if (binding.Id.HasValue) evaluations[binding.Id.Value] = location;
                    if (binding.Kind.OrDefault() == "address" && location != null) native.Add(location);
                }
            }
            if (node is BirCallLocal call && call.Id.HasValue && locals.TryGetValue(call.Id.Value, out var target))
            {
                var arguments = call.Args.OrEmpty();
                var selected = target.Params.OrEmpty();
                for (var index = 0; index < Math.Min(arguments.Length, selected.Length); index++)
                    if (IsBorrowedCapture(selected[index]))
                        Link(selected[index], Location(arguments[index] as BirGraphValue));
            }
            if (node is BirByRefOf addressOf && Location(addressOf) is { } addressed) native.Add(addressed);
            var signature = ErasedElementValues.SourceAddressParameters(node);
            var argumentIndex = 0;
            node.VisitSourceChildren((field, _, child) => {
                if (field == "args")
                {
                    if (signature != null && argumentIndex < signature.Length
                        && SignatureValueTypes.Of(signature[argumentIndex]) is TypeNode.ByRef
                        && Location(child.Value) is { } location) native.Add(location);
                    argumentIndex++;
                }
                Walk(child.Value, evaluations);
            }, region => {
                foreach (var statement in region.Statements) Walk((BirGraphValue)statement, evaluations);
                if (region.Result is { } result) Walk(result.Value, evaluations);
            });
        }
        Walk(file, new(StringComparer.Ordinal));
        var pending = new Queue<BirGraphValue>(native);
        while (pending.TryDequeue(out var location))
            foreach (var alias in aliases.GetValueOrDefault(location) ?? [])
                if (native.Add(alias)) pending.Enqueue(alias);
        return native;
    }
}
