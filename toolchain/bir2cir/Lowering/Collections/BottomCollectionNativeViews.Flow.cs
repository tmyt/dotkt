using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class BottomCollectionNativeViews
{
    // A recovery helper consumes one object value, not every call occurring
    // under its operand. Follow only result edges and expression-owned locals.
    // The local map binds actual declarations/reads in their lexical vectors;
    // it is not a source declaration catalog or a generated-name convention.
    static void PlanOpaqueCollectionOperand(ReferenceMetadataIndex refs, BirGraphValue operand)
    {
        var bindings = new Dictionary<BirLocal, BirVariable>(ReferenceEqualityComparer.Instance);
        var uses = new Dictionary<BirVariable, List<(BirGraphValue Node, BirGraphValue Parent)>>(ReferenceEqualityComparer.Instance);
        var variables = new HashSet<BirVariable>(ReferenceEqualityComparer.Instance);
        var results = new HashSet<BirLocal>(ReferenceEqualityComparer.Instance);
        var containers = new HashSet<BirGraphValue>(ReferenceEqualityComparer.Instance);
        var native = new Dictionary<BirGraphValue, TypeNode>(ReferenceEqualityComparer.Instance);
        var cache = new Dictionary<BirGraphValue, bool>(ReferenceEqualityComparer.Instance);
        var owned = new HashSet<BirVariable>(ReferenceEqualityComparer.Instance);
        Scan(operand, new(StringComparer.Ordinal), null, false);
        if (!Result(operand)) return;
        foreach (var variable in variables)
            foreach (var (use, parent) in uses.GetValueOrDefault(variable) ?? [])
                if (use is not BirLocal local || !results.Contains(local) && !NullTest(parent, local)) return;

        foreach (var container in containers)
        {
            if (container is BirValueBlock block) block.Type = Obj;
            else ((BirConditional)container).Type = Obj;
            container.RewriteOwnTypeFieldsInPlace((field, _, type) => field == "sty" ? Obj : type);
        }
        foreach (var variable in variables)
        {
            variable.Type = Obj;
            foreach (var (use, _) in uses.GetValueOrDefault(variable) ?? [])
                use.RewriteOwnTypeFieldsInPlace((field, _, type) => field == "sty" ? Obj : type);
        }
        foreach (var (node, physical) in native)
        {
            node.RewriteOwnTypeFieldsInPlace((field, _, type) => field is "ret" or "dynRet" or "sty" ? physical : type);
            node.OpaqueCollectionResult = physical;
        }

        void Scan(BirGraphValue node, Dictionary<string, BirVariable> scope, BirGraphValue parent, bool ownsScope)
        {
            if (node is null or IBirExecutablePayload or BirFunctionDeclaration or BirConstructor or IBirTypeDeclaration) return;
            if (node is BirLocal { Name.HasValue: true } read && scope.TryGetValue(read.Name.Value, out var declaration))
            {
                bindings[read] = declaration;
                Use(declaration, read, parent);
            }
            if (node is BirSetLocal { Name.HasValue: true } write && scope.TryGetValue(write.Name.Value, out var stored))
                Use(stored, write, parent);
            if (node is BirVariable variable)
            {
                Scan(variable.Init.OrDefault() as BirGraphValue, scope, variable, ownsScope);
                if (variable.Name.HasValue) scope[variable.Name.Value] = variable;
                if (ownsScope) owned.Add(variable);
                return;
            }
            if (node is BirValueBlock block)
            {
                var nested = block.TransparentScope.OrDefault() ? scope : new(scope, StringComparer.Ordinal);
                var nestedOwnsScope = ownsScope || !block.TransparentScope.OrDefault();
                foreach (var statement in block.Stmts.OrEmpty()) Scan((BirGraphValue)statement, nested, block, nestedOwnsScope);
                Scan(block.Result.OrDefault() as BirGraphValue, nested, block, nestedOwnsScope);
                return;
            }
            var fields = new Dictionary<string, Dictionary<string, BirVariable>>(StringComparer.Ordinal);
            node.VisitOwnChildSlots((field, role, child) => {
                if (role != BirGenericFrameRole.Lexical) return;
                if (!fields.TryGetValue(field, out var nested)) fields[field] = nested = new(scope, StringComparer.Ordinal);
                Scan(child.Value, nested, node, ownsScope);
            });
        }

        void Use(BirVariable variable, BirGraphValue use, BirGraphValue parent)
        {
            if (!uses.TryGetValue(variable, out var list)) uses[variable] = list = [];
            list.Add((use, parent));
        }

        bool Result(BirGraphValue node)
        {
            if (node == null) return false;
            if (node is BirLocal local)
            {
                results.Add(local);
                // A transparent prefix belongs to its enclosing lexical scope.
                // Outside reads are not visible to this operand-only plan, so
                // it may change storage only under an actual scope it owns.
                if (!bindings.TryGetValue(local, out var variable) || !owned.Contains(variable)
                    || !Result(variable.Init.OrDefault() as BirGraphValue)) return false;
                variables.Add(variable);
                return true;
            }
            if (cache.TryGetValue(node, out var prior)) return prior;
            cache[node] = false;
            bool found;
            if (node is BirValueBlock block)
            {
                found = Result(block.Result.OrDefault() as BirGraphValue);
                if (found) containers.Add(block);
            }
            else if (node is BirConditional conditional)
            {
                found = Result(conditional.Then.OrDefault() as BirGraphValue) | Result(conditional.Else.OrDefault() as BirGraphValue);
                if (found) containers.Add(conditional);
            }
            else if (node is BirCast cast && ObjectSlot(cast.Type.OrDefault()))
                found = Result(cast.E.OrDefault() as BirGraphValue);
            else if (ForeignDeclarationFacts.Read(node)?.DeclaredReturn is {} declared && TryNullableTarget(refs, declared, out var physical))
            {
                native[node] = physical;
                found = true;
            }
            else found = false; // No permission crosses ordinary call args, receivers or unrelated statements.
            cache[node] = found;
            return found;
        }
    }

    static bool NullTest(BirGraphValue parent, BirLocal local)
    {
        var pair = parent switch {
            BirObjectEquals equal => (equal.Lhs.OrDefault(), equal.Rhs.OrDefault()),
            BirBinaryOperation { Op.Value: "===" or "!==" } equal => (equal.Lhs.OrDefault(), equal.Rhs.OrDefault()),
            _ => (null, null),
        };
        static bool Null(IBirExpression value) => value is BirConstant constant
            && (constant.Value.IsNull || constant.Value.OrDefault() is BirLiteral.NullLiteral);
        return ReferenceEquals(pair.Item1, local) && Null(pair.Item2) || ReferenceEquals(pair.Item2, local) && Null(pair.Item1);
    }
}
