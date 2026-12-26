using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class InlineExpansion
{
    sealed record InlineBoxRequest(BirLocalBinding Source, TypeNode CellType, TypeNode Element,
        LocalFieldDefinitions.SharedCellStorage Storage, HashSet<FieldDefinitionIdentity> CaptureSlots);
    sealed record InlineBoxScope(BirGraphValue Declaration, BirGraphSlot Body, string LocalId);
    readonly Dictionary<string, string> refCellNames = new(StringComparer.Ordinal);
    readonly Dictionary<string, BirRefTypeDeclaration> generatedRefCells = new(StringComparer.Ordinal);
    readonly List<InlineBoxRequest> boxRequests = new();
    readonly Dictionary<BirCallLocal, HashSet<int>> boxedLocalCallArguments = new(ReferenceEqualityComparer.Instance);

    string RefCellNameFor(TypeNode element)
    {
        // Scalar type serialization is the established synthetic-name key, not a
        // graph hand-off. Preserve its complete classifier/context information.
        var key = element == null ? "null" : TypeNode.ToJson(element);
        if (refCellNames.TryGetValue(key, out var name)) return name;
        var mangled = new string(key.Select(value => char.IsLetterOrDigit(value) ? value : '_').ToArray());
        if (mangled.Length > 60) mangled = mangled.Substring(0, 60) + "_" + (uint)StringComparer.Ordinal.GetHashCode(key);
        name = "dotkt$inlmatref$Ref$" + mangled;
        refCellNames[key] = name;
        return name;
    }

    LocalFieldDefinitions.SharedCellStorage RequestBox(BirInlineCapture capture, IBirExpression operand,
        BirCaptureDescriptor field, TypeNode cellType, TypeNode element)
    {
        var source = operand is BirLocal { Binding.HasValue: true } local ? local.Binding.Value
            : throw new InvalidOperationException("a mutable inline capture must retain its source local location");
        var refName = cellType is TypeNode.Fqn cell ? cell.Name
            : throw new InvalidOperationException("inline capture sharedCellType must name its cell declaration");
        LocalFieldDefinitions.SharedCellStorage storage;
        if (capture == null)
        {
            if (!generatedRefCells.TryGetValue(refName, out var declaration))
                generatedRefCells.Add(refName, declaration = new BirRefTypeDeclaration {
                    Name = refName, Elem = element, TypeParams = Array.Empty<BirTypeParameter>(),
                    LocalFieldDefinition = new FieldDefinitionIdentity(),
                });
            storage = LocalFieldDefinitions.SharedCellStorage.Of(declaration.LocalFieldDefinition,
                SharedSyntheticSynthesis.CellConstructorId(refName));
        }
        else storage = LocalFieldDefinitions.SharedCellStorage.Of(capture);
        // This is a field of this materialization, not the shared cell's
        // declaration or a capture name from the inline template.
        var slot = LocalFieldDefinitions.IdentityOf(field);
        var existing = boxRequests.FirstOrDefault(request => request.Source == source && TypeNodeDataEquality.Equal(request.CellType, cellType));
        if (existing != null)
        {
            if (existing.Storage != storage)
                throw new InvalidOperationException("inline capture disagrees on its selected shared cell storage");
            existing.CaptureSlots.Add(slot);
        }
        else boxRequests.Add(new InlineBoxRequest(source, cellType, element, storage,
            new HashSet<FieldDefinitionIdentity> { slot }));
        return storage;
    }

    static BirGraphValue RewriteBoxedCaptureInCarrier(BirGraphValue node,
        IReadOnlyDictionary<BirLocalBinding, (BirCaptureDescriptor Field, TypeNode Cell, TypeNode Element, LocalFieldDefinitions.SharedCellStorage Value)> storage, string owner)
    {
        if (node is BirLocal { Binding.HasValue: true } local && storage.TryGetValue(local.Binding.Value, out var read))
            return read.Value.Select(new BirFieldGet {
                OwnerType = read.Cell, Recv = OptionalField<IBirExpression>.Of(ReadCapture(read.Field, owner)),
                Name = "v", Sty = OptionalField<TypeNode>.Of(read.Element),
            });
        if (node is BirSetLocal { Binding.HasValue: true } write && storage.TryGetValue(write.Binding.Value, out var target))
            return target.Value.Select(new BirSetField {
                OwnerType = target.Cell, Recv = OptionalField<IBirExpression>.Of(ReadCapture(target.Field, owner)), Name = "v",
                Value = write.Value.HasValue ? OptionalField<IBirExpression>.Of((IBirExpression)RewriteBoxedCaptureInCarrier(
                    (BirGraphValue)write.Value.Value, storage, owner)) : write.Value,
            });
        // A direct capture forwards the location, not a snapshot of its current value.
        if (CaptureValues(node) is { } values)
        {
            for (var i = 0; i < values.Length; i++)
                values[i] = values[i] is BirLocal { Binding.HasValue: true } source && storage.TryGetValue(source.Binding.Value, out var capture)
                    ? ReadCapture(capture.Field, owner)
                    : (IBirExpression)RewriteBoxedCaptureInCarrier((BirGraphValue)values[i], storage, owner);
            return node;
        }
        VisitCaptureOperands(node, slot => slot.Replace(RewriteBoxedCaptureInCarrier(slot.Value, storage, owner)));
        return node;
    }

    internal void FinishCaptureBoxing()
    {
        if (boxRequests.Count == 0) return;
        if (generatedRefCells.Count != 0)
            Pass.File.RefTypes = Pass.File.RefTypes.OrEmpty().Concat(generatedRefCells.Values).ToArray();

        var scopes = CollectBoxScopes();
        var pending = new Queue<(int Scope, InlineBoxRequest Request)>();
        for (var scope = 0; scope < scopes.Count; scope++)
            foreach (var request in boxRequests)
                foreach (var source in MaterializedCaptureSources(scopes[scope].Body.Value, request))
                    pending.Enqueue((scope, request with { Source = source }));
        var completed = new HashSet<(int Scope, BirLocalBinding Binding, string Cell)>();
        var rewrites = new List<(int Scope, InlineBoxRequest Request)>();
        while (pending.TryDequeue(out var entry))
        {
            var request = entry.Request;
            var scope = scopes[entry.Scope];
            if (!completed.Add((entry.Scope, request.Source, TypeNode.ToJson(request.CellType)))) continue;
            var parameters = scope.Declaration switch {
                BirFunctionDeclaration method => method.Params.OrEmpty(), BirConstructor constructor => constructor.Params.OrEmpty(),
                _ => Array.Empty<BirParameter>(),
            };
            // Other scope owners have lambda parameters, never local-function
            // forwarding slots; matching one remains an invalid lexical location.
            var lambdaParameters = scope.Declaration switch {
                BirClosureDefinition closure => closure.Params.OrEmpty(), BirNewSuspendLambda suspend => suspend.Params.OrEmpty(),
                _ => Array.Empty<BirLambdaParameter>(),
            };
            var index = Array.FindIndex(parameters, parameter => parameter.Binding.OrDefault() == request.Source);
            if (index < 0 && lambdaParameters.Any(parameter => parameter.Binding.OrDefault() == request.Source))
                throw new InvalidOperationException("shared inline capture is missing its lexical parameter location");
            if (index >= 0)
            {
                if (scope.LocalId == null || !parameters[index].SharedCellType.HasValue)
                    throw new InvalidOperationException("shared inline capture is missing its lexical parameter location");
                parameters[index].Type = request.CellType;
                for (var caller = 0; caller < scopes.Count; caller++)
                {
                    var callerIndex = caller;
                    void VisitCalls(BirGraphValue node)
                    {
                        if (node == null || node is BirLocalFunction) return;
                        if (node is BirCallLocal call && call.Id.OrDefault() == scope.LocalId)
                        {
                            if (!call.Args.HasValue || index >= call.Args.Value.Length || call.Args.Value[index] == null)
                                throw new InvalidOperationException("shared local-function capture must pass its source location");
                            var arguments = call.Args.Value;
                            var argument = arguments[index];
                            var typeArguments = call.TypeArgs.OrEmpty();
                            var cell = InstantiateBoxType(request.CellType, typeArguments);
                            var element = InstantiateBoxType(request.Element, typeArguments);
                            call.Sig.Value[index] = cell;
                            if (argument is BirFieldGet read && request.Storage.Selects(read)
                                && TypeNodeDataEquality.Equal(read.OwnerType.OrDefault(), cell) && read.Recv.HasValue)
                                arguments[index] = Copy(read.Recv.Value);
                            else
                            {
                                if (argument is not BirLocal { Binding.HasValue: true } source)
                                    throw new InvalidOperationException("shared local-function capture must pass its source location");
                                if (!boxedLocalCallArguments.TryGetValue(call, out var slots)) boxedLocalCallArguments[call] = slots = new();
                                slots.Add(index);
                                pending.Enqueue((callerIndex, new InlineBoxRequest(source.Binding.Value,
                                    cell, element, request.Storage, new())));
                            }
                        }
                        VisitCaptureOperands(node, slot => VisitCalls(slot.Value));
                    }
                    VisitCalls(scopes[caller].Body.Value);
                }
            }
            rewrites.Add(entry);
        }
        // Resolve the complete forwarding graph before any caller reads change.
        foreach (var entry in rewrites)
        {
            var request = entry.Request;
            var scope = scopes[entry.Scope];
            if (BoxUnsafeReason(scope.Body.Value, request.Source, request.CellType, request.Element) is string reason)
                throw new NotSupportedException($"inline splice: cannot ref-cell-box captured variable — {reason}");
            scope.Body.Replace(BoxVarInBody(scope.Body.Value, request.Source, request.CellType, request.Element, request.Storage));
        }
    }

    List<InlineBoxScope> CollectBoxScopes()
    {
        var scopes = new List<InlineBoxScope>();
        BirGraphSlot Body(Func<OptionalField<IBirStatement[]>> read, Action<IBirStatement[]> write) => new(
            () => BodyGraph(read()), value => write(((BirValueBlock)value).Stmts.OrEmpty()));
        void Add(BirGraphValue declaration, BirGraphSlot body, string local = null)
        {
            scopes.Add(new InlineBoxScope(declaration, body, local));
            CollectLocals(body.Value);
        }
        void CollectLocals(BirGraphValue node)
        {
            if (node == null) return;
            if (node is BirLocalFunction local && local.Decl.HasValue && local.Decl.Value.Body.HasValue)
            {
                var declaration = local.Decl.Value;
                Add(declaration, Body(() => declaration.Body, value => declaration.Body = value), local.Id.OrDefault());
                return;
            }
            if (node is BirNewClosure { SynthClass.HasValue: true } closure && closure.SynthClass.Value.Body.HasValue)
            {
                var synthetic = closure.SynthClass.Value;
                Add(synthetic, Body(() => synthetic.Body, value => synthetic.Body = value));
            }
            if (node is BirNewSuspendLambda suspend && suspend.Body.HasValue)
                Add(suspend, Body(() => suspend.Body, value => suspend.Body = value));
            VisitCaptureOperands(node, slot => CollectLocals(slot.Value));
        }
        foreach (var method in Pass.File.Methods.OrEmpty())
            if (method.Body.HasValue) Add(method, Body(() => method.Body, value => method.Body = value));
        foreach (var type in Pass.File.Types.OrEmpty())
        {
            foreach (var method in type.Methods.OrEmpty())
                if (method.Body.HasValue) Add(method, Body(() => method.Body, value => method.Body = value));
            foreach (var constructor in type.Ctors.OrEmpty())
                if (constructor.Body.HasValue) Add(constructor, Body(() => constructor.Body, value => constructor.Body = value));
        }
        void Initializers(BirFieldDeclaration[] fields)
        {
            foreach (var field in fields)
                if (field.Init.HasValue) Add(field, new BirGraphSlot(() => (BirGraphValue)field.Init.Value,
                    value => field.Init = OptionalField<IBirExpression>.Of((IBirExpression)value)));
        }
        Initializers(Pass.File.Fields.OrEmpty());
        foreach (var type in Pass.File.Types.OrEmpty()) Initializers(type.Fields.OrEmpty());
        return scopes;
    }

    // Capture processing deliberately does not enter nested lexical functions, synthetic
    // bodies, or a state machine's body. Their construction operands stay live.
    static void VisitCaptureOperands(BirGraphValue node, Action<BirGraphSlot> visit)
    {
        if (node is BirLocalFunction or IBirExecutablePayload or BirDefaultCarrier) return;
        if (node is BirNewSuspendLambda or BirInlineLambda) node.VisitCurrentFrameSlots(visit);
        else WithoutSyntheticDeclarationSlots(node, visit);
    }

    static IBirExpression[] CaptureValues(BirGraphValue node) => node switch {
        BirNewClosure closure => closure.Captures.OrDefault(),
        BirNewSam sam => sam.Captures.OrDefault(),
        BirNewSuspendLambda suspend => suspend.CapValues.Value,
        _ => null,
    };

    static IEnumerable<BirLocalBinding> MaterializedCaptureSources(BirGraphValue node, InlineBoxRequest request)
    {
        if (node == null || node is BirLocalFunction) yield break;
        IEnumerable<BirGraphValue> fields = node switch {
            BirNewClosure closure => closure.SynthClass.OrDefault()?.Fields.OrEmpty(),
            BirNewSam sam => sam.SynthClass.OrDefault()?.Fields.OrEmpty(),
            BirNewSuspendLambda suspend => suspend.Captures.OrEmpty(),
            _ => null,
        };
        var values = CaptureValues(node);
        if (fields != null && values != null)
            foreach (var (field, value) in fields.Zip(values))
                if (field.LocalFieldDefinition is { } slot && request.CaptureSlots.Contains(slot)
                    && value is BirLocal { Binding.HasValue: true } local)
                    yield return local.Binding.Value;
        var children = new List<BirGraphValue>(); VisitCaptureOperands(node, slot => children.Add(slot.Value));
        foreach (var child in children) foreach (var source in MaterializedCaptureSources(child, request)) yield return source;
    }

    static string BoxUnsafeReason(BirGraphValue body, BirLocalBinding binding, TypeNode cell, TypeNode element)
    {
        var declarations = 0; string reason = null;
        void Walk(BirGraphValue node)
        {
            if (node == null || reason != null || node is BirLocalFunction) return;
            if (node is BirVariable local && local.Binding.OrDefault() == binding)
            {
                declarations++;
                if (!TypeNodeDataEquality.Equal(local.Type.OrDefault(), element))
                    reason = "the selected local has a different element type";
            }
            IEnumerable<(IBirExpression Operand, TypeNode Type)> inputs = node switch {
                BirInlineLambda lambda => lambda.Captures.OrEmpty().Select(value => (value.Value.Value, value.Type.OrDefault())),
                BirNewSuspendLambda suspend => suspend.Captures.OrEmpty().Select((descriptor, index) =>
                    (suspend.CapValues.Value[index], descriptor.Type.OrDefault())),
                _ => Array.Empty<(IBirExpression, TypeNode)>(),
            };
            foreach (var (operand, type) in inputs)
                if (operand is BirLocal source && source.Binding.OrDefault() == binding && type != null
                    && !TypeNodeDataEquality.Equal(type, cell))
                    reason = "a second closure/suspend-lambda captures it (would receive the ref-cell where the plain value is expected)";
            VisitCaptureOperands(node, slot => Walk(slot.Value));
        }
        Walk(body);
        return reason ?? (declarations > 1 ? "the selected binding is declared more than once" : null);
    }

    BirGraphValue BoxVarInBody(BirGraphValue node, BirLocalBinding binding, TypeNode cell, TypeNode element,
        LocalFieldDefinitions.SharedCellStorage storage)
    {
        if (node == null || node is BirLocalFunction) return node;
        bool IsRead(IBirExpression expression) => expression is BirLocal readLocal && readLocal.Binding.OrDefault() == binding;
        BirFieldGet Read() => storage.Select(new BirFieldGet {
            OwnerType = cell, Recv = OptionalField<IBirExpression>.Of(new BirLocal { Binding = binding }), Name = "v",
            Sty = OptionalField<TypeNode>.Of(element),
        });
        if (node is BirLocal local && local.Binding.OrDefault() == binding) return Read();
        if (node is BirSetLocal write && write.Binding.OrDefault() == binding)
            return storage.Select(new BirSetField {
                OwnerType = cell, Recv = OptionalField<IBirExpression>.Of(new BirLocal { Binding = binding }), Name = "v",
                Value = write.Value.HasValue ? OptionalField<IBirExpression>.Of((IBirExpression)BoxVarInBody(
                    (BirGraphValue)write.Value.Value, binding, cell, element, storage)) : write.Value,
            });
        if (node is BirVariable variable && variable.Binding.OrDefault() == binding)
        {
            var argument = Copy(variable.Init.OrDefault()) ?? new BirDefaultValue { Type = element };
            argument = (IBirExpression)BoxVarInBody((BirGraphValue)argument, binding, cell, element, storage);
            variable.Type = cell;
            variable.SourceLocal = default;
            variable.Init = OptionalField<IBirExpression>.Of(new BirNew { Type = cell, ArgTypes = new[] { element }, Args = new[] { argument },
                ConstructorDeclarationId = storage.Constructor });
            return variable;
        }
        if (node is BirNewClosure or BirNewSam or BirNewSuspendLambda)
        {
            var values = CaptureValues(node) ?? Array.Empty<IBirExpression>();
            for (var index = 0; index < values.Length; index++)
                if (!IsRead(values[index])) values[index] = (IBirExpression)BoxVarInBody((BirGraphValue)values[index], binding, cell, element, storage);
            return node;
        }
        if (node is BirCallLocal call && boxedLocalCallArguments.TryGetValue(call, out var slots))
        {
            var arguments = call.Args.OrEmpty();
            for (var index = 0; index < arguments.Length; index++)
                if (!(slots.Contains(index) && IsRead(arguments[index])))
                    arguments[index] = (IBirExpression)BoxVarInBody((BirGraphValue)arguments[index], binding, cell, element, storage);
            // A callLocal has no other executable child channel.
            return call;
        }
        VisitCaptureOperands(node, slot => slot.Replace(BoxVarInBody(slot.Value, binding, cell, element, storage)));
        return node;
    }

    static TypeNode InstantiateBoxType(TypeNode type, TypeNode[] arguments)
    {
        var holder = (BirParameter)TypedExecutableFrames.Substitute(new BirParameter { Type = type }, arguments, arguments.Length);
        return holder.Type.OrDefault();
    }
}
