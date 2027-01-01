using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ReifiedNullabilityWitnessLowering
{
    sealed record SourceGeneratedTarget(BirGraphValue OwnerRecord, BirFunctionDeclaration Method, string ClosureName, string Owner, int[] Indices);
    sealed record SourceGeneratedType(IBirTypeDeclaration Type, int[] Indices);
    sealed record SourceGeneratedModule(NullableWitnessDemand.TypedFrameDemands Frames,
        IReadOnlyDictionary<string, SourceGeneratedTarget> Targets, IReadOnlySet<BirFunctionDeclaration> Retired,
        IReadOnlyDictionary<string, SourceGeneratedType> Types);
    sealed record SourceWitnessFrame(IReadOnlyDictionary<int, IBirExpression> Method,
        IReadOnlyDictionary<int, IBirExpression> Type, ReflectedDeclarationParameters.Scope Parameters = null);

    internal static void Apply(IReadOnlyList<BirFileDeclaration> files, NullableWitnessDemand demand,
        ReferenceMetadataIndex refs, ValueRepresentationLowering values,
        Action<BirFunctionDeclaration> retireSourceDeclaration, Func<TypeNode> runtimeKType, SourceHelperBinder helpers = null,
        ReflectedDeclarationParameters declarationsOfParameters = null)
    {
        var frames = demand.AnalyzeGeneratedFrames(files);
        var targets = SourceGeneratedTargets(files, frames.Targets);
        var retired = new HashSet<BirFunctionDeclaration>(targets.Values.Select(target => target.Method), ReferenceEqualityComparer.Instance);
        var generatedTypes = new Dictionary<string, SourceGeneratedType>(StringComparer.Ordinal);
        foreach (var type in files.SelectMany(file => file.Types.OrEmpty()))
            if (type.Generated.OrDefault() && type.Name.HasValue
                && frames.Types.TryGetValue(type.Name.Value, out var indices) && indices.Length != 0
                && !generatedTypes.TryAdd(type.Name.Value, new(type, indices)))
                throw new InvalidOperationException($"bir2cir: ambiguous nullable-sensitive generated type '{type.Name.Value}'");
        var plan = new SourceGeneratedModule(frames, targets, retired, generatedTypes);

        // Consumers in every file read the prepared declaration before its owner detaches it.
        for (var index = 0; index < files.Count; index++)
            ApplyFile(files[index], index, plan, demand, refs, values, runtimeKType, helpers, declarationsOfParameters);

        foreach (var group in targets.Values.GroupBy<SourceGeneratedTarget, BirGraphValue>(target => target.OwnerRecord, ReferenceEqualityComparer.Instance))
        {
            var retained = NullableWitnessDemand.TypedMethods(group.Key).Where(method => !retired.Contains(method)).ToArray();
            foreach (var target in group) retireSourceDeclaration?.Invoke(target.Method);
            if (group.Key is BirFileDeclaration file) file.Methods = retained;
            else ((IBirTypeDeclaration)group.Key).Methods = retained;
        }
        foreach (var file in files)
            file.Visit(node => {
                if (SelectedLocalStaticCallable.Id(node) is { } id && targets.ContainsKey(id))
                    throw new InvalidOperationException($"bir2cir: nullable-sensitive generated declaration '{id}' survives outside its delegate construction");
                if (node is BirTypeParameter parameter) parameter.Reified = default;
            });
    }

    static void ApplyFile(BirFileDeclaration file, int fileIndex, SourceGeneratedModule plan, NullableWitnessDemand demand,
        ReferenceMetadataIndex refs, ValueRepresentationLowering values, Func<TypeNode> runtimeKType, SourceHelperBinder helpers,
        ReflectedDeclarationParameters declarationsOfParameters)
    {
        var frames = plan.Frames;
        TypeNode witnessType = null;
        TypeNode WitnessType() => witnessType ??= KotlinRuntimeTypeWitness.StorageType(refs);
        void Owner(BirGraphValue owner)
        {
            var type = owner as IBirTypeDeclaration;
            var scope = new ReflectedDeclarationParameters.Scope(null, null, declarationsOfParameters?.Type(type?.Name.OrDefault()),
                type == null ? null : NullableRepresentationViews.TypeFacts(owner)?.NullableFrame, declarationsOfParameters);
            var captured = type?.Name.HasValue == true
                && plan.Types.TryGetValue(type.Name.Value, out var generated)
                && ReferenceEquals(type, generated.Type) ? MaterializeSourceType(type, generated.Indices, WitnessType()) : null;
            var typeWitnesses = captured?.Fields;
            var methods = owner is BirFileDeclaration source ? source.Methods : type.Methods;
            foreach (var method in methods.OrEmpty())
                if (!plan.Retired.Contains(method)) Method(method, typeWitnesses, scope);
            // In particular, a constructor can use the type evidence while evaluating its delegation arguments.
            // It owns the corresponding parameters even before a delegating constructor has installed the fields.
            if (type != null)
                foreach (var ctor in type.Ctors.OrEmpty())
                    Walk(ctor, new(null, captured?.ConstructorArguments[ctor], scope));
            foreach (var field in owner is BirFileDeclaration fieldsFile ? fieldsFile.Fields.OrEmpty() : type.Fields.OrEmpty())
                Walk(field, new(null, typeWitnesses, scope));
            if (type != null)
                foreach (var property in type.Properties.OrEmpty()) Walk(property, new(null, typeWitnesses, scope));
        }

        void Method(BirFunctionDeclaration method, IReadOnlyDictionary<int, IBirExpression> typeWitnesses, ReflectedDeclarationParameters.Scope scope)
        {
            var semantic = method.TypeParams.OrEmpty().Select((parameter, index) => (parameter, index))
                .Where(entry => entry.parameter.Reified.OrDefault()).Select(entry => entry.index).ToArray();
            var identity = demand.BinderOf(method.DeclarationId.OrDefault());
            if (semantic.Length != 0 && identity != null) method.SemanticReifiedIndices = semantic;
            var indices = identity != null && demand.LocalDeclarations.TryGetValue(identity, out var required)
                ? required : Array.Empty<int>();
            Dictionary<int, IBirExpression> witnesses = null;
            if (indices.Length != 0)
            {
                var parameters = method.Params.OrEmpty().ToList();
                var used = parameters.Select(parameter => parameter.Name.OrDefault()).Where(name => name != null)
                    .ToHashSet(StringComparer.Ordinal);
                witnesses = new();
                var frame = method.NullableRepresentationFrame.OrDefault();
                foreach (var index in indices)
                {
                    var name = SourceWitnessName(index, used);
                    var witness = new BirParameter { Name = name, Type = BirGraphValue.CopyType(WitnessType()) };
                    parameters.Add(witness);
                    var value = new BirLocal { Binding = witness.Binding };
                    if (frame == null) witnesses[index] = value;
                    else for (var physical = 0; physical < frame.PhysicalArity; physical++)
                    {
                        var slot = frame.PhysicalSlot(physical);
                        if (slot.SourceIndex != index) continue;
                        witnesses[physical] = slot.Representation is NullableRepresentationFrame.Role.Nullable
                            or NullableRepresentationFrame.Role.NullableStorage or NullableRepresentationFrame.Role.NullableElement
                            ? KotlinRuntimeTypeWitness.NullableValue(value, refs,
                                demand.Reflected?.Indices(identity).Contains(index) == true ? helpers : null) : SourceCopy(value);
                    }
                }
                method.Params = parameters.ToArray();
                method.NullableWitnessIndices = indices.ToArray();
                if (demand.Reflected?.Indices(identity) is { Length: > 0 } reflection)
                    method.ReflectedWitnessIndices = reflection;
            }
            // A static extension wrapper binds its own CLR arguments. Keep
            // the selected forwarding call visible to native proof propagation.
            if (method.ExtensionWrapper.OrDefault() && semantic.Length != 0)
                witnesses = semantic.ToDictionary(index => index, index => KotlinRuntimeTypeWitness.ClrArgument(
                    new TypeNode.Tv("method", index), refs, runtimeKType()));
            Body(method.Body, new(witnesses, typeWitnesses, scope with {
                Method = declarationsOfParameters?.Method(identity), MethodFrame = method.NullableRepresentationFrame.OrDefault() }));
        }

        void Body(OptionalField<IBirStatement[]> statements, SourceWitnessFrame witnesses)
        {
            if (!statements.HasValue) return;
            for (var index = 0; index < statements.Value.Length; index++)
                statements.Value[index] = (IBirStatement)Walk((BirGraphValue)statements.Value[index], witnesses);
        }

        BirGraphValue Walk(BirGraphValue node, SourceWitnessFrame witnesses)
        {
            if (node == null || node is IBirExecutablePayload) return node;
            IBirExpression LowerShape(IBirExpression shape) => (IBirExpression)Walk((BirGraphValue)shape, witnesses);
            if (node is BirReflectedType operation)
                return (BirGraphValue)Reflect(operation.Operand.Value, witnesses, values, refs, helpers,
                    ReflectedKotlinType.Projections(operation, helpers, LowerShape));
            if (node is BirReflectedParameter parameter)
                return (BirGraphValue)ReflectedKotlinType.Declared(parameter, helpers, LowerShape);
            Func<int, TypeNode, IBirExpression> Capture(int[] reflected) =>
                (index, argument) => SourceWitnessFor(argument, witnesses, values, refs, reflected?.Contains(index) == true ? helpers : null);
            int[] ReflectedFrame(BirGraphValue body, TypeNode[] args, bool dense = false) =>
                demand.Reflected?.MaterializedFrameIndices(body, args, frames.Reflected, dense);
            if (node is BirNewClosure { SynthClass.HasValue: true, TypeArgs.HasValue: true } closure
                && demand.MaterializedFrameIndices(closure.SynthClass.Value, closure.TypeArgs.Value, frames) is { Length: > 0 } closureIndices)
            {
                MaterializeSourceClosure(closure, closureIndices, witnesses, WitnessType(), Capture(ReflectedFrame(closure.SynthClass.Value, closure.TypeArgs.Value)), Walk);
                return node;
            }
            if (node is BirNewSam { SynthClass.HasValue: true, TypeArgs.HasValue: true } sam
                && demand.MaterializedFrameIndices(sam.SynthClass.Value, sam.TypeArgs.Value, frames) is { Length: > 0 } samIndices)
            {
                MaterializeSourceSam(sam, samIndices, witnesses, WitnessType(), Capture(ReflectedFrame(sam.SynthClass.Value, sam.TypeArgs.Value)), Walk);
                return node;
            }
            if (node is BirNewSuspendLambda suspend)
            {
                var dense = suspend.TypeFrame.OrDefault() == "dense";
                if (dense || suspend.TypeArgs.HasValue)
                {
                    var arguments = dense ? suspend.TypeArgs.OrEmpty() : suspend._suspendDeclarationTypeArgs.OrDefault() ?? suspend.TypeArgs.Value;
                    var body = new BirBlock { Body = suspend.Body.OrEmpty() };
                    var indices = demand.MaterializedFrameIndices(body, arguments, frames, dense);
                    if (dense || indices.Length != 0)
                    {
                        MaterializeSourceSuspend(suspend, indices, witnesses, WitnessType(), Capture(ReflectedFrame(body, arguments, dense)), Walk, dense);
                        return node;
                    }
                }
            }
            if (node is BirNewDelegate target && SelectedLocalStaticCallable.Id(target) is { } targetId
                && plan.Targets.TryGetValue(targetId, out var generated))
                // Synthesis deduplicates within a file. Separate consumer files must not emit the same TypeDef.
                return MaterializeSourceDelegate(target, generated with { ClosureName = generated.ClosureName + "$" + fileIndex },
                    WitnessType(), Capture(frames.Reflected?.Targets.GetValueOrDefault(targetId)), Walk);

            // Pending witnesses already belong to this caller frame. Never analyze or prepare their generated
            // expressions again; repeat admission is rejected by PrepareSourceWitnesses below.
            var pending = SourcePending(node).OrEmpty().Cast<BirGraphValue>().ToHashSet(ReferenceEqualityComparer.Instance);
            node.VisitChildSlots(slot => { if (!pending.Contains(slot.Value)) slot.Replace(Walk(slot.Value, witnesses)); });
            if (node is BirClassReference literal && literal.ReifiedLiteral.OrDefault()
                && KotlinTypeWitness.Variable(literal.Type.OrDefault()) is { } literalVariable)
            {
                var witness = SourceWitnessFor(literalVariable, witnesses, values, refs);
                var native = new TypeNode.Fqn("DotKt.Runtime.CompilerServices.StarProjectionType");
                var ordinary = helpers.Create(new("DotKt.Runtime.CompilerServices.ReflectionRuntimeKt", "reifiedKClass",
                    [native, new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any"))],
                    [KotlinRuntimeTypeWitness.ClassifierValue(witness, refs),
                        KotlinRuntimeTypeWitness.ReflectedValue(witness, refs)], native));
                if (refs.CompileStdlibName == null && !refs.OwnsStdlibRuntimeDeclaration(BirTypeLowering.WideFunction)) return ordinary;
                return new BirConditional { Type = new TypeNode.Fqn("kotlin.Any"),
                    Cond = OptionalField<IBirExpression>.Of(KotlinTypeWitness.HasWideFunctionArity(KotlinRuntimeTypeWitness.FlagsValue(witness, refs))),
                    Then = FunctionValueRepresentation.WideFunctionClassCall(
                        KotlinTypeWitness.WideFunctionArity(KotlinRuntimeTypeWitness.FlagsValue(witness, refs)), refs),
                    Else = ordinary,
                };
            }
            var tested = node switch {
                BirCast cast when KotlinTypeWitness.NeedsWitness(cast.Tag, cast.ReifiedTypeOperand.OrDefault()) => cast.Type.OrDefault(),
                BirIsInstance test => test.Type.OrDefault(),
                BirInstanceOrNull test when KotlinTypeWitness.NeedsWitness(test.Tag, test.ReifiedTypeOperand.OrDefault()) => test.Type.OrDefault(),
                _ => null,
            };
            if (KotlinTypeWitness.Variable(tested) != null)
            {
                var witness = SourceWitnessFor(tested, witnesses, values, refs);
                var flags = OptionalField<IBirExpression>.Of(KotlinRuntimeTypeWitness.FlagsValue(witness, refs));
                var classifier = OptionalField<IBirExpression>.Of(KotlinRuntimeTypeWitness.ClassifierValue(witness, refs));
                var predicate = OptionalField<IBirExpression>.Of(KotlinRuntimeTypeWitness.PredicateValue(witness, refs));
                switch (node)
                {
                    case BirCast cast:
                        cast.KotlinTypeWitness = flags; cast.KotlinRuntimeTypeWitness = classifier; cast.KotlinClassifierPredicate = predicate; break;
                    case BirInstanceOrNull test:
                        test.KotlinTypeWitness = flags; test.KotlinRuntimeTypeWitness = classifier; test.KotlinClassifierPredicate = predicate; break;
                    case BirIsInstance test:
                        test.KotlinTypeWitness = flags; test.KotlinRuntimeTypeWitness = classifier; test.KotlinClassifierPredicate = predicate;
                        test.NullWitness = OptionalField<IBirExpression>.Of(KotlinTypeWitness.AllowsNullValue(KotlinRuntimeTypeWitness.FlagsValue(witness, refs))); break;
                }
            }
            if (node is BirCallStatic or BirCallInstance or BirConstrainedCall && node.DeclarationIdentityFact.HasValue)
            {
                var id = demand.BinderOf(node.DeclarationIdentityFact.Value);
                var indices = demand.LocalDeclarations.TryGetValue(id, out var local) ? local : refs?.NullableWitnessTypeParameterIndices(id);
                if (indices?.Length > 0)
                {
                    if (!node.ApplicationTypeArguments.HasValue)
                        throw new InvalidOperationException($"bir2cir: nullable-sensitive call '{id}' has no type arguments");
                    PrepareSourceWitnesses(node, node.ApplicationTypeArguments.Value, indices, witnesses, values, refs, $"nullable-sensitive call '{id}'",
                        demand.Reflected?.Indices(id), helpers);
                }
            }
            if (node is BirNew { Type.Value: TypeNode.Fqn { DeclarationAssembly: null, ProducerRelative: not true } constructed }
                && plan.Types.TryGetValue(constructed.Name, out var construction))
                PrepareSourceWitnesses(node, constructed.Args ?? Array.Empty<TypeNode>(), construction.Indices, witnesses, values, refs,
                    $"generated type '{constructed.Name}'", frames.Reflected?.Types.GetValueOrDefault(constructed.Name), helpers);
            return node;
        }

        Owner(file);
        foreach (var type in file.Types.OrEmpty()) Owner((BirGraphValue)type);
    }

    static Dictionary<string, SourceGeneratedTarget> SourceGeneratedTargets(IReadOnlyList<BirFileDeclaration> files,
        IReadOnlyDictionary<string, int[]> demands)
    {
        var result = new Dictionary<string, SourceGeneratedTarget>(StringComparer.Ordinal);
        var ordinal = 0;
        void Owner(BirGraphValue owner, string name)
        {
            foreach (var method in NullableWitnessDemand.TypedMethods(owner))
                if (method.Generated.OrDefault() && method.Static.OrDefault() && method.DeclarationId.OrDefault() is { } id
                    && demands.TryGetValue(id, out var indices) && indices.Length != 0
                    && !result.TryAdd(id, new(owner, method, $"dotkt${Sanitize(name)}$NullableWitnessClosure{ordinal++}",
                        method.SemanticOwner.OrDefault() ?? name, indices)))
                    throw new InvalidOperationException($"bir2cir: duplicate nullable-sensitive generated delegate declaration '{id}'");
        }
        foreach (var file in files)
        {
            var fileClass = file.FileClass.OrDefault() ?? "file";
            Owner(file, fileClass);
            foreach (var type in file.Types.OrEmpty()) Owner((BirGraphValue)type, type.Name.OrDefault() ?? fileClass);
        }
        return result;
    }

    static string SourceWitnessName(int index, HashSet<string> used)
    {
        var name = Prefix + index;
        while (!used.Add(name)) name += "$";
        return name;
    }

    static IBirExpression SourceCopy(IBirExpression value) => (IBirExpression)((BirGraphValue)value).DeepClone();

    static IBirExpression Reflect(TypeNode type, SourceWitnessFrame witnesses, ValueRepresentationLowering values, ReferenceMetadataIndex refs,
        SourceHelperBinder helpers, IBirExpression[] projections = null) =>
        ReflectedKotlinType.Value(type, helpers, (tv, nullable) => witnesses?.Parameters?.IsDeclared(tv) == true
            ? witnesses.Parameters.Value(tv, nullable, helpers)
            : ReflectedKotlinType.MarkNullable(KotlinRuntimeTypeWitness.ReflectedValue(SourceWitnessFor(tv,
                witnesses, values, refs, tv.DefinitelyNotNull == true ? helpers : null), refs), nullable, helpers), projections: projections);

    static IBirExpression SourceWitnessFor(TypeNode type, SourceWitnessFrame witnesses, ValueRepresentationLowering values,
        ReferenceMetadataIndex refs, SourceHelperBinder reflection = null) => type switch {
        TypeNode.Nullable nullable => KotlinRuntimeTypeWitness.NullableValue(SourceWitnessFor(nullable.Of, witnesses, values, refs, reflection), refs, reflection),
        TypeNode.Oblivious oblivious => SourceWitnessFor(oblivious.Of, witnesses, values, refs, reflection),
        TypeNode.Tv { DefinitelyNotNull: true } tv => KotlinRuntimeTypeWitness.DefinitelyNotNullValue(
            SourceWitnessFor(tv with { DefinitelyNotNull = null }, witnesses, values, refs, reflection), refs, reflection),
        TypeNode.Tv tv when reflection != null && witnesses?.Parameters?.IsDeclared(tv) == true =>
            SourceDeclaredWitness(tv, witnesses, values, refs, reflection),
        TypeNode.Tv { Scope: "method" } variable when witnesses?.Method != null && witnesses.Method.TryGetValue(variable.I, out var value) => SourceCopy(value),
        TypeNode.Tv { Scope: "type" } variable when witnesses?.Type != null && witnesses.Type.TryGetValue(variable.I, out var value) => SourceCopy(value),
        TypeNode.Tv variable => throw new InvalidOperationException($"bir2cir: nullable-witness demand reached unbound {variable.Scope} type parameter {variable.I} (method {witnesses?.Parameters?.Method?.Identity}, owner {witnesses?.Parameters?.Type?.Owner}, reflected={reflection != null})"),
        _ => KotlinRuntimeTypeWitness.KnownValue(type, values, refs, reflection == null ? null : Reflect(type, witnesses, values, refs, reflection)),
    };

    static IBirExpression SourceDeclaredWitness(TypeNode.Tv tv, SourceWitnessFrame frame, ValueRepresentationLowering values,
        ReferenceMetadataIndex refs, SourceHelperBinder helpers)
    {
        var reflected = Reflect(tv, frame, values, refs, helpers);
        var slots = tv.Scope == "method" ? frame.Method : frame.Type;
        return slots != null && slots.TryGetValue(tv.I, out var witness)
            ? KotlinRuntimeTypeWitness.CreateValue(refs, KotlinRuntimeTypeWitness.FlagsValue(witness, refs),
                KotlinRuntimeTypeWitness.ClassifierValue(witness, refs), KotlinRuntimeTypeWitness.PredicateValue(witness, refs), reflected)
            : KotlinRuntimeTypeWitness.KnownValue(tv, values, refs, reflected);
    }

    static OptionalField<IBirExpression[]> SourcePending(BirGraphValue node) => node switch {
        BirCallStatic call => call.NullablePendingWitnesses, BirCallInstance call => call.NullablePendingWitnesses,
        BirConstrainedCall call => call.NullablePendingWitnesses, BirNew call => call.NullablePendingWitnesses, _ => default,
    };

    static void PrepareSourceWitnesses(BirGraphValue call, TypeNode[] arguments, int[] indices,
        SourceWitnessFrame witnesses, ValueRepresentationLowering values, ReferenceMetadataIndex refs, string context,
        int[] reflected = null, SourceHelperBinder helpers = null)
    {
        if (SourcePending(call).HasValue) throw new InvalidOperationException($"bir2cir: {context} was assigned nullable witnesses twice");
        var shapes = ReflectedKotlinType.TakeCallShapes(call);
        var pending = indices.Select(index => {
            if (index < 0 || index >= arguments.Length) throw new InvalidOperationException($"bir2cir: {context} has no type argument at index {index}");
            var type = arguments[index];
            var position = reflected == null ? -1 : Array.IndexOf(reflected, index);
            if (position < 0 || shapes == null)
                return SourceWitnessFor(type, witnesses, values, refs, position < 0 ? null : helpers);
            var shape = shapes[position];
            if (KotlinTypeWitness.Variable(type) is not { } variable ||
                (variable.Scope == "method" ? witnesses?.Method : witnesses?.Type)?.ContainsKey(variable.I) != true)
                return KotlinRuntimeTypeWitness.KnownValue(type, values, refs, shape);
            var scalar = SourceWitnessFor(type, witnesses, values, refs);
            return KotlinRuntimeTypeWitness.CreateValue(refs, KotlinRuntimeTypeWitness.FlagsValue(scalar, refs),
                KotlinRuntimeTypeWitness.ClassifierValue(scalar, refs), KotlinRuntimeTypeWitness.PredicateValue(scalar, refs), shape);
        }).ToArray();
        switch (call)
        {
            case BirCallStatic value: value.NullablePendingWitnesses = pending; break;
            case BirCallInstance value: value.NullablePendingWitnesses = pending; break;
            case BirConstrainedCall value: value.NullablePendingWitnesses = pending; break;
            case BirNew value: value.NullablePendingWitnesses = pending; break;
        }
    }
}
