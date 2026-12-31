using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ErasedElementValues
{
    internal static void ClearRetainedVariables(BirGraphValue node)
    {
        if (node is IBirExecutablePayload) return;
        if (node.ErasedValueVariableFact.IsPresent) node.ErasedValueVariableFact = default;
        node.VisitChildren(ClearRetainedVariables);
    }

    sealed class SourceSlot(BirGraphValue declaration, BirLocalBinding binding, TypeNode type)
    {
        internal readonly BirGraphValue Declaration = declaration;
        internal readonly BirLocalBinding Binding = binding;
        internal readonly TypeNode Type = type;
    }

    readonly record struct SourceFieldSlot(IBirTypeDeclaration Owner, TypeNode.Tv Variable);

    static Dictionary<FieldDefinitionIdentity, SourceFieldSlot> ErasedFieldSlots(IEnumerable<IBirTypeDeclaration> owners)
    {
        var fields = new Dictionary<FieldDefinitionIdentity, SourceFieldSlot>();
        foreach (var owner in owners)
            foreach (var field in owner.Fields.OrEmpty())
                if (field.LocalFieldDefinition is { } selected && IsObject(field.Type.OrDefault())
                    && field.KotlinType.OrDefault() is TypeNode.Tv variable)
                    fields.Add(selected, new(owner, variable));
        return fields;
    }

    // This is the early scalar/capture-storage mode, not the later array and
    // iterator element pass. Its local type/frame overlay is one file's current
    // declarations, matching the lifetime of the original early caller.
    internal static void ApplyScalarCalls(BirFileDeclaration file, ReferenceMetadataIndex references,
        GenericRepresentationPolicy policy, Func<BirGraphValue, TypeNode.Tv> scalarResults)
    {
        var interfaces = new Dictionary<string, bool>(StringComparer.Ordinal);
        var frames = new SpellingOverlay<NullableRepresentationFrame>(references?.Vocabulary.NullableFrames);
        foreach (var type in file.Types.OrEmpty())
        {
            if (!type.Name.HasValue) continue;
            interfaces[type.Name.Value] = type.Kind.OrDefault() == "interface";
            if (NullableRepresentationViews.TypeFacts((BirGraphValue)type)?.NullableFrame is { } frame)
                frames[type.Name.Value] = frame;
        }
        bool IsInterface(TypeNode type) => type is TypeNode.Fqn named
            && (interfaces.TryGetLocalOwner(named, out var local) ? local : references?.IsInterfaceType(named) == true);
        var fields = ErasedFieldSlots(file.Types.OrEmpty());
        foreach (var method in file.Methods.OrEmpty())
            ProjectSource(method, null, IsInterface, frames, policy, scalarResults, fields: fields);
        foreach (var type in file.Types.OrEmpty())
        {
            foreach (var method in type.Methods.OrEmpty())
                ProjectSource(method, type, IsInterface, frames, policy, scalarResults, fields: fields);
            foreach (var constructor in type.Ctors.OrEmpty())
                ProjectSource(constructor, type, IsInterface, frames, policy, scalarResults, fields: fields);
        }
    }

    // Array/iterator value flow runs once over the current complete module,
    // unlike the earlier file-local scalar/capture-storage capability.
    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> files, ReferenceMetadataIndex references,
        GenericRepresentationPolicy policy = null)
    {
        var interfaces = new Dictionary<string, bool>(StringComparer.Ordinal);
        var frames = new SpellingOverlay<NullableRepresentationFrame>(references?.Vocabulary.NullableFrames);
        foreach (var type in files.SelectMany(file => file.Types.OrEmpty()))
        {
            if (!type.Name.HasValue) continue;
            interfaces[type.Name.Value] = type.Kind.OrDefault() == "interface";
            if (NullableRepresentationViews.TypeFacts((BirGraphValue)type)?.NullableFrame is { } frame)
                frames[type.Name.Value] = frame;
        }
        bool IsInterface(TypeNode type) => type is TypeNode.Fqn named
            && (interfaces.TryGetLocalOwner(named, out var local) ? local : references?.IsInterfaceType(named) == true);
        var iterators = new KotlinIteratorValueBinding(references);
        var fields = ErasedFieldSlots(files.SelectMany(file => file.Types.OrEmpty()));
        foreach (var file in files)
        {
            foreach (var method in file.Methods.OrEmpty())
                ProjectSource(method, null, IsInterface, frames, policy, null, iterators, fields: fields);
            foreach (var owner in file.Types.OrEmpty())
            {
                foreach (var method in owner.Methods.OrEmpty())
                    ProjectSource(method, owner, IsInterface, frames, policy, null, iterators, fields: fields);
                foreach (var constructor in owner.Ctors.OrEmpty())
                    ProjectSource(constructor, owner, IsInterface, frames, policy, null, iterators, fields: fields);
            }
        }
    }

    static void ProjectSource(BirGraphValue declaration, IBirTypeDeclaration owner, Func<TypeNode, bool> isInterface,
        IReadOnlyDictionary<string, NullableRepresentationFrame> frames,
        GenericRepresentationPolicy policy, Func<BirGraphValue, TypeNode.Tv> scalarResults,
        KotlinIteratorValueBinding iteratorValues = null, bool preserveOwnership = false,
        IReadOnlyDictionary<FieldDefinitionIdentity, SourceFieldSlot> fields = null)
    {
        var method = declaration as BirFunctionDeclaration;
        var constructor = declaration as BirConstructor;
        var suspend = declaration as BirNewSuspendLambda;
        var parameters = method?.Params.OrEmpty() ?? constructor?.Params.OrEmpty() ?? [];
        IEnumerable<(BirGraphValue Declaration, BirLocalBinding Binding, TypeNode Type, TypeNode KotlinType)> Parameters()
        {
            foreach (var parameter in parameters)
                yield return (parameter, parameter.Binding.OrDefault(), parameter.Type.OrDefault(), parameter.KotlinType.OrDefault());
            if (suspend != null)
            {
                foreach (var parameter in suspend.Params.OrEmpty())
                    yield return (parameter, parameter.Binding.OrDefault(), parameter.Type.OrDefault(), parameter.KotlinType.OrDefault());
                foreach (var capture in suspend.Captures.OrEmpty())
                    yield return (capture, capture.Binding.OrDefault(), capture.Type.OrDefault(), capture.KotlinType.OrDefault());
            }
        }
        var methodFrame = method?.NullableRepresentationFrame.OrDefault();
        var ownerFacts = owner == null ? null : NullableRepresentationViews.TypeFacts((BirGraphValue)owner);
        var methodBounds = new BoundDeclaration(methodFrame,
            (method?.TypeParams.OrEmpty() ?? suspend?.TypeParams.OrEmpty() ?? [])
                .Select(parameter => parameter.Constraints.OrEmpty()).ToArray(),
            method?.MethodTypeParameterBoundsPre.OrDefault()?.Bounds);
        var ownerBounds = new BoundDeclaration(ownerFacts?.NullableFrame,
            (owner != null ? TypeParameterFrame.Declarations(owner) : suspend?.TypeParams.OrEmpty() ?? [])
                .Select(parameter => parameter.Constraints.OrEmpty()).ToArray(), ownerFacts?.Bounds);
        IEnumerable<BirGraphValue> Executable() => constructor != null
            ? constructor.PreStmts.OrEmpty().Cast<BirGraphValue>()
                .Concat((constructor.ThisArgs.OrDefault() ?? constructor.BaseArgs.OrEmpty()).Cast<BirGraphValue>())
                .Concat(constructor.Body.OrEmpty().Cast<BirGraphValue>())
            : (method?.Body.OrEmpty() ?? suspend.Body.OrEmpty()).Cast<BirGraphValue>();

        var hasBody = method?.Body.HasValue ?? constructor?.Body.HasValue ?? false;
        if (hasBody)
        {
            var original = constructor != null ? constructor.PreStmts.OrEmpty() : method.Body.Value;
            var prologue = original.ToList();
            TypedPhysicalValueCoercion.AllocateNativeLocals(Executable(), parameters, prologue, genericParametersOnly: true);
            if (prologue.Count != original.Length)
            {
                if (constructor != null) constructor.PreStmts = prologue.ToArray();
                else method.Body = prologue.ToArray();
            }
        }
        var executable = Executable().ToArray();
        if (executable.Length == 0) return;
        var reads = new Dictionary<BirGraphValue, TypeNode.Tv>(ReferenceEqualityComparer.Instance);
        var scalarReads = new HashSet<BirGraphValue>(ReferenceEqualityComparer.Instance);
        var iteratorReads = new Dictionary<BirGraphValue, KotlinIteratorValueBinding.Direction>(ReferenceEqualityComparer.Instance);
        var replacements = new Dictionary<BirGraphValue, BirGraphValue>(ReferenceEqualityComparer.Instance);
        var captures = new List<BirGraphValue>();
        var uses = new Dictionary<BirGraphValue, SourceSlot>(ReferenceEqualityComparer.Instance);
        var addressed = new HashSet<SourceSlot>(ReferenceEqualityComparer.Instance);
        var slots = new List<SourceSlot>();
        var valueResults = new HashSet<BirGraphValue>(ReferenceEqualityComparer.Instance);
        var bindings = new Dictionary<BirLocalBinding, SourceSlot>();
        var parameterOrigins = new Dictionary<SourceSlot, TypeNode.Tv>(ReferenceEqualityComparer.Instance);
        var borrowedOrigins = new Dictionary<SourceSlot, TypeNode.Tv>(ReferenceEqualityComparer.Instance);
        var loopSlots = new Dictionary<BirForArray, SourceSlot>(ReferenceEqualityComparer.Instance);
        var mapping = new NullableRepresentationTypes(ownerFacts?.NullableFrame, methodFrame, frames, policy: policy);
        TypeNode.Tv SourceVariable(TypeNode source) => source is TypeNode.Tv variable ? Variable(mapping.Slot(variable)) : null;
        fields ??= ErasedFieldSlots(owner == null ? [] : [owner]);
        TypeNode.Tv FieldVariable(BirFieldGet read)
        {
            if (read.LocalFieldDefinition is not { } identity || !fields.TryGetValue(identity, out var selected)) return null;
            // The use-site stamp of other.field is already in the caller's frame.
            // Only a self read on the selected declaring owner can use its open
            // slot directly (e.g. a generated capture already stamped object).
            var result = read.Sty.OrDefault() ?? read.Ret.OrDefault();
            return Variable(result) ?? ((result == null || IsObject(result))
                && read.Recv.OrDefault() is BirThis && ReferenceEquals(selected.Owner, owner)
                    ? SourceVariable(selected.Variable) : null);
        }
        foreach (var parameter in Parameters())
            if (parameter.Binding != null)
            {
                var slot = new SourceSlot(parameter.Declaration, parameter.Binding, parameter.Type);
                bindings[slot.Binding] = slot;
                if (slot.Type is not TypeNode.Tv && SourceVariable(parameter.KotlinType) is { } variable)
                {
                    if (slot.Type is TypeNode.ByRef reference)
                    {
                        if (IsObject(reference.Of)) borrowedOrigins[slot] = variable;
                    }
                    else parameterOrigins[slot] = variable;
                }
            }

        void BindSequence(IEnumerable<IBirStatement> statements, Dictionary<BirLocalBinding, SourceSlot> scope)
        {
            var block = new Dictionary<BirLocalBinding, SourceSlot>(scope);
            foreach (var statement in statements) Bind((BirGraphValue)statement, block);
        }
        TypeNode.Tv Element(IBirExpression array, Dictionary<BirLocalBinding, SourceSlot> scope) =>
            Variable(ArrayConstructionLowering.ArrayElementOf(BirGraphStaticType.Surface(array,
                scope.ToDictionary(pair => pair.Key, pair => pair.Value.Type))));
        void Bind(BirGraphValue node, Dictionary<BirLocalBinding, SourceSlot> scope, bool location = false, bool exactLocation = true)
        {
            if (node == null || node is IBirExecutablePayload || SourceNestedDeclaration(node)) return;
            if (node is BirNewClosure or BirNewSam or BirNewSuspendLambda) captures.Add(node);
            var usedBinding = node switch { BirLocal local => local.Binding.OrDefault(), BirSetLocal set => set.Binding.OrDefault(), _ => null };
            if (usedBinding != null && scope.TryGetValue(usedBinding, out var used))
            {
                uses[node] = used;
                if (location && exactLocation) addressed.Add(used);
            }
            if (!location && scalarResults?.Invoke(node) is { } scalarResult)
            {
                reads[node] = scalarResult;
                scalarReads.Add(node);
            }
            // Both delegate and vector invocations return object. The
            // restoration marks that result, independently of its call opcode.
            if (!location && node is BirCast restoration && restoration.FunctionValueRestoration.OrDefault()
                && restoration.Type.OrDefault() is TypeNode.Tv functionResult
                && restoration.E.OrDefault() is BirDelegateInvoke or BirCallInstance)
                reads[node] = functionResult;
            if (iteratorValues != null && !location && node is BirArrayGet arrayRead
                && Element(arrayRead.Array.OrDefault(), scope) is { } arrayElement)
                reads[node] = arrayElement;
            if (!location && node is BirByRefLoad { Ptr.Value: BirLocal { Binding.HasValue: true } pointer }
                && scope.TryGetValue(pointer.Binding.Value, out var borrowed)
                && borrowedOrigins.TryGetValue(borrowed, out var borrowedVariable))
                reads[node] = borrowedVariable;
            if (!location && node is BirFieldGet fieldRead && FieldVariable(fieldRead) is { } fieldVariable)
                reads[node] = fieldVariable;
            if (!location && iteratorValues?.Select(node) is { } iteratorRead)
            {
                reads[node] = iteratorRead.Element;
                iteratorReads[node] = iteratorRead.Direction;
            }
            if (!location && node is BirConditional or BirValueBlock) valueResults.Add(node);
            if (node is BirValueBlock valueBlock)
            {
                var inner = new Dictionary<BirLocalBinding, SourceSlot>(scope);
                foreach (var statement in valueBlock.Stmts.OrEmpty()) Bind((BirGraphValue)statement, inner);
                Bind(valueBlock.Result.OrDefault() as BirGraphValue, inner, location, exactLocation);
                return;
            }
            if (node is BirForArray { Binding.HasValue: true } loop)
            {
                Bind(loop.Array.OrDefault() as BirGraphValue, scope);
                var slot = new SourceSlot(loop, loop.Binding.Value, loop.Elem.OrDefault());
                if (iteratorValues != null && Element(loop.Array.OrDefault(), scope) is { } element)
                {
                    slot = new SourceSlot(loop, loop.Binding.Value, element);
                    loopSlots[loop] = slot;
                }
                var inner = new Dictionary<BirLocalBinding, SourceSlot>(scope) { [loop.Binding.Value] = slot };
                BindSequence(loop.Body.OrEmpty(), inner);
                return;
            }
            var callParameters = SourceAddressParameters(node);
            var argument = 0;
            node.VisitSourceChildren((field, _, child) => {
                if (SourceSkip(field, node)) return;
                var reference = field == "args" && callParameters != null && argument < callParameters.Length
                    ? SignatureValueTypes.Of(callParameters[argument]) as TypeNode.ByRef : null;
                if (field == "args") argument++;
                var addressOperand = node is BirByRefOf && field == "inner";
                var pointerOperand = node is BirByRefLoad or BirByRefStore && field == "ptr";
                Bind(child.Value, scope, reference != null || addressOperand || pointerOperand,
                    reference != null ? !IsObject(reference.Of) : addressOperand ? exactLocation : !pointerOperand);
            }, region => {
                if (node is BirNewClosure or BirNewSam or BirNewSuspendLambda) return;
                BindSequence(region.Statements, scope);
                if (region.Result is { } result) Bind(result.Value, scope);
            });
            if (node is BirVariable { Binding.HasValue: true } variable)
            {
                var slot = new SourceSlot(variable, variable.Binding.Value, variable.Type.OrDefault());
                slots.Add(slot);
                scope[slot.Binding] = slot;
            }
        }
        foreach (var statement in executable) Bind(statement, bindings);
        if (reads.Count == 0 && loopSlots.Count == 0 && parameterOrigins.Count == 0) return;

        var origins = new Dictionary<SourceSlot, TypeNode.Tv>(parameterOrigins, ReferenceEqualityComparer.Instance);
        foreach (var slot in loopSlots.Values) origins[slot] = (TypeNode.Tv)slot.Type;
        TypeNode.Tv Origin(BirGraphValue node)
        {
            if (node == null) return null;
            if (reads.TryGetValue(node, out var read)) return read;
            if (node is BirLocal && uses.TryGetValue(node, out var slot)) return origins.GetValueOrDefault(slot);
            if (node is BirCast { ReifiedTypeOperand.HasValue: true, ReifiedTypeOperand.Value: false, Type.HasValue: true } cast
                && cast.Type.Value is TypeNode.Tv target && Origin(cast.E.OrDefault() as BirGraphValue) == target) return target;
            if (node is BirValueBlock block) return Origin(block.Result.OrDefault() as BirGraphValue);
            if (node is BirConditional conditional) return Origin(conditional.Then.OrDefault() as BirGraphValue)
                ?? Origin(conditional.Else.OrDefault() as BirGraphValue);
            return null;
        }
        bool Record(SourceSlot slot, BirGraphValue value)
        {
            if (addressed.Contains(slot) || origins.ContainsKey(slot) || Origin(value) is not { } source) return false;
            if (slot.Type is TypeNode.Tv variable) origins[slot] = variable;
            else if (IsObject(slot.Type)) origins[slot] = source;
            else return false;
            return true;
        }
        bool changed;
        do
        {
            changed = false;
            foreach (var slot in slots) changed |= Record(slot, ((BirVariable)slot.Declaration).Init.OrDefault() as BirGraphValue);
            foreach (var (use, slot) in uses)
                if (use is BirSetLocal set) changed |= Record(slot, set.Value.OrDefault() as BirGraphValue);
        } while (changed);

        var casts = new Dictionary<BirCast, TypeNode>(ReferenceEqualityComparer.Instance);
        var constrained = new HashSet<BirConstrainedCall>(ReferenceEqualityComparer.Instance);
        var erasedResults = new HashSet<BirGraphValue>(ReferenceEqualityComparer.Instance);
        TypeNode.Tv LogicalVariable(BirGraphValue value)
        {
            TypeNode.Tv variable;
            if (value is BirLocal && uses.TryGetValue(value, out var slot))
                variable = slot.Type as TypeNode.Tv ?? parameterOrigins.GetValueOrDefault(slot);
            else variable = reads.GetValueOrDefault(value) ?? Variable(SourceValueType(value));
            if (variable == null) return null;
            var frame = variable.Scope == "method" ? methodFrame : ownerFacts?.NullableFrame;
            return frame == null ? variable : frame.Variable(new TypeNode.Tv(variable.Scope,
                frame.PhysicalSlot(variable.I).SourceIndex), NullableRepresentationFrame.Role.Ordinary);
        }
        void Plan(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload || SourceNestedDeclaration(node)) return;
            // The late capture-only repair never introduced new origin stamps.
            // Existing stamps remain owned by their early flow pass.
            if (!preserveOwnership && Origin(node) != null && LogicalVariable(node) is { } sourceVariable)
                node.ErasedValueVariableFact = sourceVariable;
            if (node is BirCast { ReifiedTypeOperand.HasValue: true, ReifiedTypeOperand.Value: false, Type.HasValue: true } cast
                && cast.Type.Value is TypeNode.Tv target && Origin(cast.E.OrDefault() as BirGraphValue) == target)
                casts[cast] = ErasedBound(target, methodBounds, ownerBounds, isInterface, frames, policy);
            if (node is BirConstrainedCall call && Origin(call.Recv.OrDefault() as BirGraphValue) != null) constrained.Add(call);
            if (valueResults.Contains(node) && Origin(node) != null)
            {
                var variableResult = false;
                node.VisitOwnTypeFields((field, type) => { if (field is "type" or "sty" && type is TypeNode.Tv) variableResult = true; });
                if (variableResult) erasedResults.Add(node);
            }
            node.VisitOwnChildSlots((field, _, child) => { if (!SourceSkip(field, node)) Plan(child.Value); });
        }
        foreach (var statement in executable) Plan(statement);
        foreach (var (read, _) in reads)
        {
            if (iteratorReads.TryGetValue(read, out var iteratorDirection))
            {
                replacements[read] = iteratorValues.Bind((BirCallInstance)read, iteratorDirection);
                continue;
            }
            switch (read)
            {
                case BirCallStatic call when scalarReads.Contains(read):
                    call.Ret = ObjectType; if (call.DynRet.HasValue) call.DynRet = ObjectType; call.Sty = ObjectType; break;
                case BirCallInstance call when scalarReads.Contains(read):
                    call.Ret = ObjectType; if (call.DynRet.HasValue) call.DynRet = ObjectType; call.Sty = ObjectType; break;
                case BirFieldGet field:
                    if (field.Ret.OrDefault() is TypeNode.Tv) field.Ret = ObjectType;
                    field.Sty = ObjectType;
                    break;
                case BirArrayGet array: array.Elem = ObjectType; break;
                case BirByRefLoad load: load.Elem = ObjectType; break;
                case BirCast restoration when restoration.FunctionValueRestoration.OrDefault():
                    restoration.Type = ObjectType;
                    if (restoration.Sty.HasValue) restoration.Sty = ObjectType;
                    break;
                default: throw new InvalidOperationException("Unknown scalar value read occurrence");
            }
        }
        foreach (var loop in loopSlots.Keys) loop.Elem = ObjectType;
        foreach (var result in erasedResults)
            switch (result)
            {
                case BirValueBlock block:
                    if (block.Type.OrDefault() is TypeNode.Tv) block.Type = ObjectType;
                    if (block.Sty.HasValue) block.Sty = ObjectType;
                    break;
                case BirConditional conditional:
                    if (conditional.Type.OrDefault() is TypeNode.Tv) conditional.Type = ObjectType;
                    break;
            }
        foreach (var slot in origins.Keys)
            if (slot.Type is TypeNode.Tv && slot.Declaration is BirVariable variable) variable.Type = ObjectType;
        foreach (var (use, slot) in uses)
            if (use is BirLocal local && origins.ContainsKey(slot)) local.Sty = ObjectType;
        foreach (var closure in captures)
            closure.VisitOwnChildSlots((field, _, slot) => {
                if (field != (closure is BirNewSuspendLambda ? "capValues" : "captures") || Origin(slot.Value) == null) return;
                var operand = ReplaceValues(slot.Value, lowerConstraints: false);
                slot.Replace(new BirCast { Type = ObjectType,
                    E = OptionalField<IBirExpression>.Of((IBirExpression)(preserveOwnership ? operand : operand.DeepClone())) });
            });
        foreach (var (cast, bound) in casts)
        {
            var target = IsObject(bound) ? ObjectType : new TypeNode.Nullable(bound);
            cast.Type = target;
            if (cast.Sty.HasValue) cast.Sty = target;
        }
        BirGraphValue ReplaceValues(BirGraphValue node, bool lowerConstraints)
        {
            if (node is IBirExecutablePayload || SourceNestedDeclaration(node)) return node;
            if (replacements.TryGetValue(node, out var replacement)) node = replacement;
            node.VisitOwnChildSlots((field, _, slot) => {
                if (!SourceSkip(field, node)) slot.Replace(ReplaceValues(slot.Value, lowerConstraints));
            });
            return lowerConstraints && node is BirConstrainedCall call && constrained.Contains(call) ? SourceInstance(call, preserveOwnership) : node;
        }
        if (suspend != null)
        {
            for (var index = 0; index < suspend.Body.OrEmpty().Length; index++)
                suspend.Body.Value[index] = (IBirStatement)ReplaceValues((BirGraphValue)suspend.Body.Value[index], lowerConstraints: true);
            return;
        }
        declaration.VisitOwnChildSlots((field, _, slot) => {
            if (!SourceSkip(field, declaration)) slot.Replace(ReplaceValues(slot.Value, lowerConstraints: true));
        });
    }

    static bool SourceNestedDeclaration(BirGraphValue node) => node switch {
        BirFunctionDeclaration method => method.Params.HasValue && method.Body.HasValue,
        BirConstructor constructor => constructor.Params.HasValue && constructor.Body.HasValue,
        BirClosureDefinition closure => closure.Params.HasValue && closure.Body.HasValue,
        _ => false,
    };
    static bool SourceSkip(string field, BirGraphValue parent) =>
        field is "attrs" or "overrides" or DeclarationIdentityBinding.SemanticSignatureKey
        || field == "body" && parent is BirNewClosure or BirNewSam or BirNewSuspendLambda;

    static TypeNode SourceValueType(BirGraphValue node)
    {
        TypeNode stamp = null, type = null, result = null;
        node.VisitOwnTypeFields((field, value) => {
            if (field == "sty") stamp = value;
            if (field == "type") type = value;
            if (field == "ret") result = value;
        });
        return stamp ?? type ?? result;
    }

    // Location exclusion reads the selected raw parameter vector. Unlike native
    // allocation, it does not close a callee's variables into the caller frame.
    internal static TypeNode[] SourceAddressParameters(BirGraphValue node)
    {
        var member = ForeignDeclarationFacts.Read(node)?.MemberRef;
        if (member?.ParameterTypes.OrDefault() is { } parameters) return parameters;
        return node switch {
            BirCallStatic call => call.ResolvedMemberParams.OrDefault() ?? call.Sig.OrDefault() ?? call.ShapeTypes.OrDefault() ?? call.ArgTypes.OrDefault(),
            BirCallInstance call => call.ResolvedMemberParams.OrDefault() ?? call.Sig.OrDefault() ?? call.ShapeTypes.OrDefault() ?? call.ArgTypes.OrDefault(),
            BirConstrainedCall call => call.ResolvedMemberParams.OrDefault() ?? call.Sig.OrDefault() ?? call.ArgTypes.OrDefault(),
            BirCallLocal call => call.Sig.OrDefault(),
            BirNativeStatic call => call.ResolvedMemberParams.OrDefault() ?? call.Sig.OrDefault() ?? call.ArgTypes.OrDefault(),
            BirNativeInstance call => call.ResolvedMemberParams.OrDefault() ?? call.Sig.OrDefault() ?? call.ArgTypes.OrDefault(),
            BirGenericStatic call => call.ResolvedMemberParams.OrDefault(),
            BirGenericInstance call => call.ResolvedMemberParams.OrDefault(),
            BirNew call => call.ResolvedMemberParams.OrDefault() ?? call.ArgTypes.OrDefault(),
            BirNewClr call => call.ResolvedMemberParams.OrDefault() ?? call.ArgTypes.OrDefault(),
            _ => null,
        };
    }

    static BirCallInstance SourceInstance(BirConstrainedCall call, bool preserveOwnership)
    {
        var selected = call.Iface.OrDefault()
            ?? throw new InvalidOperationException("Erased array receiver lost its selected constraint owner");
        var receiver = new BirCast { Type = BirGraphValue.CopyType(selected),
            E = OptionalField<IBirExpression>.Of(preserveOwnership ? call.Recv.Value
                : (IBirExpression)((BirGraphValue)call.Recv.Value).DeepClone()) };
        return ConstrainedTypeParameterReceiverBinding.RestoreInstance(call, selected, receiver);
    }
}
