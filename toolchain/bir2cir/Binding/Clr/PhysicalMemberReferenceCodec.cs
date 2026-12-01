using System.Text.Json;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Cir;
using MessagePack;

// An exact declaration operand is an opaque physical fact in the lowering
// graph. Its generic signature never belongs to an enclosing executable frame.
static class PhysicalMemberReferenceCodec
{
    internal static MemberRefNode Read(JsonNode source) => MemberRefNode.Read(source);
    internal static MemberRefNode Read(ref Utf8JsonReader reader)
        => JsonSerializer.Deserialize<MemberRefNode>(ref reader, AttributeJson.Options)
            ?? throw new FormatException();
    internal static void Write(Utf8JsonWriter writer, MemberRefNode value)
        => JsonSerializer.Serialize(writer, value, AttributeJson.Options);
    internal static JsonNode ToDom(MemberRefNode value) => value.Write();
    internal static MemberRefNode ReadMessagePack(ref MessagePackReader reader)
        => CirMessagePack.ReadMemberReference(ref reader);
    internal static void WriteMessagePack(ref MessagePackWriter writer, MemberRefNode value, int depth)
        => CirMessagePack.WriteMemberReference(ref writer, value, depth);
}
