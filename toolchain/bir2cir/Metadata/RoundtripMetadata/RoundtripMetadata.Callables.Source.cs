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
                var context = NrtMarker(HeaderMarker(ANullableCtx, "System.Byte", 1));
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
                // A private body needs logical parameter types while lowering its
                // executable, but only the declaration publishes those types.
                Parameters(method.Params.OrEmpty(), NullableRepresentationViews.IsPrivateBodyEntry(method));
            }
        }

        void Parameters(BirParameter[] parameters, bool privateBody = false)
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
                parameter.RoundtripSlot = PrepareSlot(parameter.Type.OrDefault(), privateBody ? default : parameter.KotlinType,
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
        var flags = (MemberFlags)(method.FacadeModalityFlags | method.RoundtripMemberFlags.OrDefault());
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
        // A suspend entry has a logical result and a physical CLI return.
        // The intermediate, partially lowered Task is neither contract.
        var exactReturn = flags.HasFlag(MemberFlags.Suspend) && method.SuspendResult.HasValue ? default : method.RetKotlinType;
        method.RoundtripReturnSlot = PrepareSlot(method.Ret.OrDefault(), exactReturn, method.RetSuspendFnType,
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
        IReadOnlyDictionary<BirFunctionDeclaration, string> nativeNames = null, bool stdlibReference = false,
        DefinitionPublication linksToPublish = null)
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
            if (type.RoundtripTypeFacts is { } facts)
            {
                var publication = firLinks as FirLinks;
                var key = type.DefinitionKey.OrDefault();
                var owner = key == null ? null : publication?.Owners.GetValueOrDefault(key);
                if (owner != null)
                    facts = owner.Delta(facts, physical.Length, publication.Transformed.Contains(key));
                if (facts.Hierarchy is { Bounds: { Count: > 0 } rows } hierarchy)
                {
                    var independent = facts.HasFlag(KotlinTypeFlags.IndependentFrame);
                    var fir = independent ? null : owner;
                    var keep = rows.RemoveRange(rows.Where(pair => SameDeclaredBounds(
                        pair.Value, fir?.DeclaredBounds(pair.Key), frame[pair.Key],
                        independent ? null : "type", hierarchy.NullableFrame)).Select(pair => pair.Key));
                    hierarchy = hierarchy with { Bounds = keep.IsEmpty ? null : keep };
                    facts = facts with { Hierarchy = hierarchy.PartCount == 0 ? null : hierarchy };
                }
                type.RoundtripTypeFacts = facts;
            }
            if (typeVariance?.IsDeferred(type) != true) FinalizeTypeMetadata(type, runtimeMode, firLinks as FirLinks);
            Fields(type.Fields.OrEmpty(), implementation);
            foreach (var constructor in type.Ctors.OrEmpty())
            {
                var record = BuildIdentity(constructor.RoundtripDeclarationIdentity.OrDefault(),
                    runtimeMode, constructor: true, physicalArity: 0, physicalName: ".ctor");
                if (reportDefinitionRows && record != null) constructor.DefinitionKey = record.Id;

                var parameters = constructor.Params.OrEmpty();
                var links = firLinks as FirLinks;
                var declaration = record == null ? null : links?.Types.GetValueOrDefault(record.Id);
                var selected = declaration?.ParameterSlots;
                var positional = selected != null && parameters.Length == selected.Length;
                var direct = positional && parameters.Select((p, i) =>
                    p.SlotSourceOrigin is { } origin && origin.Slot.ParameterIndex == i &&
                    origin.Declaration.DeclarationId == record.Id &&
                    origin.Declaration.Preserves(selected[i], frame, [])).All(same => same);
                var flags = selected != null && !direct || record != null && links?.Transformed.Contains(record.Id) == true
                    ? MemberFlags.NonPositionalSlots : MemberFlags.None;
                // Ordinary unlinked constructors are physical body targets only.
                if (stdlibReference && record != null)
                    constructor.Attrs = Add(constructor.Attrs, HeaderMarker(CompilerCarrierCatalog.StdlibCallable));
                if (!runtimeMode)
                {
                    var original = constructor.ProjectedFrom;
                    var operands = constructor.ProjectedFrame == null || definitions == null ? null : new DefinitionOperands(definitions);
                    var binding = MemberAttribute(MemberMetadataTarget.Constructor,
                        new MemberMetadata(flags, Visibility: MemberVisibility(constructor.RoundtripCallableVisibility, constructor.Vis, declaration?.Visibility),
                            InvocationPlan: constructor.ProjectedFrame,
                            Link: original == null ? null : new MethodLink(MethodRole.ProjectedBase, new byte[sizeof(int)]),
                            Callable: CallableDelta(record, firLinks)), physicalFrame: new(0, parameters.Length, physical.Length, false),
                        operands: operands);
                    if (original != null) LinkRows(binding, [original], operands);
                    constructor.Attrs = Add(constructor.Attrs, binding);
                }
                for (int i = 0; i < parameters.Length; i++)
                {
                    var parameter = parameters[i];
                    if (implementation && record == null) parameter.RoundtripSlot = default;
                    var slot = selected != null && parameter.SlotSourceOrigin is { Slot.ParameterIndex: int index } proof &&
                        proof.Declaration.DeclarationId == record.Id && index < selected.Length &&
                        proof.Declaration.Preserves(selected[index], frame, [])
                        ? new SlotSignatureNode(proof.Slot with { InFir = true }, selected[index]) : null;
                    FinalizeParameterSlot(parameter, slot, direct, direct ? declaration.ContextCount(i + 1) : 0);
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
                var compilerSuppliedBody = method.CompilerSuppliedBody.OrDefault();
                method.CompilerSuppliedBody = default;
                // Membership must not depend on the presence of a signature
                // delta. A built-in contract row has no callable implementation.
                if (record is { PhysicalOnly: false } && !compilerSuppliedBody)
                {
                    if (stdlibReference)
                        method.Attrs = Add(method.Attrs, HeaderMarker(CompilerCarrierCatalog.StdlibCallable));
                    else if (firLinks is FirLinks entries && !entries.Contains(record.Id))
                        entries.Supplemental.Add(record.Id);
                }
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

                if (shortenedAccessors == null || !shortenedAccessors.TryGetValue(method, out var accessor))
                    accessor = AccessorMetadata(method.KotlinPropertyAccessorCarrier.OrDefault());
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
                var links = firLinks as FirLinks;
                var fir = record != null ? links?.Types.GetValueOrDefault(record.Id) : null;
                record = UseDirectSignature(method, ownerFrame, record,
                    links?.NativeSlots.Contains(method) == true || record?.Signature != null && fir?.HasSameSlots(record.Signature) == true, fir);
                var slots = SlotIdentity(method, ownerFrame, record, firLinks as FirLinks);
                var positional = ((MemberFlags)method.RoundtripMemberFlags.OrDefault() & MemberFlags.NonPositionalSlots) == 0;
                FinalizeMethodMetadata(method, ownerFrame, physicalOwnerArity, record, runtimeMode, accessor, inherited, role,
                    definitions, firLinks, linksToPublish);
                FinalizeMethodSlotMetadata(method, ownerFrame, slots, fir, positional);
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
                var property = identity != null && firLinks is FirLinks source ? source.Fields.GetValueOrDefault(identity) : null;
                var flags = (MemberFlags)field.RoundtripMemberFlags.OrDefault();
                var direct = property;
                if (property != null && firLinks is FirLinks graph && graph.Transformed.Contains(identity))
                {
                    flags |= MemberFlags.NonPositionalSlots;
                    direct = null;
                }
                if (!runtimeMode)
                    field.Attrs = Add(field.Attrs, MemberAttribute(MemberMetadataTarget.Field,
                        new MemberMetadata(flags,
                            Visibility: MemberVisibility(field.RoundtripCallableVisibility, field.Vis, property?.Visibility),
                            CompanionExtension: MemberExtension(field.RoundtripCompanionExtension),
                            FieldSlot: SlotFacts(field.RoundtripSlot, direct?.ContextCount ?? 0, direct?.Type)),
                        firProperty: direct?.Type, physicalField: SlotMetadata.CliType(field.Type.OrDefault())));
                field.RoundtripSlot = default;
                field.RoundtripCallableVisibility = default;
                field.RoundtripMemberFlags = default;
                field.RoundtripCompanionExtension = default;
            }
        }
    }

    // Compare the actual finalized layout with the FIR default. A companion
    // extension carries its associated classifier separately, not as an argument.
    static void PreferFirRoles(BirFunctionDeclaration method, bool receiver, int contexts)
    {
        var parameters = method.Params.OrEmpty();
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

    static BirAttribute NrtMarker(BirAttribute attribute)
    { attribute.AttrExternal = true; attribute.AttrAssembly = "System.Runtime"; return attribute; }
    internal static BirAttribute NullableAttribute(OptionalField<int[]> flags)
    {
        if (!flags.HasValue || flags.Value.Length == 0) return null;
        if (flags.Value.Length == 1) return NrtMarker(HeaderMarker(ANullable, "System.Byte", flags.Value[0]));
        return NrtMarker(new BirAttribute {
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
