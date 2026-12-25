using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class BottomCollectionNativeViews
{
    // A recovery helper consumes one object value, not every call occurring
    // under its operand. Follow only result edges and expression-owned locals.
    // Track just the declarations owned by the operand and their actual uses;
    // transparent prefixes belong to whatever surrounding scope executes them.
    static void PlanOpaqueCollectionOperand(ReferenceMetadataIndex refs, BirGraphValue operand)
    {
        var owned = new Dictionary<BirLocalBinding, BirVariable>();
        var uses = new Dictionary<BirLocalBinding, List<(BirGraphValue Node, BirGraphValue Parent)>>();
        var variables = new HashSet<BirVariable>(ReferenceEqualityComparer.Instance);
        var results = new HashSet<BirLocal>(ReferenceEqualityComparer.Instance);
        var containers = new HashSet<BirGraphValue>(ReferenceEqualityComparer.Instance);
        var native = new Dictionary<BirGraphValue, TypeNode>(ReferenceEqualityComparer.Instance);
        var cache = new Dictionary<BirGraphValue, bool>(ReferenceEqualityComparer.Instance);
        Scan(operand, null, false);
        if (!Result(operand)) return;
        foreach (var variable in variables)
            foreach (var (use, parent) in uses.GetValueOrDefault(variable.Binding.Value) ?? [])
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
            foreach (var (use, _) in uses.GetValueOrDefault(variable.Binding.Value) ?? [])
                use.RewriteOwnTypeFieldsInPlace((field, _, type) => field == "sty" ? Obj : type);
        }
        foreach (var (node, physical) in native)
        {
            node.RewriteOwnTypeFieldsInPlace((field, _, type) => field is "ret" or "dynRet" or "sty" ? physical : type);
            node.OpaqueCollectionResult = physical;
        }

        void Scan(BirGraphValue node, BirGraphValue parent, bool ownsScope)
        {
            if (node is null or IBirExecutablePayload or BirFunctionDeclaration or BirConstructor or IBirTypeDeclaration) return;
            node.VisitLocalBindings((role, binding) => {
                if (role == BirLocalBindingRole.Binder && ownsScope && node is BirVariable variable)
                    owned[binding] = variable;
                if (role != BirLocalBindingRole.Use) return;
                if (!uses.TryGetValue(binding, out var list)) uses[binding] = list = [];
                list.Add((node, parent));
            });
            var nestedOwnsScope = ownsScope || node is BirValueBlock block && !block.TransparentScope.OrDefault();
            node.VisitOwnChildSlots((_, role, child) => {
                if (role == BirGenericFrameRole.Lexical) Scan(child.Value, node, nestedOwnsScope);
            });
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
                if (!local.Binding.HasValue || !owned.TryGetValue(local.Binding.Value, out var variable)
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
