using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Source recognition's lexical walk, shared by passes that consume source type
// facts. Statement-vector boundaries come from the maintained owning schema.
static partial class SourceGraphRewrite
{
    internal static BirGraphValue Rewrite(BirGraphValue root,
        Func<BirGraphValue, IReadOnlyDictionary<BirLocalBinding, TypeNode>, BirGraphValue> rewrite)
    {
        ArgumentNullException.ThrowIfNull(rewrite);
        var result = root;
        Walk(new BirGraphSlot(() => result, next => result = next), ImmutableDictionary<BirLocalBinding, TypeNode>.Empty);
        return result;

        ImmutableDictionary<BirLocalBinding, TypeNode> Walk(BirGraphSlot slot, ImmutableDictionary<BirLocalBinding, TypeNode> scope)
        {
            var node = slot.Value;
            if (node == null || node is IBirExecutablePayload) return scope;
            var outgoing = VisitChildren(node, scope, Walk, parameterFact: type => type);
            var rewritten = rewrite(node, scope);
            slot.Replace(rewritten);
            return rewritten is BirVariable { Binding.HasValue: true, Type.HasValue: true } variable
                ? outgoing.SetItem(variable.Binding.Value, variable.Type.Value)
                : outgoing;
        }
    }

    // The same environment for an in-place walk that keeps its own fact per
    // declaration. The visitor returns the environment of the next statement. `enter` adds the facts of the
    // parameters that `node` declares. A typed visitor can bind them directly via parameterFact.
    internal static ImmutableDictionary<BirLocalBinding, T> VisitChildren<T>(BirGraphValue node, ImmutableDictionary<BirLocalBinding, T> scope,
        Func<BirGraphSlot, ImmutableDictionary<BirLocalBinding, T>, ImmutableDictionary<BirLocalBinding, T>> visit,
        Func<BirGraphValue, ImmutableDictionary<BirLocalBinding, T>, ImmutableDictionary<BirLocalBinding, T>> enter = null,
        Func<TypeNode, T> parameterFact = null,
        Action<BirGraphValue, ImmutableDictionary<BirLocalBinding, T>> argument = null)
    {
        var outer = scope;
        ImmutableDictionary<BirLocalBinding, T> Bind(ImmutableDictionary<BirLocalBinding, T> current, BirLocalBinding binding, TypeNode type)
            => binding == null || parameterFact == null || type == null ? current : current.SetItem(binding, parameterFact(type));

        // Lambda construction operands belong to the caller. Only the body sees the parameters.
        var lambda = node is BirInlineLambda or BirNewSuspendLambda;
        ImmutableDictionary<BirLocalBinding, T> Parameters(ImmutableDictionary<BirLocalBinding, T> current)
        {
            node.VisitSourceParameterBindings((binding, type) => current = Bind(current, binding, type));
            return enter == null ? current : enter(node, current);
        }
        if (!lambda) scope = Parameters(scope);
        // A constructor's prologue runs first. Its delegation arguments and its body read the locals it declares.
        var prologue = (node as BirConstructor)?.PreStmts.OrDefault();
        if (prologue != null) scope = Statements(prologue, scope);
        node.VisitSourceChildren((field, _, slot) => {
            if (field == "args") argument?.Invoke(slot.Value, scope);
            scope = visit(slot, scope);
        }, region => {
            if (prologue != null && ReferenceEquals(region.Statements, prologue)) return;
            var body = node switch {
                BirForIn loop => Bind(scope, loop.Binding.OrDefault(), loop.Elem.OrDefault()),
                BirForArray loop => Bind(scope, loop.Binding.OrDefault(), loop.Elem.OrDefault()),
                BirCatch handler => Bind(scope, handler.Binding.OrDefault(), handler.ExcType.OrDefault()),
                _ => lambda ? Parameters(scope) : scope,
            };
            // Only a materialized body owns capture formals. Free captures
            // still address the original declaration in the enclosing map.
            if (node is BirInlineLambda inline)
                foreach (var capture in inline.Captures.OrEmpty())
                    if (capture.Mode.OrDefault() == "binding")
                        body = Bind(body, capture.Binding.OrDefault(), capture.Type.OrDefault());
            if (node is BirNewSuspendLambda suspend)
                foreach (var capture in suspend.Captures.OrEmpty())
                    body = Bind(body, capture.Binding.OrDefault(), capture.Type.OrDefault());
            var current = Statements(region.Statements, body);
            if (region.Result is { } result) current = visit(result, current);
            // A Kotlin composite is an ordered expression sequence, not a scope.
            if (node is BirValueBlock block && block.TransparentScope.OrDefault()) scope = current;
        });
        return node is BirConstructor or BirFunctionDeclaration or BirInheritedClassMethod or BirClosureDefinition or BirForIn
            ? outer : scope;

        ImmutableDictionary<BirLocalBinding, T> Statements(IBirStatement[] statements, ImmutableDictionary<BirLocalBinding, T> current)
        {
            for (var index = 0; index < statements.Length; index++)
            {
                var at = index;
                current = visit(new BirGraphSlot(() => (BirGraphValue)statements[at],
                    replacement => statements[at] = (IBirStatement)replacement), current);
            }
            return current;
        }
    }

    // Which locals something assigns, for one pass over the module. The first question reads all files once. A
    // declaration that was not there belongs to code the pass has copied or created since, so its `owner`, the node
    // that holds it, is read then. The original of a copy never answers for the copy.
    //
    // A local function borrows the variables it captures as parameters with bindings of their own. An assignment to such
    // a parameter assigns the location that each call passes for it, through any number of functions. Once it is
    // lowered, the parameter is an ordinary one by reference.
    internal sealed class LocalWrites(IReadOnlyList<BirGraphValue> roots)
    {
        internal LocalWrites(BirGraphValue root) : this([root]) { }

        bool initialized;
        Dictionary<string, BirFunctionDeclaration> locals;
        readonly HashSet<BirVariable> declared = new(ReferenceEqualityComparer.Instance);
        readonly HashSet<BirGraphValue> assigned = new(ReferenceEqualityComparer.Instance);
        readonly HashSet<BirGraphValue> writtenThrough = new(ReferenceEqualityComparer.Instance);
        readonly Dictionary<string, BirFunctionDeclaration> borrowers = new(StringComparer.Ordinal);
        readonly Dictionary<BirGraphValue, List<BirGraphValue>> lenders = new(ReferenceEqualityComparer.Instance);
        readonly HashSet<object> followed = new(ReferenceEqualityComparer.Instance);
        // Evaluation-plan IDs select operands, not local binders. Keep this
        // transient scope separate, including when its address aliases a local.
        readonly Dictionary<string, BirGraphValue> planLocations = new(StringComparer.Ordinal);

        internal bool Assigns(BirVariable declaration, BirGraphValue owner)
        {
            if (!initialized)
            {
                // Declaration IDs cross files; lexical call IDs do not. Index all bodies before following calls.
                var lexical = new Dictionary<string, BirFunctionDeclaration>[roots.Count];
                for (var i = 0; i < roots.Count; i++) lexical[i] = Index(roots[i]);
                for (var i = 0; i < roots.Count; i++) Read(roots[i], lexical[i]);
                initialized = true;
            }
            if (!declared.Contains(declaration)) Read(owner, Index(owner));
            return assigned.Contains(declaration);
        }

        // Declarations with the same contents are still different locals, so the scope compares them by reference.
        Dictionary<string, BirFunctionDeclaration> Index(BirGraphValue node)
        {
            var lexical = new Dictionary<string, BirFunctionDeclaration>(StringComparer.Ordinal);
            node.Visit(part => {
                if (part is BirLocalFunction { Id.HasValue: true, Decl.HasValue: true } local) lexical[local.Id.Value] = local.Decl.Value;
                if (part is BirFunctionDeclaration { DeclarationId.HasValue: true, Body.HasValue: true } method
                    && Array.Exists(method.Params.OrEmpty(), IsBorrowed)) borrowers[method.DeclarationId.Value] = method;
            });
            return lexical;
        }

        void Read(BirGraphValue node, Dictionary<string, BirFunctionDeclaration> lexical)
        {
            locals = lexical;
            planLocations.Clear();
            Visit(new BirGraphSlot(() => node, replacement => node = replacement),
                ImmutableDictionary.Create<BirLocalBinding, BirGraphValue>(
                    ReferenceEqualityComparer.Instance, ReferenceEqualityComparer.Instance));
        }

        static bool IsReference(BirGraphValue declaration) => declaration switch {
            BirParameter { Type.HasValue: true } parameter => SignatureValueTypes.Of(parameter.Type.Value) is TypeNode.ByRef,
            BirVariable { Type.HasValue: true } variable => SignatureValueTypes.Of(variable.Type.Value) is TypeNode.ByRef,
            _ => false,
        };

        static bool IsBorrowed(BirParameter parameter) => IsReference(parameter) || LocalFunctionLowering.IsBorrowedCapture(parameter);

        static ImmutableDictionary<BirLocalBinding, BirGraphValue> Borrowed(BirGraphValue node,
            ImmutableDictionary<BirLocalBinding, BirGraphValue> scope)
        {
            if (node is BirFunctionDeclaration method)
                foreach (var parameter in method.Params.OrEmpty())
                    if (parameter.Binding.HasValue && IsBorrowed(parameter))
                        scope = scope.SetItem(parameter.Binding.Value, parameter);
            return scope;
        }

        BirGraphValue Location(object expression, ImmutableDictionary<BirLocalBinding, BirGraphValue> scope) => expression switch {
            BirLocal { Binding.HasValue: true } local => scope.GetValueOrDefault(local.Binding.Value),
            BirBindingReference { Id.HasValue: true } binding => planLocations.GetValueOrDefault(binding.Id.Value),
            BirByRefOf reference => Location(reference.Inner.OrDefault(), scope),
            BirByRefLoad load => Location(load.Ptr.Value, scope),
            _ => null,
        };

        ImmutableDictionary<BirLocalBinding, BirGraphValue> Visit(BirGraphSlot slot,
            ImmutableDictionary<BirLocalBinding, BirGraphValue> scope)
        {
            var node = slot.Value;
            if (node is null or IBirExecutablePayload) return scope;
            if (node is BirSetLocal { Binding.HasValue: true } write
                && scope.GetValueOrDefault(write.Binding.Value) is { } slotDeclaration)
            {
                if (slotDeclaration is BirParameter parameter && IsBorrowed(parameter) && !IsReference(parameter))
                    WriteThrough(parameter);
                else assigned.Add(slotDeclaration);
            }
            if (node is BirByRefStore store) { followed.Add(store.Ptr.Value); WriteThrough(Location(store.Ptr.Value, scope)); }
            if (node is BirByRefLoad read) followed.Add(read.Ptr.Value);
            if (node is BirByRefOf address && followed.Contains(address)) followed.Add(address.Inner.OrDefault());
            // The readers of a bound address decide. Without a plan that tracks them, something can assign through it.
            var binding = node as BirCallBinding;
            var bindingId = binding?.Id.OrDefault();
            BirGraphValue addressLocation = null;
            if (bindingId != null)
            {
                var value = binding.Expr.OrDefault();
                if (Location(value, scope) is { } location && (binding.Kind.OrDefault() == "address"
                    || value is BirBindingReference || value is BirLocal && IsReference(location)))
                {
                    addressLocation = location;
                    followed.Add(value);
                }
            }
            // A local that holds a reference stands for the location like a borrowed parameter.
            if (node is BirVariable { Init.HasValue: true } holder && IsReference(holder))
            {
                followed.Add(holder.Init.Value);
                Lend(Location(holder.Init.Value, scope), holder);
            }
            // Any use of an address that is not followed can keep it, so something else can assign through it.
            if (!followed.Contains(node) && (node is BirByRefOf or BirBindingReference
                || node is BirLocal && IsReference(Location(node, scope)))) WriteThrough(Location(node, scope));
            var ownedPlan = node switch {
                BirCallEvaluation plan => plan.Bindings.OrDefault(),
                BirConstructor constructor => constructor.DelegationBindings.OrDefault(),
                _ => null,
            };
            var priorPlan = ownedPlan?.Where(item => item.Id.HasValue)
                .Select(item => (Id: item.Id.Value, Previous: planLocations.GetValueOrDefault(item.Id.Value))).ToArray();
            scope = VisitChildren(node, scope, Visit, Borrowed, argument: ArgumentVisitor(node));
            if (priorPlan != null)
                foreach (var (id, previous) in priorPlan) SetPlanLocation(id, previous);
            if (bindingId != null) SetPlanLocation(bindingId, addressLocation);
            if (node is not BirVariable { Binding.HasValue: true } variable) return scope;
            declared.Add(variable);
            return scope.SetItem(variable.Binding.Value, variable);
        }

        void SetPlanLocation(string id, BirGraphValue location)
        {
            if (location == null) planLocations.Remove(id);
            else planLocations[id] = location;
        }

        // Resolve each argument at its evaluation point: a preceding composite may introduce the location.
        // A callee can assign a local that it receives by reference. Use its body when the module defines it.
        Action<BirGraphValue, ImmutableDictionary<BirLocalBinding, BirGraphValue>> ArgumentVisitor(BirGraphValue node)
        {
            var lexical = node is BirCallLocal;
            var id = node switch {
                BirCallLocal call => call.Id.OrDefault(),
                BirCallStatic call => call.Target?.DeclarationId.OrDefault(),
                BirCallInline call => call.DeclarationId.OrDefault(),
                _ => null,
            };
            var parameters = id != null && (lexical ? locals : borrowers).TryGetValue(id, out var borrower) ? borrower.Params.OrEmpty() : null;
            var signature = ErasedElementValues.SourceAddressParameters(node);
            if (signature == null && !lexical && parameters == null) return null;
            var index = 0;
            return (child, scope) => {
                var parameter = parameters != null && index < parameters.Length ? parameters[index] : null;
                if (parameter != null && IsBorrowed(parameter)) { followed.Add(child); Lend(Location(child, scope), parameter); }
                else if (parameters == null && lexical || signature != null && index < signature.Length
                    && SignatureValueTypes.Of(signature[index]) is TypeNode.ByRef) WriteThrough(Location(child, scope));
                index++;
            };
        }

        void Lend(BirGraphValue location, BirGraphValue borrower)
        {
            if (location == null) return;
            if (!lenders.TryGetValue(borrower, out var locations)) lenders[borrower] = locations = new();
            locations.Add(location);
            if (writtenThrough.Contains(borrower)) WriteThrough(location);
        }

        void WriteThrough(BirGraphValue location)
        {
            if (location == null) return;
            if (!(IsReference(location) || location is BirParameter parameter && IsBorrowed(parameter)))
            {
                assigned.Add(location);
                return;
            }
            // A write through a borrowed value changes its pointee, not the slot holding the reference.
            if (!writtenThrough.Add(location)) return;
            foreach (var lender in lenders.GetValueOrDefault(location) ?? []) WriteThrough(lender);
        }
    }
}
