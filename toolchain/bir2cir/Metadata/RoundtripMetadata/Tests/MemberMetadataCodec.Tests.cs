using DotKt.Bir;
using MessagePack;

static class MemberMetadataCodecTests
{
    internal static void Run()
    {
        var variable = new TypeNode.Tv("method", 1);
        var id = "dotkt-declaration-v1:" + new string('a', 64);
        var identity = new DeclarationIdentityMetadata(id, DistinctName: "source",
            Signature: new DeclarationIdentitySignature([], variable));
        const MemberMetadataTarget method = MemberMetadataTarget.Method;
        const string codec = TypeNodeCarrier.Codec;
        var value = new MemberMetadata(MemberFlags.Suspend | MemberFlags.Operator, "protected",
            new MemberOrigin(id, UseOwnName: true),
            new Dictionary<int, TypeNode[]> { [1] = [variable], [0] = [] },
            new MemberSuspendResult.SourceReturn());
        var body = MemberMetadataCodec.Encode(value, method, sourceArity: 2);
        var decoded = MemberMetadataCodec.Decode(codec, body, method, sourceArity: 2);
        Require(decoded.Flags == value.Flags && decoded.Visibility == value.Visibility &&
            decoded.Origin == value.Origin && decoded.Origin.ResolveName("physical", identity) == "source" &&
            decoded.SuspendResult?.Resolve(identity) == variable, "callable flags, origin or own-result reference");
        Require(decoded.Bounds.Keys.SequenceEqual(new[] { 0, 1 }) &&
            decoded.Bounds[0].Length == 0 && decoded.Bounds[1].Single() == variable,
            "ordered sparse bound rows, including an explicit empty row");

        var nameOnly = new MemberMetadata(Origin: new MemberOrigin());
        var origin = MemberMetadataCodec.Decode(codec, MemberMetadataCodec.Encode(nameOnly, method), method);
        Require(origin.Origin?.ResolveName("physical", null) == "physical", "same-name origin without own identity");
        var literal = new MemberMetadata(SuspendResult: new MemberSuspendResult.Literal(variable));
        Require(MemberMetadataCodec.Decode(codec, MemberMetadataCodec.Encode(literal, method), method)
            .SuspendResult?.Resolve(null) == variable, "independent logical result");
        foreach (var target in new[] { MemberMetadataTarget.Constructor, MemberMetadataTarget.Field })
        {
            var widened = new MemberMetadata(Visibility: "internal");
            Require(MemberMetadataCodec.Decode(codec, MemberMetadataCodec.Encode(widened, target), target) == widened,
                "widened constructor and field visibility");
            Reject(body, target);
        }
        Reject(body, method, arity: 1);
        Reject(Pack(static (ref MessagePackWriter writer) => {
            writer.WriteMapHeader(2);
            writer.Write(0); writer.Write(1); writer.Write(0); writer.Write(2);
        }), method);
        Reject(Pack(static (ref MessagePackWriter writer) => {
            writer.WriteMapHeader(1); writer.Write(2); writer.WriteMapHeader(2);
            writer.Write("name"); writer.Write("source"); writer.Write("useOwnName"); writer.Write(true);
        }), method);
        Reject(Pack(static (ref MessagePackWriter writer) => {
            writer.WriteMapHeader(1); writer.Write(4); writer.Write(1);
        }), method);
        RequireReject(() => decoded.SuspendResult.Resolve(null), "missing own signature");
        RequireReject(() => decoded.Origin.ResolveName("physical", null), "missing own name");

        var receiver = new TypeNode.Fqn("Probe.Receiver");
        var property = new MemberMetadata(MemberFlags.Lateinit,
            Accessor: new("current", "get", "p1", "p0", "Changed", Inherited: true),
            Storage: new("Holder", "storage"), LateinitState: new("Holder", "state-declaration-id"),
            CompanionExtension: new(receiver, "current", "get"), ExtensionCore: "get_source");
        Require(Roundtrip(property, method) == property, "property delta and explicit instance state query");
        var inheritedEvent = new MemberMetadata(Accessor: new(Kind: "get", Inherited: true,
            InheritedEventAdderKey: "selected-native-adder"));
        Require(Roundtrip(inheritedEvent, method) == inheritedEvent, "exact inherited event adder");
        RequireReject(() => MemberMetadataCodec.Encode(inheritedEvent with { Accessor = inheritedEvent.Accessor! with { EventAdderId = "local" } },
            method), "inherited event cannot select both native and source adders");
        var partial = new MemberMetadata(Accessor: new(Association: "p0"));
        Require(Roundtrip(partial, method) == partial, "unresolved native property association");
        Require(partial.Accessor.Resolve("clr", "get") == new MemberPropertyAccessor("clr", "get", "p0"),
            "exact native role and name with retained source association");
        Require(new MemberPropertyAccessor(Name: "source").Resolve("clr", "set") == new MemberPropertyAccessor("source", "set"),
            "only the distinct source name is carried");
        RequireReject(() => partial.Accessor.Resolve(null, null), "missing exact edge for partial accessor");
        RequireReject(() => new MemberPropertyAccessor(EventAdderId: "adder-id").Resolve("clr", "set"), "event on native setter");
        var noStorage = new MemberMetadata(MemberFlags.Lateinit);
        Require(Roundtrip(noStorage, method) == noStorage, "lateinit flag independent of storage and query");
        var field = new MemberMetadata(MemberFlags.ReadOnly, CompanionExtension: new(receiver, "value", "field"));
        Require(Roundtrip(field, MemberMetadataTarget.Field) == field, "read-only extension field");
        Reject(MemberMetadataCodec.Encode(field, MemberMetadataTarget.Field), method);
        Reject(MemberMetadataCodec.Encode(property, method), MemberMetadataTarget.Field);
        RequireReject(() => MemberMetadataCodec.Encode(property with { Accessor = new(Kind: "set", EventAdderId: "adder-id") },
            method), "event association on a setter");
        Reject(Pack(static (ref MessagePackWriter writer) => {
            writer.WriteMapHeader(1); writer.Write(5); writer.WriteMapHeader(2);
            writer.Write("association"); writer.Write("p0"); writer.Write("association"); writer.Write("p1");
        }), method);
        Reject(Pack(static (ref MessagePackWriter writer) => {
            writer.WriteMapHeader(1); writer.Write(7); writer.WriteMapHeader(2);
            writer.Write("owner"); writer.Write("Holder"); writer.Write("method"); writer.Write("get_state");
        }), method);
        InvocationPlans(id);
    }

    private static void InvocationPlans(string id)
    {
        const MemberMetadataTarget method = MemberMetadataTarget.Method;
        const string codec = TypeNodeCarrier.Codec;
        var binder = new MemberPhysicalFrame(8, 2, 1, false);
        var bound = new TypeNode.Fqn("I", [new TypeNode.Tv("type", 0), new TypeNode.Tv("method", 1)]);
        var plan = new MemberInvocationPlan.Method([new(1, bound, true)], [1], [1], [1], id);
        var link = new MemberInnerFactory("Probe.Inner", id, [-1, 7]);
        var together = new MemberMetadata(InnerFactory: link, InvocationPlan: plan);
        var body = MemberMetadataCodec.Encode(together, method, physicalFrame: binder);
        var result = MemberMetadataCodec.Decode(codec, body, method, physicalFrame: binder);
        Require(result.InnerFactory is { Inner: "Probe.Inner", TypeArguments: [-1, 7] } readLink && readLink.Declaration == id &&
            result.InvocationPlan is MemberInvocationPlan.Method {
                Addresses: [1], NativeArguments: [1], ReferenceArguments: [1], Facets: [var readFacet] } readPlan &&
            readPlan.RepresentationDeclaration == id && readPlan.PrimaryArity(binder.MethodArity) == 2 &&
            readFacet.PrimaryIndex == 1 && TypeNodeDataEquality.Equal(readFacet.Bound, bound) && readFacet.NativeArgument,
            "independent factory link and method plan without own identity, with exact physical frame");
        Reject(body, MemberMetadataTarget.Constructor, physical: binder);
        Reject(body, method, physical: binder with { MethodArity = 7 });
        var methodBody = MemberMetadataCodec.Encode(new(InvocationPlan: plan), method, physicalFrame: binder);
        Reject(methodBody, method, physical: binder with { MethodArity = 7 });
        Reject(methodBody, method); // no selected frame
        Reject(body, method, physical: binder with { OwnerArity = 0 });
        Reject(body, method, physical: binder with { OperandCount = 1 });
        RequireReject(() => MemberMetadataCodec.Encode(new(InvocationPlan: plan with { NativeArguments = [0] }),
            method, physicalFrame: binder), "weak reference proof without its native argument");
        RequireReject(() => MemberMetadataCodec.Encode(new(InnerFactory: link with { TypeArguments = [-2] }),
            method, physicalFrame: binder), "invalid inner-factory sentinel");
        var valueType = new TypeNode.Tv("method", 4);
        MemberInvocationCodec.ValidateAddressOperands(plan, [valueType, new TypeNode.ByRef(valueType)]);
        RequireReject(() => MemberInvocationCodec.ValidateAddressOperands(plan, [valueType, valueType]),
            "in-range by-value operand used as managed reference");

        var factoryFrame = new MemberPhysicalFrame(4, 0, 0, true);
        var factory = new MemberInvocationPlan.Factory(3, 1, [new(2, new TypeNode.Tv("type", 0), false)]);
        var factoryBody = MemberMetadataCodec.Encode(new(InvocationPlan: factory), method, physicalFrame: factoryFrame);
        Require(MemberMetadataCodec.Decode(codec, factoryBody, method, physicalFrame: factoryFrame).InvocationPlan
                is MemberInvocationPlan.Factory { Primary: 3, Captured: 1, Facets: [ { NativeArgument: false } ] },
            "factory uses the constructed owner frame, not its zero-arity MethodDef owner");
        Reject(factoryBody, method, physical: factoryFrame with { Static = false });
        Reject(factoryBody, method, physical: factoryFrame with { MethodArity = 3 });
        RequireReject(() => MemberMetadataCodec.Encode(new(InvocationPlan: factory with {
            Facets = [new(2, new TypeNode.Tv("method", 0), false)] }), method, physicalFrame: factoryFrame),
            "factory bound uses method rather than constructed owner binder");
        Reject(Pack(static (ref MessagePackWriter writer) => {
            writer.WriteMapHeader(1); writer.Write(11); writer.WriteMapHeader(4);
            writer.Write("kind"); writer.Write("factory"); writer.Write("facets"); writer.WriteArrayHeader(0);
            writer.Write("primary"); writer.Write(0); writer.Write("addresses"); writer.WriteArrayHeader(0);
        }), method, physical: new(0, 0, 0, true));
        Reject(Pack(static (ref MessagePackWriter writer) => {
            writer.WriteMapHeader(1); writer.Write(11); writer.WriteMapHeader(4);
            writer.Write("captured"); writer.Write(0); writer.Write("facets"); writer.WriteArrayHeader(0);
            writer.Write("primary"); writer.Write(0); writer.Write("kind"); writer.Write("unknown");
        }), method, physical: new(0, 0, 0, true));
    }

    private static MemberMetadata Roundtrip(MemberMetadata value, MemberMetadataTarget target) =>
        MemberMetadataCodec.Decode(TypeNodeCarrier.Codec, MemberMetadataCodec.Encode(value, target), target);

    private delegate void WriteBody(ref MessagePackWriter writer);
    private static byte[] Pack(WriteBody write) => BirCarrier.EncodeMetadata(write,
        static (ref MessagePackWriter writer, WriteBody body) => body(ref writer));

    private static void Reject(byte[] bytes, MemberMetadataTarget target, int arity = 2, MemberPhysicalFrame? physical = null)
    {
        try { _ = MemberMetadataCodec.Decode(TypeNodeCarrier.Codec, bytes, target, arity, physical); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException("malformed current member metadata was accepted");
    }

    private static void RequireReject(Action action, string test)
    {
        try { action(); }
        catch (FormatException) { return; }
        throw new InvalidOperationException("incorrect member metadata: " + test);
    }

    private static void Require(bool condition, string test)
    {
        if (!condition) throw new InvalidOperationException("incorrect member metadata: " + test);
    }
}
