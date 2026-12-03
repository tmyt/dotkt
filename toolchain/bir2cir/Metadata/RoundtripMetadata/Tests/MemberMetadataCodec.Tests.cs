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
    }

    private delegate void WriteBody(ref MessagePackWriter writer);
    private static byte[] Pack(WriteBody write) => BirCarrier.EncodeMetadata(write,
        static (ref MessagePackWriter writer, WriteBody body) => body(ref writer));

    private static void Reject(byte[] bytes, MemberMetadataTarget target, int arity = 2)
    {
        try { _ = MemberMetadataCodec.Decode(TypeNodeCarrier.Codec, bytes, target, arity); }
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
