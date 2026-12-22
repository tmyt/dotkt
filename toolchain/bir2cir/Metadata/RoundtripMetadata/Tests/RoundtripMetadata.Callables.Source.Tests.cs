using System.Text;
using System.Buffers;
using System.Text.Json;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using MessagePack;

static partial class RoundtripMetadata
{
    internal static void RuntimeLinkageSelfTest()
    {
        var binder = new TypeNode.Tv("method", 0);
        var firOwner = new TypeNode.Fqn("P.Owner", [binder]) { KotlinAssembly = "A" };
        var nativeOwner = new TypeNode.Fqn("P.Owner`1", [binder]) { Assembly = "A" };
        var projected = nativeOwner with { Classifier = new("P", [], "Owner") };
        if (!TypeNodeDataEquality.Equal(NativeSlotProjection.Join(firOwner, nativeOwner), projected) ||
            NativeSlotProjection.Join(firOwner, nativeOwner with { Assembly = "B" }) != firOwner ||
            !TypeNodeDataEquality.Equal(NativeSlotProjection.Join(new TypeNode.Nullable(firOwner),
                nativeOwner with { Assembly = "B" }, (name, scope) => name == "P.Owner`1" && scope == "A" ? "B" : null),
                new TypeNode.Nullable(projected)) ||
            NativeSlotProjection.Join(firOwner, nativeOwner with { Name = "P.Renamed`1" }) != firOwner ||
            !NativeSlotProjection.IsPhysical(projected, nativeOwner) ||
            NativeSlotProjection.IsPhysical(projected, nativeOwner with { Args = [new TypeNode.Tv("type", 0)] }) ||
            NativeSlotProjection.IsPhysical(projected, nativeOwner with { Classifier = new("", ["P"], "Owner") }))
            throw new InvalidOperationException("A native slot must preserve the selected classifier and binder");

        var user = HeaderMarker("Probe.User");
        BirFunctionDeclaration RuntimeMethod(string id, string modifier) => new() {
            Name = "overloaded", RoundtripMetadataPending = true,
            RoundtripDeclarationIdentity = new BirRoundtripDeclarationIdentity {
                DeclarationId = id, DeclarationSourceName = "overloaded", DeclarationSignatureAllocation = id == "first",
                SemanticReifiedIndices = Array.Empty<int>(),
            },
            Attrs = new[] { user },
            RoundtripMemberFlags = (int)MemberFlags.FacadeOpen,
            Params = new[] { new BirParameter { Name = "value", RoundtripMetadataPending = true,
                Type = new TypeNode.Mod(false, new TypeNode.Fqn(modifier), new TypeNode.Fqn("System.Object")),
                NullableGeneric = new TypeNode.Nullable(new TypeNode.Tv("method", 0)),
                Mods = new BirModifiers { ExtensionReceiver = true }, Attrs = new[] { HeaderMarker(SlotMetadataCodec.AttributeName), user } } },
        };
        var first = RuntimeMethod("first", "Probe.First");
        first.Mods = new BirModifiers();
        first.RoundtripSuspend = true;
        var second = RuntimeMethod("second", "Probe.Second");
        second.Name = "overloaded$allocated";
        var slots = first.Params.Value;
        var signature = slots[0].Type.Value;
        var constructorSlot = new BirParameter { Name = "value", Type = signature };
        var constructorSlots = new[] { constructorSlot };
        var constructor = new BirConstructor { RoundtripMetadataPending = true,
            RoundtripDeclarationIdentity = new BirRoundtripDeclarationIdentity {
                DeclarationId = "constructor", DeclarationSourceName = "sourceConstructor", DeclarationSignatureAllocation = true,
            }, Params = constructorSlots };
        var normalConstructor = (BirConstructor)constructor.DeepClone();
        var normalSlots = normalConstructor.Params.Value;
        var normalSlot = normalSlots[0];
        var normalSignature = normalSlot.Type.Value;
        var normalFile = new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Name = "Probe.Normal", Kind = "class", Ctors = new[] { normalConstructor } },
        } };
        CompleteMetadata(normalFile, runtimeMode: false);
        FinalizeDeclarationRecords(normalFile, runtimeMode: false);
        var normalPayload = IdentityPayload(normalConstructor.Attrs.Value.Single(), constructor: true);
        if (normalPayload is not { SignatureAllocated: true, DistinctName: null }
            || !ReferenceEquals(normalConstructor.Params.Value, normalSlots) || !ReferenceEquals(normalSlots[0], normalSlot)
            || !ReferenceEquals(normalSlot.Type.Value, normalSignature) || normalConstructor.RoundtripDeclarationIdentity.IsPresent
            || normalConstructor.RoundtripMetadataPending.IsPresent)
            throw new InvalidOperationException("Normal constructor metadata lost .ctor naming, allocation ownership or exact parameter objects");
        var owner = new BirClassDefinition { Name = "Probe", Methods = new[] { first, second }, Ctors = new[] { constructor } };
        var file = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { owner } };
        CompleteMetadata(file, runtimeMode: true);
        FinalizeDeclarationRecords(file, runtimeMode: true, reportDefinitionRows: true);
        if (first.DefinitionKey.OrDefault() != "first" || second.DefinitionKey.OrDefault() != "second"
            || !ReferenceEquals(first.Params.Value, slots) || !ReferenceEquals(slots[0].Type.Value, signature)
            || !slots[0].NullableGeneric.HasValue || slots[0].Mods.IsPresent || slots[0].Attrs.Value.Length != 1
            || !ReferenceEquals(slots[0].Attrs.Value[0], user) || first.RoundtripDeclarationIdentity.IsPresent
            || !first.Mods.HasValue || !first.Mods.Value.StructurallyEquals(new BirModifiers())
            || constructor.DefinitionKey.OrDefault() != "constructor" || constructor.Attrs.OrEmpty().Length != 0
            || !ReferenceEquals(constructor.Params.Value, constructorSlots) || !ReferenceEquals(constructorSlots[0], constructorSlot)
            || !ReferenceEquals(constructorSlot.Type.Value, signature) || constructor.RoundtripDeclarationIdentity.IsPresent)
            throw new InvalidOperationException("Typed runtime metadata lost exact declaration linkage, opaque slots, or nullable source facts");
        CallableMetadataSelfTest(user);
        ConstructorKindSelfTest();
        DeclarationIdentityCodecSelfTest();
        Console.WriteLine("[typed callable metadata] self-test OK (runtime linkage, source payloads/order, exact eligibility and clock handoffs)");
    }

    static void DeclarationIdentityCodecSelfTest()
    {
        const string id = "compile-only";
        if (!DeclarationIdentityCodec.Encode(new(id)).SequenceEqual(new byte[] { 0x80 }))
            throw new InvalidOperationException("Callable payload serialized the producer's temporary key");
        var sourceVariable = new TypeNode.Tv("method", 0);
        var companion = new TypeNode.Tv("method", 1);
        var framed = new DeclarationIdentityMetadata(id,
            Signature: new([], new TypeNode.Fn(false, sourceVariable, [sourceVariable])),
            NullableFrame: new NullableRepresentationFrame(1, [0]));
        MustReject(DeclarationIdentityCodec.Encode(framed with {
            Signature = new([], new TypeNode.Fn(false, sourceVariable, [companion]))
        }), 2);
        MustReject(DeclarationIdentityCodec.Encode(framed with { ConstructorPrimary = false }), 2);
        MustReject(DeclarationIdentityCodec.Encode(framed), 2, constructor: true);
        MustReject(DeclarationIdentityCodec.Encode(framed with { ReflectedWitness = [0] }), 2);

        static void MustReject(byte[] bytes, int arity, bool constructor = false)
        {
            try { DeclarationIdentityCodec.Decode(BirCarrier.BindingV1, bytes, arity, constructor); }
            catch (InvalidDataException) { return; }
            throw new InvalidOperationException("Malformed current declaration record was accepted");
        }
    }

    static void CallableMetadataSelfTest(BirAttribute user)
    {
        var sourceType = new TypeNode.Fqn("Probe.Source");
        var source = new SourceDeclarationSignature(new[] { sourceType }, sourceType);
        var frame = new NullableRepresentationFrame(1, Array.Empty<int>());
        var parameter = new BirParameter { RoundtripMetadataPending = true, Name = "p", Type = sourceType,
            KotlinType = sourceType, NullableGeneric = sourceType, SuspendFnType = sourceType,
            NullableFlags = new[] { 1, 2 }, CtxFnType = 2,
            Mods = new BirModifiers { Context = true }, Attrs = new[] { user } };
        var method = new BirFunctionDeclaration { RoundtripMetadataPending = true, Name = "physical",
            Attrs = new[] { user, HeaderMarker(SourceLowPriority) }, RetAttrs = new[] { user },
            RoundtripSuspend = true, SuspendResult = sourceType, Mods = new BirModifiers { Infix = true, Operator = true },
            RoundtripDeclarationIdentity = new BirRoundtripDeclarationIdentity {
                DeclarationId = "method", DeclarationSourceName = "source", DeclarationSemanticSignature = source,
                DeclarationSignatureAllocation = false, SemanticReifiedIndices = Array.Empty<int>(), NullableWitnessIndices = new[] { 0 },
                NullableRepresentationFrame = frame,
            },
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Params = new[] { parameter }, Ret = sourceType,
            Lateinit = true, RoundtripMethodBounds = new SourceBoundsSnapshot(new Dictionary<int, TypeNode[]> { [0] = new[] { sourceType } }),
            ExistentialInnerConstructorFactory = new BirInnerConstructorFactory { Inner = "Probe.Inner", Declaration = "ctor-id", TypeArgs = new[] { -1, 0 } },
            KotlinPropertyAccessorCarrier = new EventPropertySourceFacts {
                Name = "value", Kind = "get", Association = "property", SourceAssociation = "source", EventAdderId = "adder-id", Inherited = true,
            },
            RetKotlinType = sourceType, RetNullableFlags = new[] { 2 }, RetSuspendFnType = sourceType,
            RetCtxFnType = 1, NullableGenericRet = sourceType,
        };
        var lateParameter = new BirParameter { Name = "late", KotlinType = sourceType };
        var late = new BirFunctionDeclaration { Name = "late", Mods = new BirModifiers { Infix = true }, Params = new[] { lateParameter } };
        var property = new BirPropertyDeclaration { RoundtripMetadataPending = true, Name = "p", Type = sourceType,
            KotlinType = sourceType, NullableGeneric = sourceType, SuspendFnType = sourceType, NullableFlags = new[] { 1 }, Attrs = new[] { user } };
        var field = new BirFieldDeclaration { RoundtripMetadataPending = true, Name = "f", Type = sourceType, ReadOnly = true,
            KotlinType = sourceType, NullableGeneric = sourceType, SuspendFnType = sourceType, NullableFlags = new[] { 1 }, Attrs = new[] { user } };
        var backing = new BirFieldDeclaration { RoundtripMetadataPending = true, Name = "privateStorage",
            Vis = "private", RoundtripCallableVisibility = "internal", Type = new TypeNode.Fqn("object"), KotlinType = sourceType };
        var initOnlyField = new BirFieldDeclaration { RoundtripMetadataPending = true, Name = "nativeReadonly",
            Type = sourceType, ReadOnly = true, InitOnly = true };
        var literalField = new BirFieldDeclaration { RoundtripMetadataPending = true, Name = "nativeLiteral",
            Type = new TypeNode.Fqn("System.Int32"), ReadOnly = true, Constant = new BirLiteral.IntegerLiteral(1) };
        var methods = new[] { method, late };
        var file = new BirFileDeclaration { RoundtripMetadataPending = true, FileClass = "Probe", Methods = methods,
            Types = new IBirTypeDeclaration[] { new BirClassDefinition { Name = "Probe.Owner", Kind = "class", Methods = Array.Empty<BirFunctionDeclaration>(),
                Fields = new[] { field, backing, initOnlyField, literalField } } },
            Properties = new[] { property } };
        StampPropertyStorage(method, "Probe", "storage");
        StampLateinitState(method, "Probe", "state-declaration-id");
        StampExtensionCore(late, "core");
        var encoded = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(encoded)) file.WriteJson(writer);
        if (!file.StructurallyEquals(BirGraphJson.ReadFile(encoded.WrittenSpan.ToArray()))
            || !file.StructurallyEquals(BirFileCodec.Decode(BirFileCodec.Encode(file))))
            throw new InvalidOperationException("Callable metadata handoffs lost current JSON/MessagePack source facts or explicit vectors");
        CompleteMetadata(file, runtimeMode: false);
        if (!method.RoundtripDeclarationIdentity.HasValue || method.Attrs.Value.Any(a => AttributeName(a) == MemberMetadataCodec.AttributeName))
            throw new InvalidOperationException("Identity serialized before native annotation selection");
        if (!parameter.RoundtripSlot.HasValue || parameter.Attrs.Value.Any(a => AttributeName(a) == SlotMetadataCodec.AttributeName))
            throw new InvalidOperationException("Slot serialized before native annotation selection");
        FinalizeDeclarationRecords(file, runtimeMode: false);
        ExpectNames(method.Attrs.Value, "Probe.User", MemberMetadataCodec.AttributeName);
        ExpectNames(parameter.Attrs.Value, ANullable, "Probe.User", SlotMetadataCodec.AttributeName);
        ExpectNames(property.Attrs.Value, ANullable, "Probe.User");
        ExpectNames(field.Attrs.Value, ANullable, "Probe.User", MemberMetadataCodec.AttributeName);
        if (MemberPayload(field.Attrs.Value[2], target: MemberMetadataTarget.Field).Flags != MemberFlags.None)
            throw new InvalidOperationException("Projected field repeated FIR mutability");
        if (backing.Attrs.OrEmpty().Length != 0)
            throw new InvalidOperationException("Private storage repeated the property's source type or visibility");
        if (initOnlyField.Attrs.OrEmpty().Length != 0 || literalField.Attrs.OrEmpty().Length != 0)
            throw new InvalidOperationException("CLR readonly fields must not duplicate their flags with a Kotlin carrier");
        ExpectNames(method.RetAttrs.Value, "Probe.User", ANullable, SlotMetadataCodec.AttributeName);
        if (!ReferenceEquals(method.RetAttrs.Value[0], user))
            throw new InvalidOperationException("Callable metadata replaced an existing return attribute");
        foreach (var (attributes, target) in new[] {
            (parameter.Attrs.Value, SlotMetadataTarget.Parameter),
            (field.Attrs.Value, SlotMetadataTarget.Field), (method.RetAttrs.Value, SlotMetadataTarget.Return),
        })
        {
            var slot = target == SlotMetadataTarget.Field
                ? MemberPayload(attributes[^1], target: MemberMetadataTarget.Field).FieldSlot : SlotPayload(attributes[^1], target);
            if (!TypeNodeDataEquality.Equal(slot.Exact, sourceType) || !ReferenceEquals(slot.Exact, slot.SuspendFunction)
                || !ReferenceEquals(slot.Exact, slot.Erased) || slot.ContextCount != (target == SlotMetadataTarget.Parameter ? 2
                    : target == SlotMetadataTarget.Return ? 1 : 0)
                || slot.Role != (target == SlotMetadataTarget.Parameter ? DeclarationSlotRole.ContextParameter : DeclarationSlotRole.Ordinary))
                throw new InvalidOperationException("Slot record lost a source type role or its context and receiver metadata");
        }
        // The interface declaration owns its semantic signature, not the
        // private, compiler-generated implementation selected by MethodImpl.
        var bridge = new BirFunctionDeclaration {
            Generated = true, Vis = "private", ClrInterfaceImpls = new[] { new BirMethodImpl() },
            RoundtripReturnSlot = new BirPendingSlotMetadata { Exact = sourceType },
            Params = new[] { new BirParameter { RoundtripSlot = new BirPendingSlotMetadata { Exact = sourceType } } },
        };
        FinalizeMethodSlotMetadata(bridge, [], null);
        if (bridge.RetAttrs.IsPresent || bridge.Params.Value[0].Attrs.IsPresent ||
            bridge.RoundtripReturnSlot.IsPresent || bridge.Params.Value[0].RoundtripSlot.IsPresent)
            throw new InvalidOperationException("A private MethodImpl body repeated the declared slots");
        var suspend = new BirFunctionDeclaration { Name = "suspend", RoundtripMetadataPending = true, SuspendResult = sourceType };
        var suspendFile = new BirFileDeclaration { Methods = new[] { suspend } };
        CompleteMetadata(suspendFile, runtimeMode: false);
        FinalizeDeclarationRecords(suspendFile, runtimeMode: false);
        if (suspend.SuspendResult.IsPresent || MemberPayload(suspend.Attrs.Value.Single()).SuspendResult?.Resolve(null) != sourceType)
            throw new InvalidOperationException("Logical suspend payload was not consumed by its metadata writer");
        // A synchronous drain can retain an allocation signature when overloaded.
        // Neither form may default to the FIR suspend convention.
        var unit = new TypeNode.Fqn("kotlin.Unit");
        var linked = new FirLinks { "entry" };
        linked.Types.Add("entry", new(new([], unit), null, SuspendResult: unit));
        foreach (var allocated in new[] { false, true })
        {
            var declaration = new BirRoundtripDeclarationIdentity { DeclarationId = "entry",
                DeclarationSourceName = "entry" };
            if (allocated) declaration.DeclarationSemanticSignature = new SourceDeclarationSignature([], unit);
            var drain = new BirFunctionDeclaration { Name = "entry", Params = Array.Empty<BirParameter>(),
                Ret = unit, RoundtripDeclarationIdentity = declaration };
            FinalizeDeclarationRecords(new BirFileDeclaration { Methods = new[] { drain } }, false, firLinks: linked);
            if (MemberPayload(drain.Attrs.Value.Single()).Flags != MemberFlags.NonPositionalSlots)
                throw new InvalidOperationException("Synchronous entry inherited its source suspend calling convention");
        }
        var identity = MemberPayload(method.Attrs.Value[1], arity: 1, physical: new(1, 1, 0, true)).Callable;
        if (identity.SignatureAllocated || identity.Reified is not { Length: 0 }
            || identity.NullableFrame == null || identity.Signature?.ReturnType != sourceType
            || method.RoundtripMethodBounds.IsPresent || method.RoundtripSuspend.IsPresent
            || method.ExistentialInnerConstructorFactory.IsPresent || method.RetKotlinType.IsPresent
            || parameter.Mods.IsPresent || !lateParameter.KotlinType.HasValue
            || !ReferenceEquals(file.Methods.Value, methods) || !ReferenceEquals(method.Params.Value[0], parameter))
            throw new InvalidOperationException("Typed callable metadata changed presence, source payload, ownership or late-declaration eligibility");
        var member = MemberPayload(method.Attrs.Value[^1], arity: 1, physical: new(1, 1, 0, true));
        if (member.InnerFactory is not { Inner: "Probe.Inner", Declaration: "ctor-id", TypeArguments: [-1, 0] })
            throw new InvalidOperationException("Typed callable metadata lost its exact inner constructor link");
        if (member.Flags != MemberFlags.Suspend
            || member.Bounds?[0].SingleOrDefault() != sourceType)
            throw new InvalidOperationException("Typed callable metadata lost source function flags or method bounds");
        if (member.Storage != new MemberPropertyStorage("Probe", "storage")
            || member.LateinitState != new MemberLateinitState("Probe", "state-declaration-id")
            || MemberPayload(late.Attrs.Value.Single()) != new MemberMetadata(ExtensionCore: "core")
            || method.RoundtripPropertyPlacement.IsPresent || late.RoundtripPropertyPlacement.IsPresent)
            throw new InvalidOperationException("Property placement lost an edge or crossed the CIR boundary");
        if (member.Accessor != new MemberPropertyAccessor("value", "get", "property", "source", "adder-id", true))
            throw new InvalidOperationException("Typed accessor metadata changed selected field presence or values");
        PreparationClockSelfTest(sourceType);
        NativePropertyDeltaSelfTest();
        StructuralFunctionRolesSelfTest();
        DeclarationRoleAndBottomSelfTest();
    }

    static void DeclarationRoleAndBottomSelfTest()
    {
        var receiver = new BirParameter { Name = "receiver", Type = new TypeNode.Fqn("System.String"), RoundtripMetadataPending = true,
            Mods = new BirModifiers { ExtensionReceiver = true } };
        BirFunctionDeclaration Bottom(string name) => new() {
            Name = name, Ret = new TypeNode.Fqn("System.Object"), RetNothing = true, RoundtripMetadataPending = true,
        };
        var fallback = Bottom("fallback");
        var exact = Bottom("exact") with { RetKotlinType = new TypeNode.Fqn("kotlin.Nothing"), Params = new[] { receiver } };
        var file = new BirFileDeclaration { Methods = new[] { fallback, exact } };
        CompleteMetadata(file, runtimeMode: false);
        FinalizeDeclarationRecords(file, runtimeMode: false);
        if (receiver.Mods.IsPresent || SlotPayload(receiver.Attrs.Value.Single(), SlotMetadataTarget.Parameter)
                is not { Role: DeclarationSlotRole.ExtensionReceiver, ReceiverFunction: false }
            || SlotPayload(fallback.RetAttrs.Value.Single(), SlotMetadataTarget.Return) is not { Bottom: true, Exact: null }
            || SlotPayload(exact.RetAttrs.Value.Single(), SlotMetadataTarget.Return)
                is not { Bottom: false, Exact: TypeNode.Fqn { Name: "kotlin.Nothing" } })
            throw new InvalidOperationException("Declaration receiver or exact/bottom return selection did not survive packing");
    }

    static void StructuralFunctionRolesSelfTest()
    {
        var value = new TypeNode.Fqn("kotlin.String");
        var function = new TypeNode.Fn(false, value, Array.Empty<TypeNode>(), Recv: value, Ctx: new[] { value });
        // A role on an inner function (or an unselected slot view) cannot
        // supply the role on the selected outer function.
        var flattened = new TypeNode.Fn(false, value, new TypeNode[] { function, value });
        BirParameter Param(TypeNode exact) => new() { Name = "fn", Type = function, KotlinType = exact,
            NullableGeneric = function, RoundtripMetadataPending = true, CtxFnType = 1 };
        var structured = Param(new TypeNode.Nullable(function));
        var residual = Param(flattened);
        var file = new BirFileDeclaration { Methods = new BirFunctionDeclaration[] {
            new() { Name = "F", RoundtripMetadataPending = true, Params = new[] { structured, residual } },
        } };
        CompleteMetadata(file, runtimeMode: false);
        FinalizeDeclarationRecords(file, runtimeMode: false);
        var structural = SlotPayload(structured.Attrs.Value.Single(), SlotMetadataTarget.Parameter);
        var flat = SlotPayload(residual.Attrs.Value.Single(), SlotMetadataTarget.Parameter);
        if (structural.ReceiverFunction || structural.ContextCount != 0
            || !flat.ReceiverFunction || flat.ContextCount != 1)
            throw new InvalidOperationException("Only the selected type can supply structural function roles");
    }

    static SlotMetadata SlotPayload(BirAttribute attribute, SlotMetadataTarget target) =>
        SlotMetadataCodec.Decode(((BirLiteral.TextLiteral)((BirAttributeLiteral)attribute.Args.Value[0]).Value.Value).Value,
            ((BirOpaqueBytes)attribute.Args.Value[1]).Bytes.Value, target);

    static DeclarationIdentityMetadata IdentityPayload(BirAttribute attribute, int arity = 0, bool constructor = false) =>
        MemberPayload(attribute, arity, constructor ? MemberMetadataTarget.Constructor : MemberMetadataTarget.Method).Callable;

    static void PreparationClockSelfTest(TypeNode type)
    {
        var original = new BirFunctionDeclaration { Name = "before", DeclarationId = "id", DeclarationSourceName = "source",
            Mods = new BirModifiers { Suspend = true }, MethodTypeParameterBoundsPre = new SourceBoundsSnapshot(new Dictionary<int, TypeNode[]> { [0] = new[] { type } }),
            TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Params = new[] { new BirParameter { Name = "p", Type = type } } };
        var frame = new NullableRepresentationFrame(1, Array.Empty<int>());
        var signature = new SourceDeclarationSignature(new[] { type }, type);
        var indices = Array.Empty<int>();
        original.DeclarationSignatureAllocation = false;
        original.DeclarationSemanticSignature = signature;
        original.SemanticReifiedIndices = indices;
        original.NullableWitnessIndices = OptionalField<int[]>.Null;
        original.NullableRepresentationFrame = frame;
        var constructor = new BirConstructor { DeclarationId = "ctor", DeclarationSourceName = "sourceCtor",
            DeclarationSignatureAllocation = true, Params = new[] { new BirParameter { Name = "p", Type = type } } };
        var inherited = new BirFunctionDeclaration { Name = "allocatedSlot", Abstract = true, FakeOverride = true,
            Overrides = new[] { new BirOverride { DeclarationId = "selected-base" } },
            Ret = new TypeNode.Fqn("System.Void"), Params = Array.Empty<BirParameter>() };
        var owner = new BirClassDefinition { Name = "Probe", Kind = "class", Methods = new[] { inherited } };
        BirTypeLowering.Apply(new BirFileDeclaration { Types = new IBirTypeDeclaration[] { owner } },
            new BirTypeLowering.PhysicalTypeContext(references: null));
        if (inherited.Overrides.IsPresent || inherited.FakeOverride.IsPresent)
            throw new InvalidOperationException("Physical lowering did not consume the original selection evidence");
        owner.Methods = new[] { original, inherited };
        owner.Ctors = new[] { constructor };
        var nullIdentity = new BirFunctionDeclaration { Name = "nullIdentity", DeclarationId = OptionalField<string>.Null,
            DeclarationSourceName = OptionalField<string>.Null, DeclarationSignatureAllocation = OptionalField<bool>.Null,
            DeclarationSemanticSignature = OptionalField<SourceDeclarationSignature>.Null, SemanticReifiedIndices = OptionalField<int[]>.Null,
            NullableWitnessIndices = OptionalField<int[]>.Null, NullableRepresentationFrame = OptionalField<NullableRepresentationFrame>.Null,
            MethodTypeParameterBoundsPre = OptionalField<SourceBoundsSnapshot>.Null };
        var absentIdentity = new BirFunctionDeclaration { Name = "absent" };
        var fileMethod = new BirFunctionDeclaration { Name = "file", DeclarationId = "file-id" };
        var exported = new BirFunctionDeclaration { Name = "physicalExport", Static = true,
            Ret = new TypeNode.Fqn("System.Void"), Params = Array.Empty<BirParameter>() };
        var exportedId = DeclarationIdentityBinding.PhysicalOnlyId("owner", "export");
        PublishPhysicalDeclaration(exported, exportedId);
        exported.DeclarationId = default; // Already consumed by local allocation.
        var handoff = new BirFileDeclaration { Methods = new[] { fileMethod, nullIdentity, absentIdentity, exported }, Types = new IBirTypeDeclaration[] { owner } };
        var bounds = original.MethodTypeParameterBoundsPre.Value;
        var methods = owner.Methods.Value;
        var calls = new List<BirFunctionDeclaration>();
        PrepareMetadata(handoff, runtimeMode: false, (file, actualOwner, method, pending) => {
            if (!ReferenceEquals(file, handoff) || !ReferenceEquals(method.RoundtripDeclarationIdentity.Value, pending)
                || !method.DeclarationId.HasValue || pending.DeclarationId.Value != method.DeclarationId.Value
                || (ReferenceEquals(method, fileMethod) ? actualOwner != null : !ReferenceEquals(actualOwner, owner)))
                throw new InvalidOperationException("Metadata identity custody was not reported while actual source/target were attached");
            calls.Add(method);
        });
        SuspendResidueLowering.DropModifier(handoff);
        var identity = original.RoundtripDeclarationIdentity.Value;
        if (!calls.SequenceEqual(new[] { fileMethod, original }) || !ReferenceEquals(owner.Methods.Value, methods)
            || original.DeclarationId.IsPresent || original.DeclarationSourceName.IsPresent
            || original.DeclarationSignatureAllocation.IsPresent || original.DeclarationSemanticSignature.IsPresent
            || original.SemanticReifiedIndices.IsPresent || original.NullableWitnessIndices.IsPresent || original.NullableRepresentationFrame.IsPresent
            || original.MethodTypeParameterBoundsPre.IsPresent || !ReferenceEquals(bounds, original.RoundtripMethodBounds.Value)
            || !original.Mods.Value.StructurallyEquals(new BirModifiers()) || original.RoundtripSuspend.Value != true
            || original.Params.Value[0].RoundtripMetadataPending.Value != true
            || identity.DeclarationSignatureAllocation.IsNull || identity.DeclarationSignatureAllocation.Value != false
            || !ReferenceEquals(identity.DeclarationSemanticSignature.Value, signature) || !ReferenceEquals(identity.SemanticReifiedIndices.Value, indices)
            || !identity.NullableWitnessIndices.IsNull || !ReferenceEquals(identity.NullableRepresentationFrame.Value, frame)
            || constructor.DeclarationId.IsPresent || constructor.DeclarationSourceName.IsPresent || constructor.DeclarationSignatureAllocation.IsPresent
            || constructor.RoundtripDeclarationIdentity.Value.DeclarationId.Value != "ctor"
            || constructor.RoundtripDeclarationIdentity.Value.DeclarationSourceName.Value != "sourceCtor"
            || constructor.RoundtripDeclarationIdentity.Value.DeclarationSignatureAllocation.Value != true
            || constructor.RoundtripDeclarationIdentity.Value.DeclarationSemanticSignature.IsPresent
            || !constructor.Params.Value[0].RoundtripMetadataPending.Value)
            throw new InvalidOperationException("Metadata preparation lost original consumption clock or actual fact identity");
        var nulls = nullIdentity.RoundtripDeclarationIdentity.Value;
        if (!nulls.DeclarationId.IsNull || !nulls.DeclarationSourceName.IsNull || !nulls.DeclarationSignatureAllocation.IsNull
            || !nulls.DeclarationSemanticSignature.IsNull || !nulls.SemanticReifiedIndices.IsNull || !nulls.NullableWitnessIndices.IsNull
            || !nulls.NullableRepresentationFrame.IsNull || !nullIdentity.RoundtripMethodBounds.IsNull
            || nullIdentity.DeclarationId.IsPresent || absentIdentity.RoundtripDeclarationIdentity.IsPresent)
            throw new InvalidOperationException("Metadata preparation collapsed explicit-null identity/frame facts into absence");
        var transported = BirFileCodec.Decode(BirFileCodec.Encode(handoff));
        if (!transported.Methods.Value[1].RoundtripDeclarationIdentity.Value.StructurallyEquals(nulls)
            || transported.Methods.Value[2].RoundtripDeclarationIdentity.IsPresent)
            throw new InvalidOperationException("Metadata custody transport changed explicit-null versus absent identity fields");
        var physicalExport = transported.Methods.Value[3];
        var inheritedSlot = transported.Types.Value[0].Methods.Value[1];
        var inheritedId = DeclarationIdentityBinding.InheritedProjectionId("Probe", new[] { "selected-base" });
        if (physicalExport.RoundtripDeclarationIdentity.Value.DeclarationId.OrDefault() != exportedId)
            throw new InvalidOperationException("Local allocation erased the producer's separately published physical declaration identity");
        if (inheritedSlot.DeclarationId.IsPresent)
            throw new InvalidOperationException("An inherited CLR slot acquired its own Kotlin declaration");
        FinalizeDeclarationRecords(new BirFileDeclaration { Methods = new[] { physicalExport, inheritedSlot } },
            runtimeMode: false, reportDefinitionRows: true);
        if (physicalExport.DefinitionKey.OrDefault() != exportedId || inheritedSlot.DefinitionKey.OrDefault() != inheritedId)
            throw new InvalidOperationException("An exported physical ID acquired Kotlin source declaration metadata");
        var enumMethod = new BirFunctionDeclaration { Name = "enumMember", Static = true, DeclarationId = "enum-id",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, MethodTypeParameterBoundsPre = bounds };
        var enumFacts = SourceTypeFacts.Empty;
        var enumeration = new BirEnumDefinition { Kind = "enum", Methods = new[] { enumMethod }, KotlinSupertypesPre = enumFacts };
        var enumFile = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { enumeration } };
        PrepareMetadata(enumFile, runtimeMode: false, (_, _, _, _) =>
            throw new InvalidOperationException("Normal metadata unexpectedly visited a native enum member"));
        if (enumMethod.RoundtripMetadataPending.IsPresent || !enumeration.RoundtripTypeHeaderPending.Value
            || !ReferenceEquals(enumeration.KotlinSupertypesPre.Value, enumFacts)
            || !ReferenceEquals(enumMethod.MethodTypeParameterBoundsPre.Value, bounds))
            throw new InvalidOperationException("Normal metadata granted enum members obligations beyond the original traversal");
        var enumCalls = 0;
        PrepareMetadata(enumFile, runtimeMode: true, (file, actualOwner, method, pending) => {
            if (!ReferenceEquals(file, enumFile) || !ReferenceEquals(actualOwner, enumeration) || !ReferenceEquals(method, enumMethod)
                || method.DeclarationId.Value != "enum-id" || !ReferenceEquals(method.RoundtripDeclarationIdentity.Value, pending))
                throw new InvalidOperationException("Runtime enum metadata lost its actual method custody");
            enumCalls++;
        });
        if (enumCalls != 1 || enumMethod.RoundtripMetadataPending.OrDefault() != true || enumeration.KotlinSupertypesPre.IsPresent
            || enumMethod.DeclarationId.IsPresent || enumMethod.MethodTypeParameterBoundsPre.IsPresent || enumMethod.RoundtripMethodBounds.IsPresent)
            throw new InvalidOperationException("Runtime metadata lost its original enum-member visitation");
    }

    static void NativePropertyDeltaSelfTest()
    {
        var text = new TypeNode.Fqn("System.String");
        var method = new BirFunctionDeclaration {
            Name = "Read", Ret = text,
            KotlinPropertyAccessorCarrier = new EventPropertySourceFacts {
                Name = "value", Kind = "get", Association = "value-source",
            },
        };
        var namesake = new BirFunctionDeclaration { Name = "Read", Ret = text };
        var property = new BirPropertyDeclaration { Name = "value",
            SelectedPropertyAccessors = new(RuntimeMethodDefinitions.IdentityOf(method), null) };
        var file = new BirFileDeclaration { FileClass = "Probe", Methods = new[] { namesake, method }, Properties = new[] { property } };
        var roots = new[] { file };
        if (!ShortenedPropertyAccessors(roots).TryGetValue(method, out var plain) || plain is not null)
            throw new InvalidOperationException("Exact native-only accessor should not carry metadata");
        property.Name = "OtherName";
        if (ShortenedPropertyAccessors(roots)[method] != new MemberPropertyAccessor(Name: "value"))
            throw new InvalidOperationException("A renamed getter must carry only the distinct source name");
        property.Name = "value";
        method.ClrInterfaceImpls = new[] { new BirMethodImpl {
            Owner = new TypeNode.Fqn("Probe.ISlot"), Member = "get_value", Ret = text,
        } };
        if (ShortenedPropertyAccessors(roots)[method] != new MemberPropertyAccessor(Association: "value-source"))
            throw new InvalidOperationException("An interface MethodImpl must retain its selected source accessor association");
        method.ClrInterfaceImpls = default;
        property.SelectedPropertyAccessors = new(RuntimeMethodDefinitions.IdentityOf(namesake), null);
        if (ShortenedPropertyAccessors(roots).ContainsKey(method))
            throw new InvalidOperationException("A different declaration with the same signature cannot authorize metadata omission");
    }

    static string AttributeName(BirAttribute attribute) => ((TypeNode.Fqn)attribute.Attr.Value).Name;
    static MemberMetadata MemberPayload(BirAttribute attribute, int arity = 0, MemberMetadataTarget target = MemberMetadataTarget.Method,
        MemberPhysicalFrame? physical = null) =>
        MemberMetadataCodec.Decode(((BirLiteral.TextLiteral)((BirAttributeLiteral)attribute.Args.Value[0]).Value.Value).Value,
            ((BirOpaqueBytes)attribute.Args.Value[1]).Bytes.Value, target, arity, physical);
    static JsonNode AttributePayload(BirAttribute attribute)
        => BirCarrier.DecodeMetadata(((BirLiteral.TextLiteral)((BirAttributeLiteral)attribute.Args.Value[0]).Value.Value).Value,
            ((BirOpaqueBytes)attribute.Args.Value[1]).Bytes.Value);
}
