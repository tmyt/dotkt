#nullable enable
namespace DotKt.Bir;

// A nested type always follows the enclosing profile. Only the outer payload is framed.
public static class TypeNodeCarrier
{
    public static byte[] Encode(TypeNode value) => BirCarrier.EncodeBody(value, TypeNodeMessagePack.Write);
    public static TypeNode Decode(byte[] content) => BirCarrier.DecodeBody(content, TypeNodeMessagePack.Read);
}
