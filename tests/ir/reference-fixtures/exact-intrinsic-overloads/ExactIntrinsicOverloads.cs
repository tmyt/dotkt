using System;
using System.Reflection;
using System.Runtime.CompilerServices;

[assembly: AssemblyMetadata("DotKt.Compiler", "metadata-v1")]

namespace DotKt.Runtime.CompilerServices
{
    [CompilerGenerated]
    internal sealed class KotlinDeclarationIdentityAttribute(string codec, byte[] content) : Attribute
    {
        public string Codec { get; } = codec;
        public byte[] Content { get; } = content;
    }

    [CompilerGenerated]
    internal sealed class KotlinTypeMetadataAttribute(string codec, byte[] content) : Attribute
    {
        public string Codec { get; } = codec;
        public byte[] Content { get; } = content;
    }
}

namespace DotKt.Tests
{
    // This assembly is a compiler-owned reference-metadata fixture, not a supported user-authored annotation use.
    // It consumes the compiler stdlib's actual binding-annotation definitions and states which TypeDefs own
    // Kotlin ABI, as a current compiler-authored reference does.
    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] { 0x81, 0, 1 })]
    public interface IntrinsicPhysicalSlots : IntrinsicBaseSurface
    {
        void Numeric(int value);

        // A wrong name-only selection for select(String) must remain resolvable, so the regression cannot pass merely
        // because later CLR slot lookup rejects the mismatched Numeric(Int32) signature and tries another override edge.
        void Numeric(string value);

        void Text(string value);

        void NonGeneric(int value);

        void Generic<T>(int value);
    }

    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] { 0x81, 0, 1 })]
    public interface IntrinsicBaseSurface
    {
        [DotKt.Runtime.CompilerServices.KotlinDeclarationIdentity("bir-msgpack/1", new byte[] { 0x81, 0, 0xa1, (byte)'G' })]
        void select(int value);
        [DotKt.Runtime.CompilerServices.KotlinDeclarationIdentity("bir-msgpack/1", new byte[] { 0x81, 0, 0xa1, (byte)'H' })]
        void select(string value);
        void transform(int value);
        void transform<T>(int value);
    }

    [kotlin.clr.ClrTypeAlias("DotKt.Tests.IntrinsicPhysicalSlots", "DotKt.Tests.ExactIntrinsicOverloads")]
    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] { 0x81, 0, 1 })]
    public interface IntrinsicDerivedSurface : IntrinsicBaseSurface
    {
        // MessagePack { 0: id }, where key zero is the compiler's declaration ID.
        [DotKt.Runtime.CompilerServices.KotlinDeclarationIdentity("bir-msgpack/1", new byte[] { 0x81, 0, 0xa1, (byte)'A' })]
        [kotlin.clr.ClrIntrinsic("Numeric")]
        new void select(int value);

        [DotKt.Runtime.CompilerServices.KotlinDeclarationIdentity("bir-msgpack/1", new byte[] { 0x81, 0, 0xa1, (byte)'B' })]
        [kotlin.clr.ClrIntrinsic("Text")]
        new void select(string value);

        [DotKt.Runtime.CompilerServices.KotlinDeclarationIdentity("bir-msgpack/1", new byte[] { 0x81, 0, 0xa1, (byte)'C' })]
        [kotlin.clr.ClrIntrinsic("NonGeneric")]
        new void transform(int value);

        [DotKt.Runtime.CompilerServices.KotlinDeclarationIdentity("bir-msgpack/1", new byte[] { 0x81, 0, 0xa1, (byte)'D' })]
        [kotlin.clr.ClrIntrinsic("Generic")]
        new void transform<T>(int value);
    }

    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] { 0x81, 0, 1 })]
    public interface GenericPhysicalSlots<T> : GenericBaseSurface<T>
    {
        void Value(T value);

        // Keeps a wrong unclosed-owner selection resolvable, just like Numeric(String) above.
        void Text(string value);
    }

    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] { 0x81, 0, 1 })]
    public interface GenericBaseSurface<T>
    {
        [DotKt.Runtime.CompilerServices.KotlinDeclarationIdentity("bir-msgpack/1", new byte[] { 0x81, 0, 0xa1, (byte)'I' })]
        void select(T value);
        void select(string value);
    }

    [kotlin.clr.ClrTypeAlias("DotKt.Tests.GenericPhysicalSlots", "DotKt.Tests.ExactIntrinsicOverloads")]
    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] { 0x81, 0, 1 })]
    public interface GenericDerivedSurface<T> : GenericBaseSurface<T>
    {
        [DotKt.Runtime.CompilerServices.KotlinDeclarationIdentity("bir-msgpack/1", new byte[] { 0x81, 0, 0xa1, (byte)'E' })]
        [kotlin.clr.ClrIntrinsic("Value")]
        new void select(T value);

        [DotKt.Runtime.CompilerServices.KotlinDeclarationIdentity("bir-msgpack/1", new byte[] { 0x81, 0, 0xa1, (byte)'F' })]
        [kotlin.clr.ClrIntrinsic("Text")]
        new void select(string value);
    }
}
