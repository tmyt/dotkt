using MessagePack;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RoundtripMetadata
{
    internal static void CompleteMetadata(BirFileDeclaration file, bool runtimeMode, PendingTypeVariance typeVariance = null)
    {
        if (file.RoundtripMetadataPending.OrDefault())
        {
            if (runtimeMode) file.Attrs = RuntimeAttributes(file.Attrs);
            else
            {
                var context = NrtMarker(ANullableCtx, HeaderMarker(ANullableCtx, "System.Byte", 1));
                file.Attrs = Add(file.Attrs, context, prepend: true);
            }
        }
        Methods(file.Methods.OrEmpty());
        Fields(file.Fields.OrEmpty());
        Properties(file.Properties.OrEmpty());
        foreach (var type in file.Types.OrEmpty())
        {
            if (type is BirClassDefinition native && native.ClrClassAbi.OrDefault())
            {
                CompleteClrClass(native);
                continue;
            }
            Methods(type.Methods.OrEmpty());
            Fields(type.Fields.OrEmpty());
            Properties(type.Properties.OrEmpty());
            foreach (var constructor in type.Ctors.OrEmpty())
            {
                if (!constructor.RoundtripMetadataPending.OrDefault()) continue;
                constructor.RoundtripMetadataPending = default;
                if (runtimeMode) constructor.Attrs = RuntimeAttributes(constructor.Attrs);
                Parameters(constructor.Params.OrEmpty());
            }
        }
        StampTypeHeaders(file, runtimeMode, typeVariance);

        void Methods(BirFunctionDeclaration[] methods)
        {
            foreach (var method in methods)
            {
                if (!method.RoundtripMetadataPending.OrDefault()) continue;
                method.RoundtripMetadataPending = default;
                if (runtimeMode)
                {
                    method.RetKotlinType = default;
                    method.SuspendResult = default;
                    method.ExistentialInnerConstructorFactory = default;
                    // Preserve the runtime-header policy on the local decision
                    // without consuming the plan before the last local reader.
                    if (method.RoundtripInvocationPlan is { } plan)
                        method.RoundtripInvocationPlan = plan with { Coerce = false };
                    method.KotlinPropertyAccessorCarrier = default;
                    // An authored suspend key preserves a mods object made
                    // empty by DropModifier, regardless of the scalar's value.
                    method.Mods = RemoveExtensionRole(method.Mods, preserveEmpty: method.RoundtripSuspend.IsPresent);
                    method.Attrs = RuntimeAttributes(method.Attrs);
                    method.RetAttrs = RuntimeAttributes(method.RetAttrs);
                    if (method.RoundtripDeclarationIdentity.OrDefault() is { } identity)
                    {
                        identity.NullableWitnessIndices = default;
                        identity.NullableRepresentationFrame = default;
                    }
                }
                else StampMethodMetadata(method);
                method.RoundtripSuspend = default;
                Parameters(method.Params.OrEmpty());
            }
        }

        void Parameters(BirParameter[] parameters)
        {
            foreach (var parameter in parameters)
            {
                if (!parameter.RoundtripMetadataPending.OrDefault()) continue;
                parameter.RoundtripMetadataPending = default;
                if (runtimeMode)
                {
                    parameter.KotlinType = default;
                    parameter.Mods = RemoveExtensionRole(parameter.Mods);
                    parameter.Attrs = RuntimeAttributes(parameter.Attrs);
                    continue;
                }
                var context = parameter.Mods.OrDefault()?.Context.OrDefault() == true;
                var extension = parameter.Mods.OrDefault()?.ExtensionReceiver.OrDefault() == true;
                if (context && extension) throw new InvalidOperationException("Conflicting Kotlin declaration parameter roles");
                parameter.RoundtripSlot = PrepareSlot(parameter.Type.OrDefault(), parameter.KotlinType,
                    parameter.SuspendFnType, parameter.NullableGeneric, parameter.CtxFnType,
                    context ? DeclarationSlotRole.ContextParameter
                        : extension ? DeclarationSlotRole.ExtensionReceiver : DeclarationSlotRole.Ordinary);
                parameter.NullableGeneric = default;
                parameter.KotlinType = default;
                parameter.CtxFnType = default;
                if (context)
                {
                    parameter.Mods.Value.Context = default;
                    parameter.Mods = DropEmptyModifiers(parameter.Mods);
                }
                if (extension)
                    parameter.Mods = RemoveExtensionRole(parameter.Mods);
                parameter.Attrs = Add(parameter.Attrs, NullableAttribute(parameter.NullableFlags), prepend: true);
            }
        }

        void Fields(BirFieldDeclaration[] fields)
        {
            foreach (var field in fields)
            {
                if (!field.RoundtripMetadataPending.OrDefault()) continue;
                field.RoundtripMetadataPending = default;
                var contextCount = field.CtxFnType;
                field.CtxFnType = default;
                if (runtimeMode)
                {
                    field.KotlinType = default;
                    field.Attrs = RuntimeAttributes(field.Attrs);
                    continue;
                }
                field.RoundtripSlot = PrepareSlot(field.Type.OrDefault(), field.KotlinType, field.SuspendFnType,
                    field.NullableGeneric, contextCount);
                var attributes = field.Attrs;
                field.NullableGeneric = default;
                field.KotlinType = default;
                attributes = Add(attributes, NullableAttribute(field.NullableFlags), prepend: true);
                if (field.CompanionReceiver.HasValue)
                {
                    field.RoundtripCompanionExtension = CaptureCompanionExtension(field.CompanionReceiver.Value,
                        field.CompanionSourceName.OrDefault(), field.CompanionMemberKind.OrDefault());
                    field.CompanionReceiver = default; field.CompanionSourceName = default; field.CompanionMemberKind = default;
                }
                field.Lateinit = default;
                field.Attrs = attributes;
            }
        }

        void Properties(BirPropertyDeclaration[] properties)
        {
            foreach (var property in properties)
            {
                if (!property.RoundtripMetadataPending.OrDefault()) continue;
                property.RoundtripMetadataPending = default;
                if (runtimeMode)
                {
                    property.KotlinType = default;
                    property.Attrs = RuntimeAttributes(property.Attrs);
                    continue;
                }
                // MethodSemantics already selects the getter result or setter value.
                // The Property row owns CLR annotations, not a second Kotlin slot.
                property.NullableGeneric = default;
                property.KotlinType = default;
                property.Attrs = Add(property.Attrs, NullableAttribute(property.NullableFlags), prepend: true);
            }
        }
    }

    static void StampMethodMetadata(BirFunctionDeclaration method)
    {
        var attributes = method.Attrs;
        var mods = method.Mods.OrDefault();
        var flags = (MemberFlags)method.FacadeModalityFlags;
        method.Lateinit = default;
        if (method.RoundtripSuspend.OrDefault() || method.SuspendBridge.OrDefault()) flags |= MemberFlags.Suspend;
        if (attributes.OrEmpty().Any(attribute => (attribute.Attr.OrDefault() as TypeNode.Fqn)?.Name == SourceLowPriority))
        {
            // Removing only low-priority entries retains an explicitly empty vector.
            attributes = attributes.Value.Where(attribute => (attribute.Attr.OrDefault() as TypeNode.Fqn)?.Name != SourceLowPriority).ToArray();
        }
        if (flags != MemberFlags.None) method.RoundtripMemberFlags = (int)flags;
        if (mods?.Inline.OrDefault() == true && method.InlineBir.HasValue)
        {
            attributes = Add(attributes, ExecutableBirCodec.Carrier(method.InlineBir.Value));
        }
        if (method.CompanionReceiver.HasValue)
        {
            method.RoundtripCompanionExtension = CaptureCompanionExtension(method.CompanionReceiver.Value,
                method.CompanionSourceName.OrDefault(), method.CompanionMemberKind.OrDefault());
            method.CompanionReceiver = default; method.CompanionSourceName = default; method.CompanionMemberKind = default;
        }
        method.Attrs = attributes;
        method.RoundtripReturnSlot = PrepareSlot(method.Ret.OrDefault(), method.RetKotlinType, method.RetSuspendFnType,
            method.NullableGenericRet, method.RetCtxFnType, bottom: method.RetNothing.OrDefault());
        method.RetKotlinType = default;
        method.RetCtxFnType = default;
        method.NullableGenericRet = default;
        method.RetAttrs = Add(method.RetAttrs, NullableAttribute(method.RetNullableFlags));
    }

    internal static void FinalizeDeclarationRecords(BirFileDeclaration file, bool runtimeMode,
        IReadOnlyDictionary<BirFunctionDeclaration, MemberPropertyAccessor> shortenedAccessors = null,
        PendingTypeVariance typeVariance = null, bool publishPhysicalFieldIdentities = false,
        bool reportDefinitionRows = false, Dictionary<string, string> definitions = null,
        IReadOnlySet<string> firLinks = null,
        IReadOnlyDictionary<BirFunctionDeclaration, string> nativeNames = null)
    {
        if (file.RoundtripMetadataPending.OrDefault() && !runtimeMode)
            file.Attrs = Add(file.Attrs, TypeMetadataAttribute(new TypeMetadata(KotlinTypeRole.FileFacade)));
        file.RoundtripMetadataPending = default;
        Methods(file.Methods.OrEmpty(), [], 0);
        Fields(file.Fields.OrEmpty());
        foreach (var type in file.Types.OrEmpty())
        {
            var implementation = firLinks != null && type.Generated.OrDefault();
            // Source occurrences use the complete lexical frame. A captured
            // outer binder's storage witnesses can precede the inner binders.
            var physical = TypeParameterFrame.Declarations(type).ToArray();
            var frame = type.RoundtripTypeFacts?.Hierarchy?.NullableFrame is { } layout
                ? Enumerable.Range(0, layout.SourceArity).Select(i => physical[layout.SourcePosition(i)]).ToArray()
                : physical;
            Methods(type.Methods.OrEmpty(), frame, physical.Length,
                type.RoundtripTypeFacts?.Representation != null, implementation);
            // Compare only after BindPublishedClassifiers has attached the
            // defining module to the type's bounds, just as for method bounds.
            if (firLinks is FirLinks publication && publication.Owners.TryGetValue(type, out var sourceOwner))
                type.RoundtripTypeFacts = sourceOwner.Delta(type.RoundtripTypeFacts, physical.Length);
            if (typeVariance?.IsDeferred(type) != true) FinalizeTypeMetadata(type, runtimeMode);
            Fields(type.Fields.OrEmpty(), implementation);
            foreach (var constructor in type.Ctors.OrEmpty())
            {
                var record = BuildIdentity(constructor.RoundtripDeclarationIdentity.OrDefault(),
                    runtimeMode, constructor: true, physicalArity: 0, physicalName: ".ctor");
                if (reportDefinitionRows && record != null) constructor.DefinitionKey = record.Id;

                var parameters = constructor.Params.OrEmpty();
                var direct = false;
                TypeNode[] selected = null;
                var flags = MemberFlags.None;
                if (record != null && firLinks is FirLinks links)
                {
                    if (links.Transformed.Contains(record.Id)) flags = MemberFlags.NonPositionalSlots;
                    else if (links.Types.GetValueOrDefault(record.Id)?.ConstructorParameters is { } source)
                    {
                        selected = source;
                        if (parameters.Length == source.Length && parameters.Select((p, i) =>
                            p.SlotSourceOrigin is { } origin && origin.Slot.ParameterIndex == i &&
                            origin.Declaration.DeclarationId == record.Id &&
                            origin.Declaration.HasUnchangedSourceFrame(frame, [])).All(same => same))
                            direct = true;
                        else if (parameters.Length == source.Length) flags = MemberFlags.NonPositionalSlots;
                    }
                }
                if (!runtimeMode)
                    constructor.Attrs = Add(constructor.Attrs, MemberAttribute(MemberMetadataTarget.Constructor,
                        new MemberMetadata(flags, Visibility: MemberVisibility(constructor.RoundtripCallableVisibility, constructor.Vis),
                            Callable: CallableDelta(record, firLinks))));
                for (int i = 0; i < parameters.Length; i++)
                {
                    var parameter = parameters[i];
                    if (implementation && record == null) parameter.RoundtripSlot = default;
                    var slot = selected != null && parameter.SlotSourceOrigin is { Slot.ParameterIndex: int index } proof &&
                        proof.Declaration.DeclarationId == record.Id && index < selected.Length &&
                        proof.Declaration.Preserves(selected[index], frame, [])
                        ? new SlotSignatureNode(proof.Slot, selected[index]) : null;
                    FinalizeParameterSlot(parameter, slot, direct);
                }
                constructor.RoundtripCallableVisibility = default;
                constructor.RoundtripDeclarationIdentity = default;
            }
        }

        void Methods(BirFunctionDeclaration[] methods, BirTypeParameter[] ownerFrame, int physicalOwnerArity,
            bool projectedOwner = false, bool implementation = false)
        {
            foreach (var method in methods)
            {
                var record = MethodIdentity(method, runtimeMode, nativeNames);
                if (reportDefinitionRows && record != null) method.DefinitionKey = record.Id;
                var inherited = method.RoundtripDeclarationIdentity.OrDefault()?.InheritedSources.OrDefault();
                if (definitions == null) inherited = null;
                var role = MethodRole.Inherited;
                if (method.LocalMethodDefinition?.GeneratedFrom is { } link && definitions?.ContainsKey(link.Source) == true)
                {
                    role = link.Role;
                    inherited = [link.Source];
                }
                else if (projectedOwner && definitions != null && method.ExistentialCallable == ExistentialCallableRole.Slot
                    && method.LocalMethodDefinition?.OverrideOrigin is { } origin)
                {
                    var source = origin.DeclarationId;
                    if (source == null && SelectedOverrideIds(origin.Lineage) is { Length: > 0 } lineage)
                    {
                        source = DeclarationIdentityBinding.InheritedProjectionId(origin.Owner, lineage);
                        // An inherited view without its own MethodDef projects the selected lineage.
                        if (!definitions.ContainsKey(source))
                        {
                            role = MethodRole.InheritedProjection;
                            inherited = lineage;
                        }
                    }
                    if (source != null && definitions.ContainsKey(source))
                    {
                        role = MethodRole.Projection;
                        inherited = [source];
                    }
                }

                var accessor = shortenedAccessors != null && shortenedAccessors.TryGetValue(method, out var shortened)
                    ? shortened : AccessorMetadata(method.KotlinPropertyAccessorCarrier.OrDefault());
                // Like implementation fields and constructors, a body with no
                // published Kotlin declaration is consumed through the CLI slot.
                // Projected carriers and linked bridges have an ABI of their own.
                if (implementation && !projectedOwner && record == null && inherited == null && accessor == null &&
                    method.RoundtripInvocationPlan is not { Publish: true })
                {
                    method.RoundtripMethodBounds = default;
                    if (method.RoundtripMemberOrigin.OrDefault()?.SourceDeclaration.HasValue != true)
                        method.RoundtripMemberOrigin = default;
                    method.RoundtripReturnSlot = default;
                    foreach (var parameter in method.Params.OrEmpty()) parameter.RoundtripSlot = default;
                }
                // A synchronous entry (e.g. a drained suspend main) does not
                // inherit the FIR Task/result contract, overloaded or not.
                if (record != null && firLinks is FirLinks publication &&
                    (publication.Transformed.Contains(record.Id) ||
                     publication.Types.GetValueOrDefault(record.Id)?.SuspendResult != null && !method.SuspendResult.HasValue))
                    method.RoundtripMemberFlags = method.RoundtripMemberFlags.OrDefault() | (int)MemberFlags.NonPositionalSlots;
                if (record?.Signature is { } original && firLinks is FirLinks module &&
                    module.Types.TryGetValue(record.Id, out var sourceTypes))
                    record = record with { Signature = LogicalSignature(sourceTypes, original) };
                record = UseDirectSignature(method, ownerFrame, record, firLinks is FirLinks links &&
                    (links.NativeSlots.Contains(method) || record?.Signature is { } signature &&
                        links.Types.GetValueOrDefault(record.Id)?.Matches(signature) == true));
                var slots = SlotIdentity(method, ownerFrame, record, firLinks as FirLinks);
                FinalizeMethodMetadata(method, ownerFrame, physicalOwnerArity, record, runtimeMode, accessor, inherited, role, definitions, firLinks);
                var projected = !runtimeMode && role == MethodRole.Projection && inherited is [var target] &&
                    method.SlotSourceOrigin?.Declaration.DeclarationId == target && firLinks is FirLinks selected
                    ? selected.Types.GetValueOrDefault(target)?.Signature : null;
                FinalizeMethodSlotMetadata(method, ownerFrame, slots, fromFir: record?.Signature == null && slots?.Signature != null,
                    projected: projected);
                method.RoundtripDeclarationIdentity = default;
            }
        }

        void Fields(BirFieldDeclaration[] fields, bool implementation = false)
        {
            foreach (var field in fields)
            {
                var identity = FieldDefinitionKey(field, publishPhysicalFieldIdentities);
                if (identity != null)
                {
                    if (reportDefinitionRows) field.DefinitionKey = identity;
                }
                // Selecting a FieldDef for a saved body or value storage does not
                // publish a Kotlin field. Only literal/projected reads consult a
                // private or implementation-only slot. The stdlib has no FIR module for its value classes.
                var storage = field.LocalFieldDefinition;
                if ((implementation || field.Vis.OrDefault() == "private") && !field.Constant.HasValue &&
                    (identity == null || storage?.ProjectedGetter == null) &&
                    (firLinks != null || storage?.ValueStorage == null))
                {
                    field.RoundtripSlot = default;
                    field.RoundtripCallableVisibility = default;
                }
                field.DeclarationId = default;
                if (!runtimeMode)
                    field.Attrs = Add(field.Attrs, MemberAttribute(MemberMetadataTarget.Field,
                        new MemberMetadata((MemberFlags)field.RoundtripMemberFlags.OrDefault(),
                            Visibility: MemberVisibility(field.RoundtripCallableVisibility, field.Vis),
                            CompanionExtension: MemberExtension(field.RoundtripCompanionExtension),
                            FieldSlot: SlotFacts(field.RoundtripSlot))));
                field.RoundtripSlot = default;
                field.RoundtripCallableVisibility = default;
                field.RoundtripMemberFlags = default;
                field.RoundtripCompanionExtension = default;
            }
        }
    }

    // CLR moves rewrite classifier spellings recursively. The logical path
    // and authority survive. Use FIR only if the entire occurrence agrees.
    static DeclarationIdentitySignature LogicalSignature(FirMethodTypes source, DeclarationIdentitySignature actual)
    {
        if (source.Signature is not { } fir || actual.Parameters.Length != fir.Parameters.Length) return actual;
        static TypeNode Logical(TypeNode type, TypeNode expected)
        {
            if (TypeNodeDataEquality.Equal(type, expected)) return type;
            var logical = SourceDeclarationSignature.RewriteType(type, f => f is { Assembly: null, Classifier: { } path }
                ? f with { Name = string.Join(".", path.OwnerPath.Prepend(path.PackageName).Append(path.Name).Where(s => s.Length != 0)) }
                : f);
            return TypeNodeDataEquality.Equal(logical, expected) ? expected : type;
        }
        return actual with {
            ReturnType = Logical(actual.ReturnType, fir.ReturnType),
            Parameters = actual.Parameters.Zip(fir.Parameters, Logical).ToArray()
        };
    }

    // Compare the actual finalized layout with the FIR default. A companion
    // extension carries its associated classifier separately, not as an argument.
    static void PreferFirRoles(BirFunctionDeclaration method, bool receiver, int contexts)
    {
        var parameters = method.Params.OrEmpty();
        receiver &= !method.RoundtripCompanionExtension.HasValue;
        int count = (receiver ? 1 : 0) + contexts;
        DeclarationSlotRole Expected(int i) => receiver && i == 0 ? DeclarationSlotRole.ExtensionReceiver :
            i < count ? DeclarationSlotRole.ContextParameter : DeclarationSlotRole.Ordinary;
        if (parameters.Length < count || parameters.Where((p, i) => PendingParameterRole(p) != Expected(i)).Any())
        {
            method.RoundtripMemberFlags = method.RoundtripMemberFlags.OrDefault() | (int)MemberFlags.PhysicalParameterRoles;
            return;
        }
        foreach (var p in parameters)
            if (p.RoundtripSlot.OrDefault() is { } slot) slot.Role = default;
    }

    static string FieldDefinitionKey(BirFieldDeclaration field, bool publishPhysical) =>
        field.ObjectSingleton.OrDefault() ? SingletonStorageId(field) : field.LocalFieldDefinition?.PublishedExecutableId
            ?? (publishPhysical ? field.DeclarationId.OrDefault() : null);

    static string SingletonStorageId(BirFieldDeclaration field) =>
        field.DeclarationId.OrDefault() ?? throw new InvalidOperationException("Selected singleton storage has no declaration identity");

    // A unique Property/MethodSemantics edge supplies the accessor name.
    static DeclarationIdentityMetadata MethodIdentity(BirFunctionDeclaration method, bool runtimeMode,
        IReadOnlyDictionary<BirFunctionDeclaration, string> nativeNames) =>
        BuildIdentity(method.RoundtripDeclarationIdentity.OrDefault(), runtimeMode, false,
            method.TypeParams.OrEmpty().Length, nativeNames?.GetValueOrDefault(method) ?? method.Name.OrDefault());

    static DeclarationIdentityMetadata BuildIdentity(
        BirRoundtripDeclarationIdentity identity, bool runtimeMode, bool constructor, int physicalArity, string physicalName)
    {
        if (identity?.DeclarationId.HasValue != true)
        {
            if (!runtimeMode && identity?.NullableRepresentationFrame.HasValue == true)
                throw new InvalidOperationException("Nullable representation frame requires declaration identity metadata");
            return null;
        }
        if (!runtimeMode && !constructor && identity.NullableRepresentationFrame.HasValue)
        {
            if (!identity.DeclarationSemanticSignature.HasValue) throw new InvalidOperationException("Nullable representation frame requires the original Kotlin signature");
            if (identity.NullableRepresentationFrame.Value.PhysicalArity != physicalArity)
                throw new InvalidOperationException("Nullable representation frame does not match emitted declaration arity");
        }
        if (!constructor && !identity.DeclarationSourceName.HasValue)
            return new DeclarationIdentityMetadata(identity.DeclarationId.Value, PhysicalOnly: true);
        var source = !runtimeMode && !constructor;
        var name = !runtimeMode && constructor ? ".ctor" : identity.DeclarationSourceName.OrDefault();
        var signature = source ? identity.DeclarationSemanticSignature.OrDefault() : null;
        return new DeclarationIdentityMetadata(identity.DeclarationId.Value, name != physicalName ? name : null,
            identity.DeclarationSignatureAllocation.OrDefault(),
            constructor && identity.ConstructorPrimary.HasValue ? identity.ConstructorPrimary.Value : null,
            signature is null ? null : new(signature.Parameters.ToArray(), signature.Return),
            source ? identity.SemanticReifiedIndices.OrDefault() : null,
            source ? identity.NullableWitnessIndices.OrDefault() : null,
            source ? identity.ReflectedWitnessIndices.OrDefault() : null,
            source ? identity.NullableRepresentationFrame.OrDefault() : null);
    }

    static OptionalField<BirAttribute[]> Add(OptionalField<BirAttribute[]> attributes, BirAttribute attribute, bool prepend = false)
        => attribute == null ? attributes : OptionalField<BirAttribute[]>.Of(prepend
            ? new[] { attribute }.Concat(attributes.OrEmpty()).ToArray() : attributes.OrEmpty().Append(attribute).ToArray());

    static BirAttribute NrtMarker(string name, BirAttribute attribute)
    { attribute.AttrExternal = true; attribute.AttrAssembly = "System.Runtime"; return attribute; }
    static BirAttribute NullableAttribute(OptionalField<int[]> flags)
    {
        if (!flags.HasValue || flags.Value.Length == 0) return null;
        if (flags.Value.Length == 1) return NrtMarker(ANullable, HeaderMarker(ANullable, "System.Byte", flags.Value[0]));
        return NrtMarker(ANullable, new BirAttribute {
            Attr = new TypeNode.Fqn(ANullable), ArgTypes = new TypeNode[] { new TypeNode.Array(new TypeNode.Fqn("System.Byte")) },
            Args = new IBirAttributeValue[] { new BirOpaqueBytes { Bytes = flags.Value.Select(value => (byte)value).ToArray() } },
        });
    }
    static BirPendingCompanionExtension CaptureCompanionExtension(TypeNode receiver, string name, string kind)
    {
        if (name == null || kind == null) throw new InvalidOperationException("companion extension has no source name or member kind");
        return new() { Receiver = receiver, Name = name, Kind = kind };
    }

    static MemberCompanionExtension MemberExtension(OptionalField<BirPendingCompanionExtension> pending) =>
        pending.OrDefault() is not { } extension ? null :
        new(extension.Receiver.Value as TypeNode.Fqn ?? throw new InvalidOperationException("companion extension receiver is not a classifier"),
            extension.Name.Value, extension.Kind.Value);
    static bool HasReceiverFunction(TypeNode type) => type is TypeNode.Fn { Recv: not null, Suspend: false };
    static OptionalField<BirAttribute[]> RuntimeAttributes(OptionalField<BirAttribute[]> attributes)
    {
        if (!attributes.HasValue) return attributes;
        var kept = attributes.Value.Where(attribute => (attribute.Attr.OrDefault() as TypeNode.Fqn)?.Name is not string name || !IsRuntimeStrippable(name)).ToArray();
        return kept.Length == 0 ? default : OptionalField<BirAttribute[]>.Of(kept);
    }
    static OptionalField<BirModifiers> RemoveExtensionRole(OptionalField<BirModifiers> mods, bool preserveEmpty = false)
    {
        if (!mods.HasValue) return mods;
        mods.Value.ExtensionReceiver = default;
        return preserveEmpty ? mods : DropEmptyModifiers(mods);
    }
    static OptionalField<BirModifiers> DropEmptyModifiers(OptionalField<BirModifiers> mods)
        => mods.HasValue && mods.Value.StructurallyEquals(new BirModifiers()) ? default : mods;
}
