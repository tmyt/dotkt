using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClosureSynthesis
{
    internal readonly record struct CaptureContext(string Owner, string Path, int? Line);
    internal sealed record MaterializedOccurrence(BirGraphSlot Slot, CaptureContext Context);
    internal sealed record ClosureProvenance(string Name, BirGraphValue Construction, BirGraphValue Ingredients);
    internal sealed record MaterializedClosures(IReadOnlyList<BirClassDefinition> AppendedTypes,
        IReadOnlyList<ClosureProvenance> Provenance);

    // A prebound payload already owns a dense frame. Construction typeArgs
    // still name the enclosing frame, possibly repeating an outer variable;
    // consumers use that explicit correspondence rather than re-deriving it.
    internal static bool HasPreboundFrame(BirGraphValue source) => source switch {
        BirClosureDefinition value => value._syntheticFrameBound.HasValue,
        BirClassDefinition value => value._syntheticFrameBound.HasValue,
        _ => false,
    };

    internal static CaptureContext ContextFor(BirGraphValue node, CaptureContext fallback)
    {
        var (name, position, declaration) = node switch {
            BirFunctionDeclaration value => (value.Name.OrDefault(), value.Pos.OrDefault(), value.Body.HasValue),
            BirClassDefinition value => (value.Name.OrDefault(), value.Pos.OrDefault(), value.Methods.HasValue || value.Ctors.HasValue),
            BirInterfaceDefinition value => (value.Name.OrDefault(), value.Pos.OrDefault(), value.Methods.HasValue || value.Ctors.HasValue),
            BirEnumDefinition value => (value.Name.OrDefault(), value.Pos.OrDefault(), value.Methods.HasValue || value.Ctors.HasValue),
            _ => (null, (BirDeclarationPosition)null, false),
        };
        return name != null && declaration
            ? new CaptureContext(name, position?.F.OrDefault(), position?.L.HasValue == true ? position.L.Value : null) : fallback;
    }

    // This is the exact late-materialized capability, not the whole-file closure
    // pass. Slots explicitly publish cross-kind replacements before ingredients
    // are snapshotted; the saved provenance therefore has the normalized shape.
    internal static MaterializedClosures ApplyMaterialized(BirFileDeclaration file,
        IEnumerable<MaterializedOccurrence> inputs, ReferenceMetadataIndex refs,
        Action<BirFunctionDeclaration, NullableRepresentationFrame> projectMethod = null, HostedDefinitionOrigins origins = null,
        bool preserveDefaultCaptureIds = false)
    {
        var provenance = new List<ClosureProvenance>();
        var appended = SynthesizeTyped(file, inputs, refs, projectMethod, provenance, skipAttributes: true, origins, preserveDefaultCaptureIds);
        return new MaterializedClosures(appended, provenance);
    }

    // The main file pass shares the actual normalization and construction authority without paying for the
    // independent ingredients snapshots used only by prepared-default restoration.
    static IReadOnlyList<BirClassDefinition> SynthesizeTyped(BirFileDeclaration file,
        IEnumerable<MaterializedOccurrence> inputs, ReferenceMetadataIndex refs,
        Action<BirFunctionDeclaration, NullableRepresentationFrame> projectMethod,
        ICollection<ClosureProvenance> provenance, bool skipAttributes, HostedDefinitionOrigins origins,
        bool preserveDefaultCaptureIds = false)
    {
        var admitted = new Dictionary<string, IBirTypeDeclaration>(StringComparer.Ordinal);
        foreach (var type in file.Types.OrEmpty())
            if (type is BirClassDefinition or BirInterfaceDefinition or BirEnumDefinition && type.Name.HasValue)
                DeclarationSelectionCustody.TryAddType(admitted, type);
        var appended = new List<BirClassDefinition>();
        foreach (var input in inputs) Walk(input.Slot, input.Context);
        if (appended.Count != 0) file.Types = file.Types.OrEmpty().Concat(appended).ToArray();
        return appended;

        BirGraphValue Admit(BirClassDefinition type)
        {
            if (!DeclarationSelectionCustody.TryAddType(admitted, type))
                return (BirGraphValue)admitted[type.Name.Value];
            appended.Add(type);
            return type;
        }

        void Children(BirGraphValue node, CaptureContext context)
            => node.VisitChildSlots(slot => { if (!skipAttributes || slot.Value is not BirAttribute) Walk(slot, context); });

        void Record(string name, IEnumerable<(string Name, TypeNode Type)> fields, CaptureContext context)
            => RecordCaptureLegality(name, fields, FieldLegality.PosPrefix(context.Path, context.Line), context.Owner, refs);

        void Walk(BirGraphSlot slot, CaptureContext context)
        {
            var node = slot.Value;
            if (node == null || node is IBirExecutablePayload) return;
            if (node is BirSamConversion conversion)
            {
                if (conversion.Type.OrDefault() is not TypeNode.Fqn target || refs?.IsClrDelegate(target) != true
                    || !conversion.E.HasValue)
                    throw new InvalidOperationException("SAM conversion has no projected CLR delegate target or operand");
                if (!BirTypeLowering.IsWideFunction(conversion.FuncType.OrDefault())
                    && ClrMemberResolution.MarkDelegateSlot((BirGraphValue)conversion.E.Value, target, refs, new HashSet<string>(), sourceProjection: true))
                {
                    node = (BirGraphValue)conversion.E.Value;
                    slot.Replace(node);
                }
            }
            if (node is BirNewSam { SynthClass.HasValue: true } delegateSam
                && LowerClrDelegateSam(delegateSam, refs) is { } lowered)
            {
                node = lowered;
                slot.Replace(lowered);
            }
            if (node is BirNewClosure { SynthClass.HasValue: true } closure)
            {
                var source = closure.SynthClass.Value;
                provenance?.Add(new ClosureProvenance(source.Name.OrDefault(), closure, source.DeepClone()));
                WalkCaptures(closure.Captures.OrEmpty(), context);
                WalkBody(source.Body, context);
                Record(source.Name.OrDefault(), source.Fields.OrEmpty().Where(field => field.Type.HasValue)
                    .Select(field => (field.Name.OrDefault(), field.Type.Value)), context);
                var declaration = BuildClosureClass((BirClosureDefinition)TypedExecutableFrames.PrepareSynthetic(source, closure.TypeArgs.OrDefault()),
                    refs, origins, preserveDefaultCaptureIds);
                // Ordinary Kotlin scalar slots must be selected before nullable
                // use flow inserts conversions into the newly created body.
                if (!closure.HasDeclaredDelegateSlot && closure.FuncType.OrDefault() is TypeNode.Fn { Suspend: false, Clr: null })
                    foreach (var method in declaration.Methods.OrEmpty())
                        projectMethod?.Invoke(method, declaration.KotlinSupertypesPre.OrDefault()?.NullableFrame);
                // Bind before an outer closure can clone this body. Repeated
                // occurrences keep the admitted TypeDef's invoke, not a discarded copy.
                closure.LocalMethodDefinition = Admit(declaration).ClosureInvokeDefinition
                    ?? throw new InvalidOperationException($"Closure '{declaration.Name.OrDefault()}' has no admitted invoke declaration");
                closure.SynthClass = default;
                return;
            }
            if (node is BirNewSam { SynthClass.HasValue: true } sam)
            {
                var source = sam.SynthClass.Value;
                provenance?.Add(new ClosureProvenance(source.Name.OrDefault(), sam, source.DeepClone()));
                WalkCaptures(sam.Captures.OrEmpty(), context);
                foreach (var method in source.Methods.OrEmpty()) WalkBody(method.Body, context);
                Record(source.Name.OrDefault(), source.Fields.OrEmpty().Where(field => field.Type.HasValue)
                    .Select(field => (field.Name.OrDefault(), field.Type.Value)), context);
                var declaration = (BirClassDefinition)TypedExecutableFrames.PrepareSynthetic(source, sam.TypeArgs.OrDefault());
                LocalFieldDefinitions.BindMaterializedStorage(declaration,
                    declaration.Fields.OrEmpty().Select(field => ((BirGraphValue)field, field)));
                var ownerFrame = declaration.KotlinSupertypesPre.OrDefault()?.NullableFrame;
                foreach (var method in declaration.Methods.OrEmpty())
                {
                    // A SAM imported in an inline body arrives after the module's initial capture.
                    // Admit its carried source edges before allocating any callable entries.
                    DeclarationSignatureIdentity.CaptureSourceOverrideFacts(method);
                    projectMethod?.Invoke(method, ownerFrame);
                }
                if (sam.SamType.OrDefault() is not TypeNode.Fqn { DeclarationAssembly: null, ProducerRelative: not true } owner
                    || owner.Name != declaration.Name.OrDefault()
                    || Admit(declaration) is not BirClassDefinition { Generated.Value: true } admittedSam
                    || admittedSam.Ctors.OrEmpty() is not [var constructor]
                    || constructor.Params.OrEmpty().Length != sam.Captures.OrEmpty().Length)
                    throw new InvalidOperationException("bir2cir: SAM allocation disagrees with its synthesized declaration");
                // The synthesized class has exactly one constructor. Preserve its ordinal
                // on the occurrence; a projected copy retains the same constructor vector.
                sam.LocalCtorIndex = 0;
                sam.SynthClass = default;
                return;
            }
            Children(node, ContextFor(node, context));
        }

        // Captures are executable expressions in the enclosing frame. A bound
        // reference, for example, owns its own closure and selected invoke.
        void WalkCaptures(IBirExpression[] values, CaptureContext context)
        {
            for (var index = 0; index < values.Length; index++)
            {
                var at = index;
                Walk(new BirGraphSlot(() => (BirGraphValue)values[at], value => values[at] = (IBirExpression)value), context);
            }
        }

        void WalkBody(OptionalField<IBirStatement[]> body, CaptureContext context)
        {
            if (!body.HasValue) return;
            for (var index = 0; index < body.Value.Length; index++)
            {
                var at = index;
                Walk(new BirGraphSlot(() => (BirGraphValue)body.Value[at], value => body.Value[at] = (IBirStatement)value), context);
            }
        }
    }

    static BirGraphValue LowerClrDelegateSam(BirNewSam node, ReferenceMetadataIndex refs)
    {
        var source = node.SynthClass.Value;
        if (ProjectedDelegateSamTarget(source.Interfaces.OrEmpty(), source.Methods.OrEmpty().Length, refs) is not { } target
            || source.Methods.OrEmpty() is not [var invoke] || !node.SamType.HasValue
            || invoke.Params.OrEmpty().Any(parameter => !parameter.Type.HasValue) || !invoke.Ret.HasValue) return null;
        var closure = new BirNewClosure {
            ClosureType = node.SamType, Captures = node.Captures, Method = "invoke", TypeArgs = node.TypeArgs,
            FuncType = new TypeNode.Fn(false, invoke.Ret.Value, invoke.Params.OrEmpty().Select(parameter => parameter.Type.Value).ToArray()),
            SynthClass = new BirClosureDefinition {
                Name = source.Name, Fields = source.Fields.OrEmpty().Select(ToCapture).ToArray(),
                Params = invoke.Params.OrEmpty().Select(ToLambdaParameter).ToArray(), Ret = invoke.Ret,
                Body = invoke.Body.HasValue ? invoke.Body : Array.Empty<IBirStatement>(),
                TypeParams = source.TypeParams, SemanticOwner = source.SemanticOwner,
                OuterTypeParamCount = source.OuterTypeParamCount, OuterTypeParamOffset = source.OuterTypeParamOffset,
                _syntheticFrameBound = source._syntheticFrameBound,
            },
        };
        // The synthetic body remains the selected typed callable. At wide
        // arity its natural Kotlin closure has a vector entry, so keep the
        // explicit CLR conversion instead of retargeting that construction.
        if (BirTypeLowering.IsWideFunction(closure.FuncType.Value))
            return new BirSamConversion { Type = target, FuncType = closure.FuncType, E = closure };
        ClrMemberResolution.MarkDelegateSlot(closure, target, refs, new HashSet<string>(), sourceProjection: true);
        return closure;
    }

    internal static BirCaptureDescriptor ToCapture(BirFieldDeclaration value) => new() {
        Name = value.Name, Type = value.Type, Outer = value.Outer, SuspendFnTypePre = value.SuspendFnTypePre,
        KotlinType = value.KotlinType, NullableGeneric = value.NullableGeneric, NullableFlags = value.NullableFlags,
        SourceFieldId = value.SourceFieldId, LocalFieldDefinition = value.LocalFieldDefinition,
    };

    internal static BirCaptureDescriptor ToCapture(BirParameter value) => new() {
        Name = value.Name, Type = value.Type, Outer = value.Outer, SuspendFnTypePre = value.SuspendFnTypePre,
        Binding = value.Outer.OrDefault() ? default : value.Binding,
        KotlinType = value.KotlinType, NullableGeneric = value.NullableGeneric, NullableFlags = value.NullableFlags,
    };

    internal static BirLambdaParameter ToLambdaParameter(BirParameter value) => new() {
        Binding = value.Binding, Name = value.Name, Type = value.Type, SuspendFnTypePre = value.SuspendFnTypePre,
        Outer = value.Outer, Mods = value.Mods, Default = value.Default, DefaultBir = value.DefaultBir,
        CtxFnType = value.CtxFnType, SharedCellType = value.SharedCellType, Attrs = value.Attrs,
        FunctionSignatureType = value.FunctionSignatureType, KotlinType = value.KotlinType,
        NullableGeneric = value.NullableGeneric, NullableFlags = value.NullableFlags,
        NominalParameterSignatureIdentity = value.NominalParameterSignatureIdentity,
        GenericParameterSignatureBounds = value.GenericParameterSignatureBounds,
    };

    internal static BirParameter ToParameter(BirCaptureDescriptor value) => new() {
        Name = value.Name, Type = value.Type, Outer = value.Outer, SuspendFnTypePre = value.SuspendFnTypePre,
        Binding = value.Binding.OrDefault() ?? new BirLocalBinding(),
        KotlinType = value.KotlinType, NullableGeneric = value.NullableGeneric, NullableFlags = value.NullableFlags,
    };

    internal static BirParameter ToParameter(BirLambdaParameter value) => new() {
        Binding = value.Binding, Name = value.Name, Type = value.Type, SuspendFnTypePre = value.SuspendFnTypePre,
        Outer = value.Outer, Mods = value.Mods, Default = value.Default, DefaultBir = value.DefaultBir,
        CtxFnType = value.CtxFnType, SharedCellType = value.SharedCellType, Attrs = value.Attrs,
        FunctionSignatureType = value.FunctionSignatureType, KotlinType = value.KotlinType,
        NullableGeneric = value.NullableGeneric, NullableFlags = value.NullableFlags,
        NominalParameterSignatureIdentity = value.NominalParameterSignatureIdentity,
        GenericParameterSignatureBounds = value.GenericParameterSignatureBounds,
    };

    static BirClassDefinition BuildClosureClass(BirClosureDefinition source, ReferenceMetadataIndex references,
        HostedDefinitionOrigins origins, bool preserveDefaultCaptureIds)
    {
        const string runtimeBase = "DotKt.Runtime.CompilerServices.KotlinClosureTarget";
        var selectedBase = references?.CompilerRuntimeConstructor(runtimeBase) ?? (new TypeNode.Fqn(runtimeBase), null);
        var parameters = source.TypeParams.OrEmpty();
        var self = new TypeNode.Fqn(source.Name.OrDefault(), parameters.Length == 0 ? null
            : parameters.Select((_, index) => (TypeNode)new TypeNode.Tv("type", index)).ToArray());
        var fields = source.Fields.OrEmpty();
        var body = source.Body.OrEmpty().Select(statement => (IBirStatement)((BirGraphValue)statement).DeepClone()).ToArray();
        var storage = fields.Select(field => new BirFieldDeclaration {
            Name = field.Name, Type = field.Type, Outer = field.Outer, SuspendFnTypePre = field.SuspendFnTypePre,
            KotlinType = field.KotlinType, NullableGeneric = field.NullableGeneric, NullableFlags = field.NullableFlags,
            // Prepared defaults restore these temporary fields to lexical recipes.
            // Actual FieldDefs only keep the fresh materialized identity.
            SourceFieldId = preserveDefaultCaptureIds ? field.SourceFieldId : default,
        }).ToArray();
        var ctorParams = fields.Select(field => ToParameter(field) with { Binding = new BirLocalBinding() }).ToArray();
        var invoke = new BirFunctionDeclaration {
            Name = "invoke", Static = false, Override = false, Virtual = false,
            Params = source.Params.OrEmpty().Select(parameter => ToParameter((BirLambdaParameter)parameter.DeepClone())).ToArray(),
            Ret = source.Ret, Body = body,
        };
        var constructor = new BirConstructor {
            Params = ctorParams,
            BaseArgs = Array.Empty<IBirExpression>(), DelegationSig = Array.Empty<TypeNode>(),
            DelegationDeclarationId = selectedBase.Identity == null ? default(OptionalField<string>) : selectedBase.Identity,
            Body = storage.Zip(ctorParams).Where(pair => pair.First.Name.HasValue)
                .Select(pair => (IBirStatement)LocalFieldDefinitions.Select(new BirSetField {
                    OwnerType = self, Recv = new BirThis(), Name = pair.First.Name,
                    Value = new BirLocal { Binding = pair.Second.Binding, Outer = pair.First.Outer },
                    Outer = pair.First.Outer,
                }, pair.First)).ToArray(),
        };
        var declaration = new BirClassDefinition {
            Name = source.Name, Kind = "class", Generated = true, SemanticOwner = source.SemanticOwner,
            TypeParams = source.TypeParams,
            OuterTypeParamCount = source.OuterTypeParamCount, OuterTypeParamOffset = source.OuterTypeParamOffset,
            KotlinSupertypesPre = source.KotlinSupertypesPre,
            Base = selectedBase.Owner, Interfaces = Array.Empty<TypeNode>(),
            Fields = storage,
            Ctors = new[] { constructor },
            Methods = new[] { invoke },
            ClosureInvokeDefinition = RuntimeMethodDefinitions.IdentityOf(invoke),
            HostedInputRegion = source.HostedInputRegion,
        };
        LocalFieldDefinitions.BindMaterializedStorage(declaration, fields.Zip(storage, (capture, field) => ((BirGraphValue)capture, field)));
        if (origins != null && source.HostedCaptureIds is { } captures)
            HostedDefinitionOrigins.MaterializeClosure(captures, declaration.ClosureInvokeDefinition, constructor, fields.Zip(storage).ToArray());
        return declaration;
    }
}
