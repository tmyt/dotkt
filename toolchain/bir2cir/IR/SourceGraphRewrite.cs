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
        Func<BirGraphValue, IReadOnlyDictionary<string, TypeNode>, BirGraphValue> rewrite)
    {
        ArgumentNullException.ThrowIfNull(rewrite);
        return Walk(root, ImmutableDictionary.Create<string, TypeNode>(StringComparer.Ordinal));

        BirGraphValue Walk(BirGraphValue node, ImmutableDictionary<string, TypeNode> scope)
        {
            if (node == null || node is IBirExecutablePayload) return node;
            var childScope = scope;
            node.VisitSourceParameters((name, type) => childScope = childScope.SetItem(name, type));
            node.VisitSourceChildren(slot => {
                slot.Replace(Walk(slot.Value, childScope));
                if (node is BirForIn && slot.Value is BirVariable cursor)
                    childScope = childScope.SetItem(cursor.Name.Value, cursor.Type.Value);
            }, region => {
                var current = childScope;
                if (node is BirForIn { Var.HasValue: true, Elem.HasValue: true } loop)
                    current = current.SetItem(loop.Var.Value, loop.Elem.Value);
                var statements = region.Statements;
                for (var index = 0; index < statements.Length; index++)
                {
                    statements[index] = (IBirStatement)Walk((BirGraphValue)statements[index], current);
                    if (statements[index] is BirVariable { Name.HasValue: true, Type.HasValue: true } variable)
                        current = current.SetItem(variable.Name.Value, variable.Type.Value);
                }
                if (region.Result is { } result) result.Replace(Walk(result.Value, current));
            });
            return rewrite(node, scope);
        }
    }

    // The same environment for an in-place walk that keeps its own fact per
    // declaration. The visitor returns the environment of the next statement. `enter` adds the facts of the
    // parameters that `node` declares. A typed visitor can bind them directly via parameterFact.
    internal static ImmutableDictionary<string, T> VisitChildren<T>(BirGraphValue node, ImmutableDictionary<string, T> scope,
        Func<BirGraphSlot, ImmutableDictionary<string, T>, ImmutableDictionary<string, T>> visit,
        Func<BirGraphValue, ImmutableDictionary<string, T>, ImmutableDictionary<string, T>> enter = null,
        Func<TypeNode, T> parameterFact = null,
        Action<BirGraphValue, ImmutableDictionary<string, T>> argument = null)
    {
        var outer = scope;
        ImmutableDictionary<string, T> Bind(ImmutableDictionary<string, T> current, string name, TypeNode type)
            => name == null ? current : parameterFact == null || type == null
                ? current.Remove(name) : current.SetItem(name, parameterFact(type));

        // Lambda construction operands belong to the caller. Only the body sees the parameters.
        var lambda = node is BirInlineLambda or BirNewSuspendLambda;
        ImmutableDictionary<string, T> Parameters(ImmutableDictionary<string, T> current)
        {
            node.VisitSourceParameters((name, type) => current = Bind(current, name, type));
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
                BirForIn loop => Bind(scope, loop.Var.OrDefault(), loop.Elem.OrDefault()),
                BirForArray loop => Bind(scope, loop.Var.OrDefault(), loop.Elem.OrDefault()),
                BirFor loop => Bind(scope, loop.Var.OrDefault(), null),
                BirForRange loop => Bind(scope, loop.Var.OrDefault(), null),
                BirCatch handler => Bind(scope, handler.Var.OrDefault(), handler.ExcType.OrDefault()),
                _ => lambda ? Parameters(scope) : scope,
            };
            var current = Statements(region.Statements, body);
            if (region.Result is { } result) current = visit(result, current);
            // A Kotlin composite is an ordered expression sequence, not a scope.
            if (node is BirValueBlock block && block.TransparentScope.OrDefault()) scope = current;
        });
        return node is BirConstructor or BirFunctionDeclaration or BirInheritedClassMethod or BirClosureDefinition or BirForIn
            ? outer : scope;

        ImmutableDictionary<string, T> Statements(IBirStatement[] statements, ImmutableDictionary<string, T> current)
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
    // A local function borrows the variables it captures as parameters with names of their own. An assignment to such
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
            VisitChildren(node, ImmutableDictionary.Create<string, BirGraphValue>(
                StringComparer.Ordinal, ReferenceEqualityComparer.Instance), Visit, Borrowed);
        }

        static bool IsReference(BirGraphValue declaration) => declaration switch {
            BirParameter { Type.HasValue: true } parameter => SignatureValueTypes.Of(parameter.Type.Value) is TypeNode.ByRef,
            BirVariable { Type.HasValue: true } variable => SignatureValueTypes.Of(variable.Type.Value) is TypeNode.ByRef,
            _ => false,
        };

        static bool IsBorrowed(BirParameter parameter) => IsReference(parameter) || LocalFunctionLowering.IsBorrowedCapture(parameter);

        // A call plan binds an address ahead of the call, which then reads the binding by its ID. The address is that
        // of a local, or a reference that is passed on.
        static string BindingKey(string id) => "\0" + id;

        static ImmutableDictionary<string, BirGraphValue> Borrowed(BirGraphValue node, ImmutableDictionary<string, BirGraphValue> scope)
        {
            if (node is BirFunctionDeclaration method)
                foreach (var parameter in method.Params.OrEmpty())
                    if (parameter.Name.HasValue && IsBorrowed(parameter))
                        scope = scope.SetItem(parameter.Name.Value, parameter);
            return scope;
        }

        static BirGraphValue Location(object expression, ImmutableDictionary<string, BirGraphValue> scope) => expression switch {
            BirLocal { Name.HasValue: true } local => scope.GetValueOrDefault(local.Name.Value),
            BirBindingReference { Id.HasValue: true } binding => scope.GetValueOrDefault(BindingKey(binding.Id.Value)),
            BirByRefOf reference => Location(reference.Inner.OrDefault(), scope),
            BirByRefLoad load => Location(load.Ptr.Value, scope),
            _ => null,
        };

        ImmutableDictionary<string, BirGraphValue> Visit(BirGraphSlot slot, ImmutableDictionary<string, BirGraphValue> scope)
        {
            var node = slot.Value;
            if (node is null or IBirExecutablePayload) return scope;
            if (node is BirSetLocal { Name.HasValue: true } write
                && scope.GetValueOrDefault(write.Name.Value) is { } slotDeclaration)
            {
                if (slotDeclaration is BirParameter parameter && IsBorrowed(parameter) && !IsReference(parameter))
                    WriteThrough(parameter);
                else assigned.Add(slotDeclaration);
            }
            if (node is BirByRefStore store) { followed.Add(store.Ptr.Value); WriteThrough(Location(store.Ptr.Value, scope)); }
            if (node is BirByRefLoad read) followed.Add(read.Ptr.Value);
            if (node is BirByRefOf address && followed.Contains(address)) followed.Add(address.Inner.OrDefault());
            // The readers of a bound address decide. Without a plan that tracks them, something can assign through it.
            if (node is BirCallBinding { Id.HasValue: true } binding)
            {
                var key = BindingKey(binding.Id.Value);
                var value = binding.Expr.OrDefault();
                if (Location(value, scope) is { } location && (binding.Kind.OrDefault() == "address"
                    || value is BirBindingReference || value is BirLocal && IsReference(location)))
                {
                    scope = scope.SetItem(key, location);
                    followed.Add(value);
                }
                else scope = scope.Remove(key);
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
            var incoming = scope;
            scope = VisitChildren(node, scope, Visit, Borrowed, argument: ArgumentVisitor(node));
            if (node is BirCallEvaluation plan)
                foreach (var item in plan.Bindings.OrEmpty())
                    if (item.Id.HasValue)
                    {
                        var key = BindingKey(item.Id.Value);
                        scope = incoming.TryGetValue(key, out var prior) ? scope.SetItem(key, prior) : scope.Remove(key);
                    }
            if (node is not BirVariable { Name.HasValue: true } variable) return scope;
            declared.Add(variable);
            return scope.SetItem(variable.Name.Value, variable);
        }

        // Resolve each argument at its evaluation point: a preceding composite may introduce the location.
        // A callee can assign a local that it receives by reference. Use its body when the module defines it.
        Action<BirGraphValue, ImmutableDictionary<string, BirGraphValue>> ArgumentVisitor(BirGraphValue node)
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
