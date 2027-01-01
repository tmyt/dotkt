using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class ClrGenericScalarFacades
{
    internal sealed partial class TaskInputs
    {
        sealed record Input(TypeNode.Fqn Typed, Func<IBirExpression, IBirExpression> Import,
            Func<IBirExpression, IBirExpression> Export);

        internal readonly Dictionary<string, TypeNode[]> CallerBounds = new(StringComparer.Ordinal);
        readonly Dictionary<(string Id, int Index), Input> inputs = new();

        internal void Add(string id, int index, TypeNode.Fqn typed,
            Func<IBirExpression, IBirExpression> import, Func<IBirExpression, IBirExpression> export) =>
            inputs.Add((id, index), new(typed, import, export));

        internal bool TryTaskInput(string id, int index, out TypeNode.Fqn typed,
            out Func<IBirExpression, IBirExpression> import, out Func<IBirExpression, IBirExpression> export)
        {
            var input = inputs.GetValueOrDefault((id, index));
            typed = input?.Typed;
            import = input?.Import;
            export = input?.Export;
            return input != null;
        }
    }

    internal TaskInputs PreparedInputs { get; } = new();

    sealed record TaskInputFamily(TypeNode.Fn[] Inputs, TypeNode KotlinResult, bool OwnerDependent, string[] Overrides, TypeNode[][] Bounds);

    readonly Dictionary<string, TaskInputFamily> taskInputFamilies = new(StringComparer.Ordinal);

    // Capture the authored suspend slots before lowering turns the callbacks
    // into object parameters and splits the declaration into Task and cold entries.
    void CaptureTaskInputs(string id, BirFunctionDeclaration method, SourceDeclarationSignature signature)
    {
        if (!VirtualSlot(method) || method.TypeParams.OrEmpty().Length == 0
            || method.TypeParams.Value.Any(row => row.Reified.OrDefault()) || !ConcreteScalar(signature.Return)
            || (method.RoundtripCallableVisibility.OrDefault() ?? method.Vis.OrDefault()) is not (null or "public" or "protected")
            || method.Generated.OrDefault() || method.FakeOverride.OrDefault() || method.HasNativeOverrideSlot
            || method.Extern.OrDefault() || method.Mods.OrDefault()?.External.OrDefault() == true) return;
        var ownerDependent = method.OwnerDependentSourceSlots is { Count: > 0 };
        var overrides = RoundtripMetadata.SelectedOverrideIds(method);
        if (!ownerDependent && overrides.Length == 0) return;
        if (ClosedTaskInputs(signature.Parameters) is { } inputs)
            taskInputFamilies.Add(id, new(inputs, signature.Return, ownerDependent, overrides,
                method.TypeParams.Value.Select(row => row.Constraints.OrEmpty().Select(BirGraphValue.CopyType).ToArray()).ToArray()));
    }

    // These adapters own no enclosing or method binder. CallbackSlots
    // additionally checks that the closed operands have supported CLR storage.
    static TypeNode.Fn[] ClosedTaskInputs(IReadOnlyList<TypeNode> parameters)
    {
        var inputs = new TypeNode.Fn[parameters.Count];
        for (int i = 0; i < inputs.Length; i++)
        {
            if (ClrMemberResolution.FunctionTypeOf(parameters[i]) is { Suspend: true } callback)
            {
                if (!callback.DelegateParams.Append(callback.Ret).All(ConcreteScalar)) return null;
                inputs[i] = callback;
            }
            else if (!Scalar(parameters[i])) return null;
        }
        return inputs;
    }

    void PrepareTaskInputs(Owner[] owners, BirTypeLowering.PhysicalTypeContext context,
        Func<string, string> allocateTypeName, Action<BirFileDeclaration, BirClassDefinition> admit,
        Func<BirFileDeclaration, TaskCallbackShape, bool, CallbackAdapter> materialize, bool referenceBuild)
    {
        var refs = context.References;
        bool OwnerDependentFamily(string id, HashSet<string> visited)
        {
            if (!visited.Add(id)) return false;
            if (taskInputFamilies.TryGetValue(id, out var family))
                return family.OwnerDependent || family.Overrides.Any(edge => OwnerDependentFamily(edge, visited));
            return refs.DeclarationIsSuspend(id) &&
                refs.TryDeclarationSignatureSlot(id, out var selected) &&
                refs.SelectedOwnerUpperSlots(id, selected.Owner) is { Count: > 0 } &&
                refs.DeclarationSourceParameters(id) is { } source && ClosedTaskInputs(source) != null;
        }

        var prepared = new HashSet<string>(StringComparer.Ordinal);
        foreach (var owner in owners)
        foreach (var method in owner.Methods)
        {
            // Implementing an imported interface creates an obligation even
            // when the implementing class has no public CLR surface of its own.
            foreach (var edge in RoundtripMetadata.SelectedOverrideIds(method))
                if (!prepared.Contains(edge) && refs.DeclarationIsSuspend(edge)
                    && refs.TryDeclarationSignatureSlot(refs.ProjectedEntry(edge), out var projected)
                    && projected.IsInterface && refs.GeneratedMember(projected.RequireReference(), MethodRole.ClrMaterialVirtual) != null)
                    Prepare(edge, owner.File, ClosedTaskInputs(refs.DeclarationSourceParameters(edge)),
                        refs.DeclarationSourceReturn(edge), projected.Return);
            if (method.DeclarationId.OrDefault() is not { } id ||
                !taskInputFamilies.TryGetValue(id, out var family) ||
                !OwnerDependentFamily(id, new(StringComparer.Ordinal))) continue;
            if (!Prepare(id, owner.File, family.Inputs, family.KotlinResult, null, method.DotktValueReturn.OrDefault())) continue;
            // A transitive proof U : V : T does not authorize declaring
            // U : T instead. Project only the actual, direct upper bounds.
            if (family.Bounds.All(row => row is [TypeNode.Tv { Scope: "type" }] or [TypeNode.Fqn { Args: null or [] }]))
                PreparedInputs.CallerBounds[id] = family.Bounds.Select(row =>
                    BirTypeLowering.LowerPhysicalType(row[0], context, false)).ToArray();
        }

        bool Prepare(string id, BirFileDeclaration file, TypeNode.Fn[] inputs, TypeNode result,
            TypeNode selectedTask, bool valueReturn = false)
        {
            if (prepared.Contains(id)) return true;
            var shapes = inputs.Select(input => input == null ? null : CallbackSlots(input, context)).ToArray();
            if (inputs.Where((input, index) => input != null && shapes[index] == null).Any()) return false;
            prepared.Add(id);
            for (int i = 0; i < shapes.Length; i++)
            {
                if (shapes[i] is not { } input) continue;
                var shape = CloseTaskCallback(input, refs);
                if (referenceBuild)
                {
                    PreparedInputs.Add(id, i, shape.Slot, null, null);
                    continue;
                }
                var import = materialize(file, shape, false);
                var export = materialize(file, shape, true);
                PreparedInputs.Add(id, i, shape.Slot,
                    value => ConvertCallback(value, import, physical: true), value => ConvertCallback(value, export, physical: true));
            }
            PreparedInputs.PrepareAwait(id, file, result, selectedTask, valueReturn, context, allocateTypeName, admit, referenceBuild);
            return true;
        }
    }
}
