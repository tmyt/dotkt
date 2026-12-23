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
    // declaration. The visitor returns the environment of the next statement.
    internal static void VisitChildren<T>(BirGraphValue node, ImmutableDictionary<string, T> scope,
        Func<BirGraphSlot, ImmutableDictionary<string, T>, ImmutableDictionary<string, T>> visit)
    {
        node.VisitSourceParameters((name, _) => scope = scope.Remove(name));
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

    // Which locals something assigns, for one pass over `root`. The first question reads all of `root` once. A
    // declaration that was not there belongs to code the pass has copied or created since, so its `owner`, the node
    // that holds it, is read then. The original of a copy never answers for the copy.
    internal sealed class LocalWrites(BirGraphValue root)
    {
        readonly HashSet<BirVariable> declared = new(ReferenceEqualityComparer.Instance);
        readonly HashSet<BirVariable> assigned = new(ReferenceEqualityComparer.Instance);

        internal bool Assigns(BirVariable declaration, BirGraphValue owner)
        {
            if (declared.Count == 0) Read(root);
            if (!declared.Contains(declaration)) Read(owner);
            return assigned.Contains(declaration);
        }

        // Declarations with the same contents are still different locals, so the scope compares them by reference.
        void Read(BirGraphValue node) => VisitChildren(node, ImmutableDictionary.Create<string, BirVariable>(
            StringComparer.Ordinal, ReferenceEqualityComparer.Instance), Visit);

        ImmutableDictionary<string, BirVariable> Visit(BirGraphSlot slot, ImmutableDictionary<string, BirVariable> scope)
        {
            var node = slot.Value;
            if (node is null or IBirExecutablePayload) return scope;
            if (node is BirSetLocal { Name.HasValue: true } write) Assign(write.Name.Value);
            VisitReferences(node, Assign);
            VisitChildren(node, scope, Visit);
            if (node is not BirVariable { Name.HasValue: true } variable) return scope;
            declared.Add(variable);
            return scope.SetItem(variable.Name.Value, variable);

            void Assign(string name) { if (scope.TryGetValue(name, out var target)) assigned.Add(target); }
        }

        // A callee can assign a local that it receives by reference. A local function borrows the variables it
        // assigns as parameters of the same name; its calls pass them by reference once it is lowered.
        static void VisitReferences(BirGraphValue node, Action<string> visit)
        {
            void Location(object expression) { if (expression is BirLocal { Name.HasValue: true } local) visit(local.Name.Value); }
            if (node is BirByRefOf address) Location(address.Inner.OrDefault());
            if (node is BirCallBinding binding && binding.Kind.OrDefault() == "address") Location(binding.Expr.OrDefault());
            if (node is BirLocalFunction { Decl.HasValue: true } function)
                foreach (var parameter in function.Decl.Value.Params.OrEmpty())
                    if (parameter.Name.HasValue && LocalFunctionLowering.IsBorrowedCapture(parameter)) visit(parameter.Name.Value);
            if (ErasedElementValues.SourceAddressParameters(node) is not { } signature
                || !Array.Exists(signature, type => SignatureValueTypes.Of(type) is TypeNode.ByRef)) return;
            var index = 0;
            node.VisitOwnChildSlots((field, _, child) => {
                if (field != "args") return;
                if (index < signature.Length && SignatureValueTypes.Of(signature[index]) is TypeNode.ByRef) Location(child.Value);
                index++;
            });
        }
    }
}
