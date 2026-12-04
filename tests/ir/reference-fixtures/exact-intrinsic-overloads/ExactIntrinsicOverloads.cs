using System;
using System.Reflection;
using System.Runtime.CompilerServices;

[assembly: AssemblyMetadata("DotKt.Compiler", "metadata-v1")]

namespace DotKt.Runtime.CompilerServices
{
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
        void select(int value);
        void select(string value);
        void transform(int value);
        void transform<T>(int value);
    }

    [kotlin.clr.ClrTypeAlias("DotKt.Tests.IntrinsicPhysicalSlots")]
    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] { 0x81, 0, 1 })]
    public interface IntrinsicDerivedSurface : IntrinsicBaseSurface
    {
        [kotlin.clr.ClrIntrinsic("Numeric")]
        new void select(int value);

        [kotlin.clr.ClrIntrinsic("Text")]
        new void select(string value);

        [kotlin.clr.ClrIntrinsic("NonGeneric")]
        new void transform(int value);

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
        void select(T value);
        void select(string value);
    }

    [kotlin.clr.ClrTypeAlias("DotKt.Tests.GenericPhysicalSlots")]
    [DotKt.Runtime.CompilerServices.KotlinTypeMetadata("bir-msgpack/1", new byte[] { 0x81, 0, 1 })]
    public interface GenericDerivedSurface<T> : GenericBaseSurface<T>
    {
        [kotlin.clr.ClrIntrinsic("Value")]
        new void select(T value);

        [kotlin.clr.ClrIntrinsic("Text")]
        new void select(string value);
    }
}
