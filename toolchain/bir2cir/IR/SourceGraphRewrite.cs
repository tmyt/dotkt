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
            node.VisitSourceChildren(slot => slot.Replace(Walk(slot.Value, childScope)), region => {
                var current = childScope;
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
    internal static void VisitChildren<T>(BirGraphValue node, ImmutableDictionary<string, T> scope,
        Func<BirGraphSlot, ImmutableDictionary<string, T>, ImmutableDictionary<string, T>> visit,
        Func<BirGraphValue, ImmutableDictionary<string, T>, ImmutableDictionary<string, T>> enter = null,
        Func<TypeNode, T> parameterFact = null)
    {
        node.VisitSourceParameters((name, type) => scope = parameterFact == null
            ? scope.Remove(name) : scope.SetItem(name, parameterFact(type)));
        if (enter != null) scope = enter(node, scope);
        var bound = node switch {
            BirForIn loop => loop.Var.OrDefault(), BirForArray loop => loop.Var.OrDefault(),
            BirFor loop => loop.Var.OrDefault(), BirForRange loop => loop.Var.OrDefault(),
            BirCatch handler => handler.Var.OrDefault(), _ => null,
        };
        // A constructor's prologue runs first. Its delegation arguments and its body read the locals it declares.
        var prologue = (node as BirConstructor)?.PreStmts.OrDefault();
        if (prologue != null) scope = Statements(prologue, scope);
        node.VisitSourceChildren(slot => visit(slot, scope), region => {
            if (prologue != null && ReferenceEquals(region.Statements, prologue)) return;
            var current = Statements(region.Statements, bound == null ? scope : scope.Remove(bound));
            if (region.Result is { } result) visit(result, current);
        });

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
            if (node is BirCallEvaluation plan)
                foreach (var binding in plan.Bindings.OrEmpty())
                    if (binding.Id.HasValue)
                        scope = Location(binding.Expr.OrDefault(), scope) is { } location
                            && (binding.Kind.OrDefault() == "address" || binding.Expr.OrDefault() is BirBindingReference
                                || binding.Expr.OrDefault() is BirLocal && IsReference(location))
                            ? scope.SetItem(BindingKey(binding.Id.Value), location) : scope.Remove(BindingKey(binding.Id.Value));
            return scope;
        }

        static BirGraphValue Location(object expression, ImmutableDictionary<string, BirGraphValue> scope) => expression switch {
            BirLocal { Name.HasValue: true } local => scope.GetValueOrDefault(local.Name.Value),
            BirBindingReference { Id.HasValue: true } binding => scope.GetValueOrDefault(BindingKey(binding.Id.Value)),
            BirByRefOf reference => Location(reference.Inner.OrDefault(), scope),
            BirByRefLoad load => Location(load.Ptr.OrDefault(), scope),
            _ => null,
        };

        ImmutableDictionary<string, BirGraphValue> Visit(BirGraphSlot slot, ImmutableDictionary<string, BirGraphValue> scope)
        {
            var node = slot.Value;
            if (node is null or IBirExecutablePayload) return scope;
            if (node is BirSetLocal { Name.HasValue: true } write) Assign(scope.GetValueOrDefault(write.Name.Value));
            if (node is BirByRefStore store) { followed.Add(store.Ptr.OrDefault()); Assign(Location(store.Ptr.OrDefault(), scope)); }
            if (node is BirByRefLoad read) followed.Add(read.Ptr.OrDefault());
            if (node is BirByRefOf address && followed.Contains(address)) followed.Add(address.Inner.OrDefault());
            // The readers of a bound address decide. Without a plan that tracks them, something can assign through it.
            if (node is BirCallBinding { Id.HasValue: true } binding)
            {
                if (scope.ContainsKey(BindingKey(binding.Id.Value))) followed.Add(binding.Expr.OrDefault());
                else if (binding.Kind.OrDefault() == "address") Assign(Location(binding.Expr.OrDefault(), scope));
            }
            // A local that holds a reference stands for the location like a borrowed parameter.
            if (node is BirVariable { Init.HasValue: true } holder && IsReference(holder))
            {
                followed.Add(holder.Init.Value);
                Lend(Location(holder.Init.Value, scope), holder);
            }
            // Any use of an address that is not followed can keep it, so something else can assign through it.
            if (!followed.Contains(node) && (node is BirByRefOf or BirBindingReference
                || node is BirLocal && IsReference(Location(node, scope)))) Assign(Location(node, scope));
            VisitArguments(node, scope);
            VisitChildren(node, scope, Visit, Borrowed);
            if (node is not BirVariable { Name.HasValue: true } variable) return scope;
            declared.Add(variable);
            return scope.SetItem(variable.Name.Value, variable);
        }

        // A callee can assign a local that it receives by reference. Use its body when the module defines it.
        void VisitArguments(BirGraphValue node, ImmutableDictionary<string, BirGraphValue> scope)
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
            if (signature == null && !lexical && parameters == null) return;
            var index = 0;
            node.VisitOwnChildSlots((field, _, child) => {
                if (field != "args") return;
                var parameter = parameters != null && index < parameters.Length ? parameters[index] : null;
                if (parameter != null && IsBorrowed(parameter)) { followed.Add(child.Value); Lend(Location(child.Value, scope), parameter); }
                else if (parameters == null && lexical || signature != null && index < signature.Length
                    && SignatureValueTypes.Of(signature[index]) is TypeNode.ByRef) Assign(Location(child.Value, scope));
                index++;
            });
        }

        void Lend(BirGraphValue location, BirGraphValue borrower)
        {
            if (location == null) return;
            if (!lenders.TryGetValue(borrower, out var locations)) lenders[borrower] = locations = new();
            locations.Add(location);
            if (assigned.Contains(borrower)) Assign(location);
        }

        void Assign(BirGraphValue location)
        {
            if (location == null || !assigned.Add(location)) return;
            foreach (var lender in lenders.GetValueOrDefault(location) ?? []) Assign(lender);
        }
    }
}
