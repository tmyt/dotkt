using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DelegateTargetSlotAlignment
{
    // Receivers can contain previously lowered lambdas. Only constructions
    // born in this materialization own new delegate-slot demands.
    internal static bool ApplyMaterialized(ClosureSynthesis.MaterializedClosures materialized, ValueTypeOracle isValue,
        ReferenceMetadataIndex refs = null) => Apply([], isValue, null, materialized, refs).Count != 0;

    internal static HashSet<int> Apply(IReadOnlyList<BirFileDeclaration> files, ValueTypeOracle isValue,
        Action<BirFunctionDeclaration, TypeNode, TypeNode> returnChanged,
        ClosureSynthesis.MaterializedClosures materialized = null, ReferenceMetadataIndex refs = null)
    {
        _isValue = isValue ?? (_ => false);
        var targets = new LocalDelegateTargets<Target>();
        void Add(int file, string owner, IEnumerable<BirFunctionDeclaration> methods)
        {
            foreach (var method in methods) targets.Add(owner, method, new Target(file, method));
        }
        var demands = new Dictionary<Target, Demand>(ReferenceEqualityComparer.Instance);
        if (materialized != null)
        {
            foreach (var owner in materialized.AppendedTypes) Add(0, owner.Name.Value, owner.Methods.OrEmpty());
            foreach (var row in materialized.Provenance) CollectSource(row.Construction);
        }
        else
        {
            for (var i = 0; i < files.Count; i++)
            {
                var file = files[i];
                Add(i, file.FileClass.OrDefault(), file.Methods.OrEmpty());
                foreach (var owner in file.Types.OrEmpty()) Add(i, owner.Name.OrDefault(), owner.Methods.OrEmpty());
            }
            foreach (var file in files) CollectSource(file);
        }
        var moved = new HashSet<int>();
        foreach (var (target, demand) in demands)
            if (AlignSource(target.Method, demand, returnChanged, refs)) moved.Add(target.File);
        return moved;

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
            if (materialized != null) return;
            node.VisitGenericFrame((_, _) => { }, (role, child) => {
                if (!NullableRepresentationViews.Frozen(role)
                    && role is not (BirGenericFrameRole.ReferencedDeclaration or BirGenericFrameRole.ResolvedDeclaration
                        or BirGenericFrameRole.OverrideDeclaration)) CollectSource(child);
            });
        }
    }

    static bool AlignSource(BirFunctionDeclaration method, Demand demand,
        Action<BirFunctionDeclaration, TypeNode, TypeNode> returnChanged, ReferenceMetadataIndex refs)
    {
        var parameters = method.Params.OrEmpty();
        var plan = Plan(parameters.Select(parameter => parameter.Type.OrDefault()).ToArray(), method.Ret.OrDefault(), demand);
        List<IBirStatement> prologue = null;
        foreach (var index in plan.Parameters)
        {
            var parameter = parameters[index];
            var sourceType = parameter.Type.Value;
            parameter.DelegateRestorationType = sourceType;
            if (method.Body.HasValue)
            {
                var restored = parameter.Binding;
                parameter.Binding = new BirLocalBinding();
                (prologue ??= new()).Add(new BirVariable { Binding = restored, Name = parameter.Name, Type = BirGraphValue.CopyType(sourceType),
                    Init = OptionalField<IBirExpression>.Of((IBirExpression)FunctionValueRepresentation.RestoreFunctionSlot(
                        new BirLocal { Binding = parameter.Binding, Sty = ObjFqn }, BirGraphValue.CopyType(sourceType), refs)) });
            }
            parameter.Type = ObjFqn;
        }
        if (prologue != null) method.Body = prologue.Concat(method.Body.Value).ToArray();
        if (plan.Return)
        {
            var before = method.Ret.Value;
            method.Ret = ObjFqn;
            returnChanged?.Invoke(method, before, ObjFqn);
        }
        return plan.Parameters.Length != 0 || plan.Return;
    }
}
