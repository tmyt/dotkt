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

    [CompilerGenerated]
#if !COMPANION_EXTENSION_WRONG_TARGET && !COMPANION_EXTENSION_PROPERTY_TARGET
    [AttributeUsage(AttributeTargets.Method | AttributeTargets.Field
#if CONSTRUCTOR_COMPANION_EXTENSION || STATIC_CONSTRUCTOR_COMPANION_EXTENSION
        | AttributeTargets.Constructor
#endif
    )]
#endif
    public sealed class KotlinMemberMetadataAttribute(string version, byte[] content) : Attribute
    {
        public string Version { get; } = version;
        public byte[] Content { get; } = content;
#if NAMED_ARGUMENT_COMPANION_EXTENSION
        public int Extra { get; set; }
#endif
    }

}

namespace Fixture
{
#if COMPANION_EXTENSION_WRONG_TARGET
    [DotKt.Runtime.CompilerServices.KotlinMemberMetadata("bir-msgpack/1", new byte[] {
            128
        })]
    public sealed class WrongCompanionExtensionTarget;
#elif COMPANION_EXTENSION_PROPERTY_TARGET
    public sealed class WrongCompanionExtensionPropertyTarget
    {
        [DotKt.Runtime.CompilerServices.KotlinMemberMetadata("bir-msgpack/1", new byte[] {
            128
        })]
        public static int Value => 1;
    }
#elif SPECIAL_NAME_COMPANION_EXTENSION || NAMED_ARGUMENT_COMPANION_EXTENSION
    public sealed class Owner;

    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] { 0x81, 0, 3 })]
    public sealed class FileFacade
    {
        [DotKt.Runtime.CompilerServices.KotlinMemberMetadata("bir-msgpack/1", new byte[] {
#if SPECIAL_NAME_COMPANION_EXTENSION
            129,8,131,168,114,101,99,101,105,118,101,114,130,161,116,163,102,113,110,164,110,97,
            109,101,173,70,105,120,116,117,114,101,46,79,119,110,101,114,164,110,97,109,
            101,163,98,97,100,164,107,105,110,100,163,103,101,116
#else
            129,8,131,168,114,101,99,101,105,118,101,114,130,161,116,163,102,113,110,164,110,97,
            109,101,173,70,105,120,116,117,114,101,46,79,119,110,101,114,164,110,97,109,
            101,163,98,97,100,164,107,105,110,100,168,102,117,110,99,116,105,111,110
#endif
        }
#if NAMED_ARGUMENT_COMPANION_EXTENSION
        , Extra = 1
#endif
        )]
#if SPECIAL_NAME_COMPANION_EXTENSION
        public static FileFacade operator +(FileFacade left, FileFacade right) => left;
#else
        public static int Bad() => 1;
#endif
    }
#elif NON_FILE_COMPANION_EXTENSION_METHOD
    public sealed class Owner
    {
        [DotKt.Runtime.CompilerServices.KotlinMemberMetadata("bir-msgpack/1", new byte[] {
            129,8,131,168,114,101,99,101,105,118,101,114,130,161,116,163,102,113,110,164,110,97,
            109,101,173,70,105,120,116,117,114,101,46,79,119,110,101,114,164,110,97,109,
            101,163,98,97,100,164,107,105,110,100,168,102,117,110,99,116,105,111,110
        })]
        public static int Bad() => 1;
    }
#elif CONSTRUCTOR_COMPANION_EXTENSION || STATIC_CONSTRUCTOR_COMPANION_EXTENSION
    public sealed class Owner;

    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] { 0x81, 0, 3 })]
    public sealed class FileFacade
    {
        [DotKt.Runtime.CompilerServices.KotlinMemberMetadata("bir-msgpack/1", new byte[] {
            129,8,131,168,114,101,99,101,105,118,101,114,130,161,116,163,102,113,110,164,110,97,
            109,101,173,70,105,120,116,117,114,101,46,79,119,110,101,114,164,110,97,109,
            101,163,98,97,100,164,107,105,110,100,168,102,117,110,99,116,105,111,110
        })]
#if STATIC_CONSTRUCTOR_COMPANION_EXTENSION
        static FileFacade() { }
#else
        public FileFacade() { }
#endif
    }
#elif PARAMETERIZED_COMPANION_EXTENSION
    public sealed class Owner;

    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] { 0x81, 0, 3 })]
    public sealed class FileFacade
    {
        [DotKt.Runtime.CompilerServices.KotlinMemberMetadata("bir-msgpack/1", new byte[] {
            129,8,131,168,114,101,99,101,105,118,101,114,131,161,116,163,102,113,110,164,110,97,
            109,101,173,70,105,120,116,117,114,101,46,79,119,110,101,114,164,97,114,103,
            115,145,130,161,116,163,102,113,110,164,110,97,109,101,173,107,111,116,108,105,
            110,46,83,116,114,105,110,103,164,110,97,109,101,163,98,97,100,164,107,105,
            110,100,168,102,117,110,99,116,105,111,110
        })]
        public static int Bad() => 1;
    }
#elif DETACHED_PARTIAL_PROPERTY_MEMBER
    public sealed class Owner
    {
        [DotKt.Runtime.CompilerServices.KotlinMemberMetadata("bir-msgpack/1", new byte[] {
            0x81, 0x05, 0x81, 0xa4, (byte)'n', (byte)'a', (byte)'m', (byte)'e', 0xa1, (byte)'p'
        })]
        private static int Detached() => 1;
    }
#elif MALFORMED_PRIVATE_COMPANION_EXTENSION
    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] { 0x81, 0, 3 })]
    public sealed class FileFacade
    {
        [DotKt.Runtime.CompilerServices.KotlinMemberMetadata("bir-msgpack/1", new byte[] {
            128
        })]
        private static int Bad() => 1;
    }
#elif INSTANCE_COMPANION_EXTENSION_METHOD
    public sealed class Owner;

    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] { 0x81, 0, 3 })]
    public sealed class FileFacade
    {
        [DotKt.Runtime.CompilerServices.KotlinMemberMetadata("bir-msgpack/1", new byte[] {
            129,8,131,168,114,101,99,101,105,118,101,114,130,161,116,163,102,113,110,164,110,97,
            109,101,173,70,105,120,116,117,114,101,46,79,119,110,101,114,164,110,97,109,
            101,163,98,97,100,164,107,105,110,100,168,102,117,110,99,116,105,111,110
        })]
        public int Bad() => 1;
    }
#elif INSTANCE_COMPANION_EXTENSION_FIELD
    public sealed class Owner;

    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] { 0x81, 0, 3 })]
    public sealed class FileFacade
    {
        [DotKt.Runtime.CompilerServices.KotlinMemberMetadata("bir-msgpack/1", new byte[] {
            129,8,131,168,114,101,99,101,105,118,101,114,130,161,116,163,102,113,110,164,110,97,
            109,101,173,70,105,120,116,117,114,101,46,79,119,110,101,114,164,110,97,109,
            101,163,98,97,100,164,107,105,110,100,165,102,105,101,108,100
        })]
        public int Bad;
    }
#elif EXTRA_STATIC_CARRIER_PAYLOAD || INSTANCE_STATIC_CARRIER_MEMBER || NON_PUBLIC_STATIC_CARRIER || NON_GENERIC_STATIC_CARRIER
#if NON_GENERIC_STATIC_CARRIER
    public sealed class StaticOwner;
#else
    public sealed class StaticOwner<T>;
#endif

    [CompilerGenerated]
#if EXTRA_STATIC_CARRIER_PAYLOAD
    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] {
        129, 7, 130, 165, 111, 119, 110, 101, 114, 179, 70, 105, 120, 116, 117, 114, 101, 46, 83, 116, 97, 116,
        105, 99, 79, 119, 110, 101, 114, 170, 117, 110, 101, 120, 112, 101, 99, 116, 101, 100, 195
    })]
#else
    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] {
        129, 7, 129, 165, 111, 119, 110, 101, 114, 179, 70, 105, 120, 116, 117, 114, 101, 46, 83, 116, 97, 116,
        105, 99, 79, 119, 110, 101, 114
    })]
#endif
#if INSTANCE_STATIC_CARRIER_MEMBER
    public sealed class StaticCarrier
    {
        public int Bad() => 1;
    }
#elif NON_PUBLIC_STATIC_CARRIER
    internal static class StaticCarrier;
#else
    public static class StaticCarrier;
#endif
#elif GENERIC_OWNER_NESTED_CARRIER
    // A generic owner cannot host the single Kotlin companion singleton.
    [DotKt.Runtime.CompilerServices.KotlinCompanionInstance(typeof(GenericOwner<>.Carrier))]
    public class GenericOwner<T>
    {
        [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] {
            130, 1, 2, 6, 131, 165, 111, 119, 110, 101, 114, 180, 70, 105, 120, 116, 117, 114, 101, 46, 71, 101,
            110, 101, 114, 105, 99, 79, 119, 110, 101, 114, 164, 110, 97, 109, 101, 169, 67, 111, 109, 112, 97, 110,
            105, 111, 110, 170, 118, 105, 115, 105, 98, 105, 108, 105, 116, 121, 166, 112, 117, 98, 108, 105, 99
        })]
        public sealed class Carrier
        {
            public static readonly Carrier XINSTANCE = new();
        }
    }
#elif DUPLICATE_COMPANION_LINK
    // A source-private claim must still be validated before projection filters it.
    [DotKt.Runtime.CompilerServices.KotlinCompanionInstance(typeof(Carrier))]
    public class Owner<T>;
    [DotKt.Runtime.CompilerServices.KotlinCompanionInstance(typeof(Carrier))]
    public class OtherOwner<T>;
    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] {
        130, 1, 2, 6, 131, 165, 111, 119, 110, 101, 114, 173, 70, 105, 120, 116, 117, 114, 101, 46, 79, 119,
        110, 101, 114, 164, 110, 97, 109, 101, 169, 67, 111, 109, 112, 97, 110, 105, 111, 110, 170, 118, 105, 115,
        105, 98, 105, 108, 105, 116, 121, 167, 112, 114, 105, 118, 97, 116, 101
    })]
    public sealed class Carrier
    {
        public static readonly Carrier XINSTANCE = new();
    }
#elif RICH_ENUM_ORDER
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
#elif RICH_ENUM_MISSING_FIELD || RICH_ENUM_GENERIC_API || RICH_ENUM_MISSING_API || RICH_ENUM_MISSING_ENTRIES
    // A valid envelope can still name a missing or incompatible physical declaration.
#if !RICH_ENUM_MISSING_ENTRIES
    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] {
        0x81, 9, 0x91,
#if RICH_ENUM_MISSING_FIELD
        0x82, 0xa4, (byte)'n', (byte)'a', (byte)'m', (byte)'e', 0xa5, (byte)'F', (byte)'I', (byte)'R', (byte)'S', (byte)'T',
        0xa5, (byte)'f', (byte)'i', (byte)'e', (byte)'l', (byte)'d', 0xa7, (byte)'M', (byte)'I', (byte)'S', (byte)'S', (byte)'I', (byte)'N', (byte)'G',
#else
        0x81, 0xa4, (byte)'n', (byte)'a', (byte)'m', (byte)'e', 0xa5, (byte)'F', (byte)'I', (byte)'R', (byte)'S', (byte)'T',
#endif
    })]
#endif
#if !RICH_ENUM_MISSING_API
    [DotKt.Runtime.CompilerServices.KotlinEnumRuntimeApi("__name", "__ordinal", "values", "valueOf")]
#endif
    public class RichEnum
    {
        public static readonly RichEnum FIRST = new();
        public readonly string __name = "FIRST";
        public readonly int __ordinal;

        [CompilerGenerated]
#if RICH_ENUM_GENERIC_API
        public static RichEnum[] values<T>() => [FIRST];
#else
        public static RichEnum[] values() => [FIRST];
#endif
        [CompilerGenerated]
        public static RichEnum valueOf(string name) => FIRST;
    }
#else
#if WRONG_COMPANION_OWNER
    [DotKt.Runtime.CompilerServices.KotlinCompanionInstance(typeof(Owner.Carrier))]
    public class OtherOwner;
#elif !MISSING_COMPANION_LINK
    [DotKt.Runtime.CompilerServices.KotlinCompanionInstance(typeof(Owner.Carrier))]
#endif
    public class Owner
    {
        [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] {
            130, 1, 2, 6, 131, 165, 111, 119, 110, 101, 114, 173, 70, 105, 120, 116, 117, 114, 101, 46, 79, 119,
            110, 101, 114, 164, 110, 97, 109, 101, 169, 67, 111, 109, 112, 97, 110, 105, 111, 110, 170, 118, 105, 115,
            105, 98, 105, 108, 105, 116, 121, 166, 112, 117, 98, 108, 105, 99
        })]
#if NON_PUBLIC_CARRIER
        protected sealed class Carrier
#else
        public sealed class Carrier
#endif
        {
#if WRONG_COMPANION_SINGLETON
            public static readonly object XINSTANCE = new();
#else
            public static readonly Carrier XINSTANCE = new();
#endif
        }
    }
#endif
}
