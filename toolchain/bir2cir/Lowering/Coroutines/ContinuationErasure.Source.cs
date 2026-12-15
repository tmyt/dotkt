using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ContinuationErasure
{
    internal static void Apply(BirFileDeclaration root, ReferenceMetadataIndex refs,
        RangeConstructionLowering.SelectsStdlibDeclaration selectsStdlib)
        => Apply(root, refs.Vocabulary.PhysicalTypeNames, selectsStdlib);

    static void Apply(BirFileDeclaration root, IReadOnlyDictionary<string, string> physicalTypeNames,
        RangeConstructionLowering.SelectsStdlibDeclaration selectsStdlib)
    {
        SetTypeNames(physicalTypeNames);
        RecordSourceDeclarationSurfaces(root);
        WalkSource(root, null, null, selectsStdlib);
    }

    // Capture only declaration carriers that own a current type slot. Encoded
    // source facts and executable payloads are not another declaration forest.
    static void RecordSourceDeclarationSurfaces(BirGraphValue node)
    {
        if (node is IBirExecutablePayload) return;
        OptionalField<TypeNode> Capture(OptionalField<TypeNode> slot, OptionalField<TypeNode> previous,
            OptionalField<TypeNode> nullable, bool exact = false)
        {
            // An earlier nullable/representation pass may already have captured
            // Kotlin meaning. Its current slot is then physical input, not a
            // replacement source signature for dll2klib to prefer over that fact.
            if (previous.HasValue || nullable.HasValue || !slot.HasValue || exact) return previous;
            return SourceSurfaceChanges(slot.Value) ? BirGraphValue.CopyType(slot.Value) : previous;
        }
        switch (node)
        {
            case BirFunctionDeclaration method when method.Name.HasValue && method.Params.HasValue:
                method.RetKotlinType = Capture(method.Ret, method.RetKotlinType, method.NullableGenericRet); break;
            case BirParameter parameter:
                parameter.KotlinType = Capture(parameter.Type, parameter.KotlinType, parameter.NullableGeneric, parameter.Outer.OrDefault()); break;
            case BirLambdaParameter parameter:
                parameter.KotlinType = Capture(parameter.Type, parameter.KotlinType, parameter.NullableGeneric, parameter.Outer.OrDefault()); break;
            case BirFieldDeclaration field:
                field.KotlinType = Capture(field.Type, field.KotlinType, field.NullableGeneric, field.Outer.OrDefault()); break;
            case BirPropertyDeclaration property:
                property.KotlinType = Capture(property.Type, property.KotlinType, property.NullableGeneric); break;
            case BirCaptureDescriptor capture:
                capture.KotlinType = Capture(capture.Type, capture.KotlinType, capture.NullableGeneric, capture.Outer.OrDefault()); break;
        }
        node.VisitOwnChildSlots((_, role, slot) => {
            if (!NullableRepresentationViews.Frozen(role)) RecordSourceDeclarationSurfaces(slot.Value);
        });
    }
    static bool SourceSurfaceChanges(TypeNode original)
        => TypeNode.ToJson(original) != TypeNode.ToJson(EraseType(original));

    static bool SourceExactOuter(BirGraphValue node) => node switch {
        BirFieldGet value => value.Outer.OrDefault(), BirFieldSetExpression value => value.Outer.OrDefault(),
        BirSetField value => value.Outer.OrDefault(), BirLocal value => value.Outer.OrDefault(),
        BirThis value => value.Outer.OrDefault(), BirVariable value => value.Outer.OrDefault(),
        BirFieldDeclaration value => value.Outer.OrDefault(), BirParameter value => value.Outer.OrDefault(),
        BirLambdaParameter value => value.Outer.OrDefault(), BirCaptureDescriptor value => value.Outer.OrDefault(),
        BirInlineCapture value => value.Outer.OrDefault(), _ => false,
    };

    internal static void ConsumeExactOuterSource(BirFileDeclaration root)
    {
        void Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            switch (node)
            {
                case BirFieldGet value: value.Outer = default; break;
                case BirFieldSetExpression value: value.Outer = default; break;
                case BirSetField value: value.Outer = default; break;
                case BirLocal value: value.Outer = default; break;
                case BirThis value: value.Outer = default; break;
                case BirVariable value: value.Outer = default; break;
                case BirFieldDeclaration value: value.Outer = default; break;
                case BirParameter value: value.Outer = default; break;
                case BirLambdaParameter value: value.Outer = default; break;
                case BirCaptureDescriptor value: value.Outer = default; break;
                case BirInlineCapture value: value.Outer = default; break;
            }
            node.VisitOwnChildSlots((_, role, slot) => { if (!NullableRepresentationViews.Frozen(role)) Walk(slot.Value); });
        }
        Walk(root);
    }

    // The selected Continuation slot owns the incoming erased Result. Its
    // parameter is a lexical slot, independent of either declaration's spelling.
    static string ResumeParameter(BirFunctionDeclaration method, RangeConstructionLowering.SelectsStdlibDeclaration selects)
    {
        bool IsResume(string id) => id != null && selects(id, Cont, "resumeWith", 1, false);
        if (method.Params.OrEmpty() is not [var parameter]) return null;
        return IsResume(method.DeclarationId.OrDefault()) || method.Overrides.OrEmpty().Any(edge =>
            IsResume(edge.DeclarationId.OrDefault()) ||
            edge.InheritedTargets.OrEmpty().Any(target => IsResume(target.DeclarationId.OrDefault())))
            ? parameter.Name.OrDefault() : null;
    }

    static void WalkSource(BirGraphValue node, string resumeParameter, string lexicalOwner,
        RangeConstructionLowering.SelectsStdlibDeclaration selects)
    {
        if (node is IBirExecutablePayload) return;
        if (node is IBirTypeDeclaration declaration && IsLexicalTypeKind(declaration.Kind.OrDefault()))
            lexicalOwner = declaration.Name.OrDefault();
        var bodyParameter = node is BirFunctionDeclaration method ? ResumeParameter(method, selects) : null;
        BirGraphValue receiver = null;
        node.VisitOwnChildSlots((field, _, slot) => { if (field == "recv") receiver = slot.Value; });
        // Compute the exact-owner decision before visiting/retyping descendants.
        // An enclosing receiver retains its own frame, never an ancestor edge.
        var exactKeys = new HashSet<string>(StringComparer.Ordinal);
        node.VisitOwnTypeFields((field, type) => {
            if (IsExactReceiverTypeSlot(field, type, lexicalOwner, SourceExactOuter(node), node is BirThis,
                receiver is BirThis, SourceExactOuter(receiver), SourceExactOuter(receiver) ? BirNodeType.Of(receiver as BirGraphNode) : null)) exactKeys.Add(field);
        });
        EraseSourceResultProtocol(node, resumeParameter, selects);
        node.RewriteOwnFieldsInPlace((field, role, type) => {
            // Static containers and semantic override owners are declarations;
            // MethodImpl owners instead name constructed physical interfaces.
            if (NullableRepresentationViews.Frozen(role) || field == "name" || field == "owner" && node is not BirMethodImpl
                || exactKeys.Contains(field)) return type;
            // EraseType is also used for scalar comparison and can return its
            // shared AnyArg template. Owning type slots get independent vectors.
            return BirGraphValue.CopyType(EraseType(type));
        }, (field, role, slot) => {
            if (NullableRepresentationViews.Frozen(role)) return;
            var parameter = node switch {
                BirFunctionDeclaration => field == "body" ? bodyParameter : null,
                IBirTypeDeclaration or BirClosureDefinition => null,
                BirNewSuspendLambda or BirLocalFunction when field == "body" => null,
                _ => resumeParameter,
            };
            WalkSource(slot.Value, parameter, lexicalOwner, selects);
        });
    }

    static void EraseSourceResultProtocol(BirGraphValue node, string resumeParameter,
        RangeConstructionLowering.SelectsStdlibDeclaration selects)
    {
        if (resumeParameter == null) return;
        void RewriteReceiver(string selected, OptionalField<TypeNode[]> arguments, IBirExpression[] values,
            OptionalField<TypeNode> result, OptionalField<TypeNode> stamp,
            Action<TypeNode[]> setArguments, Action<TypeNode> setResult, Action<TypeNode> setStamp)
        {
            if (values.FirstOrDefault() is not BirLocal local || local.Name.OrDefault() != resumeParameter
                || ResultReceiverArgument(selected, selects) is not { } protocol
                || arguments.OrEmpty().Length <= protocol.Slot) return;
            var rewritten = arguments.Value.ToArray();
            rewritten[protocol.Slot] = new TypeNode.Fqn("kotlin.Any");
            setArguments(rewritten);
            // T-returning Unit/void hints must become object; otherwise an
            // expression statement leaves the value pushed by the erased call.
            if (protocol.ReturnsReceiverArgument && result.OrDefault() is TypeNode.Fqn { Args: null, Name: "void" or "kotlin.Unit" })
            {
                setResult(new TypeNode.Fqn("kotlin.Any"));
                if (stamp.HasValue) setStamp(new TypeNode.Fqn("kotlin.Any"));
            }
        }
        switch (node)
        {
            case BirCallStatic call:
                RewriteReceiver(call.DeclarationId.OrDefault(), call.TypeArgs, call.Args.OrEmpty(), call.Ret, call.Sty,
                    types => call.TypeArgs = types, type => call.Ret = type, type => call.Sty = type);
                break;
            case BirCallInstance call:
                RewriteReceiver(call.DeclarationId.OrDefault(), call.TypeArgs, call.Args.OrEmpty(), call.Ret, call.Sty,
                    types => call.TypeArgs = types, type => call.Ret = type, type => call.Sty = type);
                break;
        }
    }
}
