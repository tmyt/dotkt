using System;
using System.Reflection;
using System.Runtime.CompilerServices;

[assembly: AssemblyMetadata("DotKt.Compiler", "metadata-v1")]
// The fixture binder fills the envelope and the nine labelled MethodDef
// operands after the C# compiler assigns their actual tokens.
[assembly: DotKt.Runtime.CompilerServices.KotlinMetadata("klib-metadata/1", new byte[] {
    0,0,0,0,0,0,
    0,0,0,0, 0,0,0,0, 0,0,0,0,
    0,0,0,0, 0,0,0,0, 0,0,0,0,
    0,0,0,0, 0,0,0,0, 0,0,0,0,
})]

namespace DotKt.Runtime.CompilerServices
{
    [CompilerGenerated]
    internal sealed class KotlinMetadataAttribute(string codec, byte[] content) : Attribute
    {
        public string Codec { get; } = codec;
        public byte[] Content { get; } = content;
    }

    [CompilerGenerated]
    internal sealed class KotlinDotKtAbiAttribute(string codec, byte[] content) : Attribute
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
    [DotKt.Runtime.CompilerServices.KotlinDotKtAbi("dotkt-abi/1", new byte[] { 0x81, 0, 1 })]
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

    [DotKt.Runtime.CompilerServices.KotlinDotKtAbi("dotkt-abi/1", new byte[] { 0x81, 0, 1 })]
    public interface IntrinsicBaseSurface
    {
        [System.ComponentModel.Description("G")]
        void select(int value);
        [System.ComponentModel.Description("H")]
        void select(string value);
        void transform(int value);
        void transform<T>(int value);
    }

    [kotlin.clr.ClrTypeAlias("DotKt.Tests.IntrinsicPhysicalSlots", "DotKt.Tests.ExactIntrinsicOverloads")]
    [DotKt.Runtime.CompilerServices.KotlinDotKtAbi("dotkt-abi/1", new byte[] { 0x81, 0, 1 })]
    public interface IntrinsicDerivedSurface : IntrinsicBaseSurface
    {
        [System.ComponentModel.Description("A")]
        [kotlin.clr.ClrIntrinsic("Numeric")]
        new void select(int value);

        [System.ComponentModel.Description("B")]
        [kotlin.clr.ClrIntrinsic("Text")]
        new void select(string value);

        [System.ComponentModel.Description("C")]
        [kotlin.clr.ClrIntrinsic("NonGeneric")]
        new void transform(int value);

        [System.ComponentModel.Description("D")]
        [kotlin.clr.ClrIntrinsic("Generic")]
        new void transform<T>(int value);
    }

    [DotKt.Runtime.CompilerServices.KotlinDotKtAbi("dotkt-abi/1", new byte[] { 0x81, 0, 1 })]
    public interface GenericPhysicalSlots<T> : GenericBaseSurface<T>
    {
        void Value(T value);

        // Keeps a wrong unclosed-owner selection resolvable, just like Numeric(String) above.
        void Text(string value);
    }

    [DotKt.Runtime.CompilerServices.KotlinDotKtAbi("dotkt-abi/1", new byte[] { 0x81, 0, 1 })]
    public interface GenericBaseSurface<T>
    {
        [System.ComponentModel.Description("I")]
        void select(T value);
        void select(string value);
    }

    [kotlin.clr.ClrTypeAlias("DotKt.Tests.GenericPhysicalSlots", "DotKt.Tests.ExactIntrinsicOverloads")]
    [DotKt.Runtime.CompilerServices.KotlinDotKtAbi("dotkt-abi/1", new byte[] { 0x81, 0, 1 })]
    public interface GenericDerivedSurface<T> : GenericBaseSurface<T>
    {
        [System.ComponentModel.Description("E")]
        [kotlin.clr.ClrIntrinsic("Value")]
        new void select(T value);

        [System.ComponentModel.Description("F")]
        [kotlin.clr.ClrIntrinsic("Text")]
        new void select(string value);
    }
}
