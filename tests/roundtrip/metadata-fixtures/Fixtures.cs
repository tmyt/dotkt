using System;
using System.Reflection;
using System.Runtime.CompilerServices;

[assembly: AssemblyMetadata("DotKt.Compiler", "metadata-v1")]

namespace DotKt.Runtime.CompilerServices
{
    [CompilerGenerated]
    public sealed class KotlinTypeMetadataAttribute(string codec, byte[] content) : Attribute
    {
        public string Codec { get; } = codec;
        public byte[] Content { get; } = content;
    }

    [CompilerGenerated]
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class KotlinCompanionInstanceAttribute(Type carrier) : Attribute
    {
        public Type Carrier { get; } = carrier;
    }
    [CompilerGenerated]
    [AttributeUsage(AttributeTargets.Class)]
    public sealed class KotlinEnumRuntimeApiAttribute(string name, string ordinal, string values, string valueOf) : Attribute
    {
        public string Name { get; } = name;
        public string Ordinal { get; } = ordinal;
        public string Values { get; } = values;
        public string ValueOf { get; } = valueOf;
    }
}

namespace Fixture
{
#if RICH_ENUM_ORDER
    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] {
        0x81, 9, 0x92,
        0x82, 0xa4, (byte)'n', (byte)'a', (byte)'m', (byte)'e', 0xa6, (byte)'S', (byte)'E', (byte)'C', (byte)'O', (byte)'N', (byte)'D',
        0xa5, (byte)'f', (byte)'i', (byte)'e', (byte)'l', (byte)'d', 0xa7, (byte)'S', (byte)'l', (byte)'o', (byte)'t', (byte)'T', (byte)'w', (byte)'o',
        0x81, 0xa4, (byte)'n', (byte)'a', (byte)'m', (byte)'e', 0xa5, (byte)'F', (byte)'I', (byte)'R', (byte)'S', (byte)'T',
    })]
    [DotKt.Runtime.CompilerServices.KotlinEnumRuntimeApi("CaseName", "CaseIndex", "Cases", "ParseCase")]
    public sealed class OrderedRichEnum
    {
        // The physical order intentionally differs from Kotlin's order.
        public static readonly OrderedRichEnum FIRST = new("FIRST", 1);
        public static readonly OrderedRichEnum SlotTwo = new("SECOND", 0);
        public readonly string CaseName;
        public readonly int CaseIndex;
        private OrderedRichEnum(string name, int index) => (CaseName, CaseIndex) = (name, index);
        [CompilerGenerated] public static OrderedRichEnum[] Cases() => [SlotTwo, FIRST];
        [CompilerGenerated] public static OrderedRichEnum ParseCase(string name) =>
            name == "SECOND" ? SlotTwo : name == "FIRST" ? FIRST : throw new ArgumentException(name);
        public static int values(int unused) => -1;
    }
#else
    [DotKt.Runtime.CompilerServices.KotlinCompanionInstance(typeof(Owner.Carrier))]
    public class Owner
    {
        [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] {
            130, 1, 2, 6, 131, 165, 111, 119, 110, 101, 114, 173, 70, 105, 120, 116, 117, 114, 101, 46, 79, 119,
            110, 101, 114, 164, 110, 97, 109, 101, 169, 67, 111, 109, 112, 97, 110, 105, 111, 110, 170, 118, 105, 115,
            105, 98, 105, 108, 105, 116, 121, 166, 112, 117, 98, 108, 105, 99
        })]
        public sealed class Carrier
        {
            public static readonly Carrier XINSTANCE = new();
        }
    }
#endif
}
