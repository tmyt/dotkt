using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    internal static void NormalizeInnerFactoryLocalsSource(BirGraphValue declaration, SourceRewriteState state)
    {
        var body = SourceCallableBody(declaration);
        if (!body.HasValue || body.Value.Length == 0) return;

        bool Matches(TypeNode logical, TypeNode physical)
        {
            if (logical is TypeNode.Array logicalArray && physical is TypeNode.Array physicalArray)
                return Matches(logicalArray.Elem is TypeNode.Projection projection ? projection.Of : logicalArray.Elem,
                    physicalArray.Elem);
            return StripProjectionShell(logical) is TypeNode.Fqn source
                && StripProjectionShell(physical) is TypeNode.Fqn target
                && state.Projection.IsCarrierOf(source, target);
        }
        bool TryCarrier(TypeNode type, out TypeNode.Fqn result)
        {
            result = StripProjectionShell(type) as TypeNode.Fqn;
            if (result != null && (result.DeclarationAssembly == null && state.Carriers.Contains(result.Name)
                    || state.References.IsExistentialPhysicalOwner(result))) return true;
            result = null;
            return false;
        }
        TypeNode Physical(TypeNode type)
        {
            if (TryCarrier(type, out var carrier)) return carrier;
            return type is TypeNode.Array array && TryCarrier(array.Elem, out var element)
                ? new TypeNode.Array(element, array.Rank, array.SzArray) : null;
        }

        Dictionary<BirVariable, TypeNode> destinations = null;
        Dictionary<BirLocalBinding, TypeNode> locals = null;
        Dictionary<BirLocalBinding, TypeNode.Fqn> projectedLocals = null;
        Dictionary<BirLocalBinding, TypeNode> projectedArrays = null;
        var pending = new List<BirGraphSlot>();
        void Collect(BirGraphSlot slot)
        {
            var node = slot.Value;
            if (node is IBirExecutablePayload) return;
            if (node is BirVariable variable && variable.Binding.HasValue && variable.Type.HasValue
                && Physical(SourceCarrierExpressionType(variable.Init.OrDefault() as BirGraphValue)) is TypeNode result)
            {
                var projected = state.ProjectedType(variable.Init.OrDefault() as BirGraphValue);
                var arrayProjection = state.ArrayProjection(variable.Init.OrDefault() as BirGraphValue);
                if (Matches(variable.Type.Value, result) || Physical(variable.Type.Value) == result)
                {
                    (destinations ??= new(ReferenceEqualityComparer.Instance))[variable] = result;
                    (locals ??= new())[variable.Binding.Value] = result;
                    if (projected != null) (projectedLocals ??= new())[variable.Binding.Value] = projected;
                    if (arrayProjection != null) (projectedArrays ??= new())[variable.Binding.Value] = arrayProjection;
                }
            }
            node.VisitChildSlots(Collect);
            // Preserve the original post-order worklist. Replacement children
            // are visited only when the next fixed-point iteration rebuilds it.
            if (node is BirVariable or BirLocal or BirCast or BirInstanceOrNull or BirArrayGet
                or BirCallStatic or BirCallInstance or BirNewBoundDelegate
                or BirFieldGet or BirLateinitGet or BirFieldSetExpression or BirSetField) pending.Add(slot);
        }
        void Normalize(BirGraphSlot slot)
        {
            var node = slot.Value;
            if (node is BirVariable variable && destinations?.TryGetValue(variable, out var destination) == true)
                variable.Type = BirGraphValue.CopyType(destination);
            if (node is BirLocal local && local.Binding.OrDefault() is BirLocalBinding binding && locals?.TryGetValue(binding, out var carrier) == true)
            {
                local.Sty = BirGraphValue.CopyType(carrier);
                if (projectedLocals?.TryGetValue(binding, out var projected) == true) state.ProjectionFact(local, projected);
                if (projectedArrays?.TryGetValue(binding, out var arrayProjection) == true) state.ArrayProjection(local, arrayProjection);
            }
            var (target, operand, exact) = node switch {
                BirCast cast => (cast.Type.OrDefault(), cast.E.OrDefault(), cast._exactBridgeCast.OrDefault()),
                BirInstanceOrNull test => (test.Type.OrDefault(), test.E.OrDefault(), false),
                _ => ((TypeNode)null, (IBirExpression)null, false),
            };
            if (!exact && StripSourceNullability(target) is TypeNode.Fqn { Args: { } } castType
                && TryCarrier(SourceCarrierExpressionType(operand as BirGraphValue), out var operandCarrier)
                && state.Projection.TryExistentialCarrier(castType, out var castCarrier)
                && state.References.SameCarrierDefinition(castCarrier, operandCarrier))
            {
                var physical = ReplaceProjectionCore(target, castType, castCarrier);
                if (node is BirCast cast)
                {
                    cast.Type = BirGraphValue.CopyType(physical);
                    if (cast.Sty.HasValue) cast.Sty = BirGraphValue.CopyType(physical);
                }
                else ((BirInstanceOrNull)node).Type = BirGraphValue.CopyType(physical);
            }
            slot.Replace(BindSourceNormalizedNode(node, state));
        }
        while (true)
        {
            var priorDestinations = destinations?.Count ?? 0;
            var priorProjections = projectedLocals?.Count ?? 0;
            pending.Clear();
            for (var index = 0; index < body.Value.Length; index++)
            {
                var at = index;
                Collect(new BirGraphSlot(() => (BirGraphValue)body.Value[at], value => body.Value[at] = (IBirStatement)value));
            }
            foreach (var slot in pending) Normalize(slot);
            if ((destinations?.Count ?? 0) == priorDestinations && (projectedLocals?.Count ?? 0) == priorProjections) break;
        }

        bool CanNormalizeReturn(TypeNode type) => type is TypeNode.Array array
            ? CanNormalizeReturn(array.Elem is TypeNode.Projection projection ? projection.Of : array.Elem)
            : StripProjectionShell(type) is TypeNode.Fqn named
                && (named.DeclarationAssembly == null && state.Owners.ContainsKey(named.Name)
                    || state.References.TryReferenceExistentialCarrier(named, out _));
        if (declaration is not BirFunctionDeclaration method || !method.Ret.HasValue
            || SourceNativeSignature(method, state) || !CanNormalizeReturn(method.Ret.Value)) return;

        TypeNode Result(BirGraphValue expression)
        {
            if (Physical(SourceCarrierExpressionType(expression)) is TypeNode direct) return direct;
            if (expression is BirLocal local && local.Binding.HasValue && locals?.TryGetValue(local.Binding.Value, out var carrier) == true)
                return carrier;
            if (expression is BirValueBlock block) return Result(block.Result.OrDefault() as BirGraphValue);
            if (expression is BirConditional conditional)
            {
                var left = Result(conditional.Then.OrDefault() as BirGraphValue);
                var right = Result(conditional.Else.OrDefault() as BirGraphValue);
                if (left != null && (conditional.Else.OrDefault() is BirThrowExpression || right == left)) return left;
                if (right != null && conditional.Then.OrDefault() is BirThrowExpression) return right;
            }
            return null;
        }
        var returned = new List<TypeNode>();
        var nonCarrier = false;
        void Returns(BirGraphValue node)
        {
            if (node is IBirExecutablePayload or BirLocalFunction) return;
            if (node is BirReturn result)
            {
                if (Result(result.Value.OrDefault() as BirGraphValue) is TypeNode carrier) returned.Add(carrier);
                else nonCarrier = true;
                return;
            }
            node.VisitChildren(Returns);
        }
        foreach (var statement in body.Value) Returns((BirGraphValue)statement);
        var distinct = returned.Distinct().ToArray();
        if (!nonCarrier && distinct.Length == 1 && method.Ret.Value != distinct[0] && Matches(method.Ret.Value, distinct[0]))
            PreserveNormalizedSourceReturn(method, method.Ret.Value, distinct[0], state);
    }

    internal static void NormalizeSourceFixedPoint(IReadOnlyList<BirFileDeclaration> roots, SourceRewriteState state,
        IReadOnlyList<SharedSyntheticSynthesis.CellStorage> cells)
    {
        var localCarriers = cells is { Count: > 0 } ? state.Owners.Values.Where(owner => owner.Needed)
            .ToDictionary(owner => owner.Name, owner => owner.ErasedName, StringComparer.Ordinal) : null;
        void AlignCells()
        {
            if (cells is { Count: > 0 }) ExistentialSharedCellAlignment.ApplyAll(roots, cells, localCarriers, state.References);
        }
        var normalized = new Dictionary<string, TypeNode>(StringComparer.Ordinal);
        void Walk(BirGraphSlot slot)
        {
            var node = slot.Value;
            if (node is IBirExecutablePayload) return;
            // Before inherited-owner binding, an instance owner can still be
            // the derived receiver. The selected ID already names the base
            // declaration. An explicitly foreign owner cannot use a local row.
            if (node is BirCallStatic { MemberRef.IsPresent: false } or BirCallInstance { MemberRef.IsPresent: false }
                && node.DeclarationIdentityFact.OrDefault() is string id
                && SourceSelectedOwner(node) is TypeNode.Fqn { DeclarationAssembly: null }
                && normalized.TryGetValue(id, out var result))
            {
                var semantic = SourceCarrierExpressionType(node);
                // This pass publishes sty even if absent. Other result stamps
                // retain their authored absence/null, unlike general call binding.
                if (node is BirCallStatic call)
                {
                    call.Sty = BirGraphValue.CopyType(result);
                    if (call.Ret.HasValue) call.Ret = BirGraphValue.CopyType(result);
                    if (call.DynRet.HasValue) call.DynRet = BirGraphValue.CopyType(result);
                }
                else if (node is BirCallInstance instance)
                {
                    instance.Sty = BirGraphValue.CopyType(result);
                    if (instance.Ret.HasValue) instance.Ret = BirGraphValue.CopyType(result);
                    if (instance.DynRet.HasValue) instance.DynRet = BirGraphValue.CopyType(result);
                }
                if (result is TypeNode.Array { Elem: var element }
                    && IsExistentialPhysicalCarrier(element, state.Owners, state.References)
                    && semantic is TypeNode.Array semanticArray)
                    state.ArrayProjection(node, semanticArray.Elem is TypeNode.Projection projection ? projection.Of : semanticArray.Elem);
                else if (semantic != null && IsExistentialPhysicalCarrier(result, state.Owners, state.References))
                    state.ProjectionFact(node, semantic);
            }
            node.VisitChildSlots(Walk);
            node = BindSourceConsumerNode(node, state);
            slot.Replace(node);
            if (SourceCallableBody(node).HasValue && SourceCallableHasParameters(node)) NormalizeInnerFactoryLocalsSource(node, state);
        }
        void Consumers()
        {
            foreach (var root in roots)
                Walk(new BirGraphSlot(() => root, replacement => {
                    if (!ReferenceEquals(replacement, root)) throw new InvalidOperationException("Carrier normalization replaced a file declaration");
                }));
        }
        bool Collect()
        {
            var found = false;
            void Methods(IEnumerable<BirFunctionDeclaration> methods, string owner)
            {
                foreach (var method in methods)
                {
                    if (!state.TakeNormalized(method) || !method.Body.HasValue || !method.Params.HasValue
                        || method.DeclarationId.OrDefault() is not string id || !method.Ret.HasValue
                        || !ContainsPhysicalExistential(method.Ret.Value, state.Owners, state.References)) continue;
                    if (normalized.TryGetValue(id, out var prior) && prior != method.Ret.Value)
                        throw new InvalidOperationException($"normalized declaration '{owner}:{id}' has conflicting physical return carriers");
                    normalized[id] = method.Ret.Value;
                    found = true;
                }
            }
            foreach (var root in roots)
            {
                if (root.FileClass.HasValue) Methods(root.Methods.OrEmpty(), root.FileClass.Value);
                foreach (var type in root.Types.OrEmpty())
                    if (type.Name.HasValue) Methods(type.Methods.OrEmpty(), type.Name.Value);
            }
            return found;
        }
        AlignCells();
        Consumers();
        while (Collect()) Consumers();
        if (cells is { Count: > 0 }) { AlignCells(); Consumers(); }
    }
}
