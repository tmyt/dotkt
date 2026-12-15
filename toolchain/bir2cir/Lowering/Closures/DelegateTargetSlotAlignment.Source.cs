using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DelegateTargetSlotAlignment
{
    // Late producers publish exact construction roots and their newly appended
    // target classes. Share the declaration-selection and slot rules without
    // revisiting unrelated constructions or authored declarations in the file.
    internal static bool ApplyMaterialized(IEnumerable<ClosureSynthesis.MaterializedOccurrence> roots,
        IEnumerable<BirClassDefinition> declarations, ValueTypeOracle isValue)
        => Apply(roots.Select(root => root.Slot.Value), null, declarations, isValue, null);

    internal static bool Apply(BirFileDeclaration root, ValueTypeOracle isValue,
        Action<BirFunctionDeclaration, TypeNode, TypeNode> returnChanged)
        => Apply([root], root, root.Types.OrEmpty(), isValue, returnChanged);

    static bool Apply(IEnumerable<BirGraphValue> roots, BirFileDeclaration file,
        IEnumerable<IBirTypeDeclaration> declarations, ValueTypeOracle isValue,
        Action<BirFunctionDeclaration, TypeNode, TypeNode> returnChanged)
    {
        _isValue = isValue ?? (_ => false);
        var targets = new LocalDelegateTargets<BirFunctionDeclaration>();
        if (file != null)
            foreach (var method in file.Methods.OrEmpty()) targets.Add(file.FileClass.OrDefault(), method, method);
        foreach (var owner in declarations)
            foreach (var method in owner.Methods.OrEmpty()) targets.Add(owner.Name.OrDefault(), method, method);
        var demands = new Dictionary<BirFunctionDeclaration, Demand>(ReferenceEqualityComparer.Instance);
        foreach (var root in roots) CollectSource(root);
        _moved = false;
        foreach (var (method, demand) in demands) AlignSource(method, demand, returnChanged);
        return _moved;

        void CollectSource(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            var function = node switch {
                BirNewDelegate { Sig.HasValue: false } target => target.FuncType.OrDefault(),
                BirNewClosure closure => closure.FuncType.OrDefault(),
                _ => null,
            };
            if (function is TypeNode.Fn { Suspend: false } fn && targets.Selected((IBirExpression)node) is { } selected)
                Demanded(demands, selected, fn);
            node.VisitGenericFrame((_, _) => { }, (role, child) => {
                if (!NullableRepresentationViews.Frozen(role)
                    && role is not (BirGenericFrameRole.ReferencedDeclaration or BirGenericFrameRole.ResolvedDeclaration
                        or BirGenericFrameRole.OverrideDeclaration)) CollectSource(child);
            });
        }
    }

    static void AlignSource(BirFunctionDeclaration method, Demand demand,
        Action<BirFunctionDeclaration, TypeNode, TypeNode> returnChanged)
    {
        var parameters = method.Params.OrEmpty();
        var plan = Plan(parameters.Select(parameter => parameter.Type.OrDefault()).ToArray(), method.Ret.OrDefault(), demand);
        List<IBirStatement> prologue = null;
        foreach (var index in plan.Parameters)
        {
            var parameter = parameters[index];
            var sourceType = parameter.Type.Value;
            parameter.DelegateRestorationType = sourceType;
            if (method.Body.HasValue && parameter.Name.HasValue)
            {
                var sourceName = parameter.Name.Value;
                var physicalName = CallEvalLowering.FreshBindingId();
                parameter.Name = physicalName;
                (prologue ??= new()).Add(new BirVariable { Name = sourceName, Type = BirGraphValue.CopyType(sourceType),
                    Init = new BirCast { Type = BirGraphValue.CopyType(sourceType), _exactBridgeCast = true,
                        FunctionValueRestoration = true, E = new BirLocal { Name = physicalName, Sty = ObjFqn } } });
            }
            parameter.Type = ObjFqn;
            _moved = true;
        }
        if (prologue != null) method.Body = prologue.Concat(method.Body.Value).ToArray();
        if (plan.Return)
        {
            var before = method.Ret.Value;
            method.Ret = ObjFqn;
            returnChanged?.Invoke(method, before, ObjFqn);
            _moved = true;
        }
    }
}
