using System;
using System.Collections.Generic;

namespace NativeConversions
{
    public sealed class Source(int value)
    {
        public int Value => value;
        public static int Calls;
        public int ToInt32() => value + 10000;
        public static implicit operator List<string>(Source source) => ["value:" + source.Value];
        public static implicit operator List<int>(Source source) => [source.Value];
        public static implicit operator TargetDeclared(Source source) => new(source.Value + 40);
        public static implicit operator ValueTarget(Source source) => new(source.Value + 5);
        public static explicit operator Alpha.Target(Source source) => source.Value < 0
            ? throw new ConversionFailure() : new(source.Value + 1);
        public static explicit operator Beta.Target(Source source) => new(source.Value + 2);
        public static explicit operator Container.Nested(Source source) => new(source.Value + 3);
        public static explicit operator int[](Source source) => [source.Value];
        public static explicit operator int(Source source) { Calls++; return source.Value; }
        public static explicit operator int?(Source source) => source.Value == 0 ? null : source.Value;
        public static explicit operator checked int(Source source) => source.Value < 0
            ? throw new ConversionFailure() : source.Value + 100;
    }

    public sealed class TargetDeclared(int value)
    {
        public int Value => value;
        public static implicit operator TargetDeclared(Source source) => new(source.Value + 4);
    }

    public sealed class GenericSource<T>(T value)
    {
        public T Value => value;
        public static implicit operator GenericTarget<T>(GenericSource<T> source) => new(source.Value);
    }
    public sealed class GenericTarget<T>(T value) { public T Value => value; }
    public sealed unsafe class PointerSource
    {
        public static explicit operator int*(PointerSource source) => null;
    }
    public sealed class SpanSource
    {
        public static implicit operator ReadOnlySpan<int>(SpanSource source) => new int[] { 7, 8 };
        public static int Total(ReadOnlySpan<int> source)
        {
            int total = 0;
            foreach (int value in source) total += value;
            return total;
        }
    }
    public sealed class StackChoice<T> where T : allows ref struct
    {
        public static implicit operator T(StackChoice<T> source) => default;
    }
    public sealed class PairSource<A, B>(B value)
    {
        public B Value => value;
        public static implicit operator B(PairSource<A, B> source) => source.Value;
    }
    public sealed class ClosingChoice<A, B>(int tag)
    {
        public int Tag => tag;
        public static implicit operator ClosingChoice<A, B>(A value) => new(1);
        public static implicit operator ClosingChoice<A, B>(B value) => new(2);
    }
    public sealed class NamedSource(int value)
    {
        public int Value => value;
        public static explicit operator int(NamedSource target) => target.Value;
    }
    public readonly struct ReferenceSource(int value)
    {
        public int Value => value;
        public static explicit operator int(in ReferenceSource source) => source.Value;
    }
    public readonly struct ValueSource(int value)
    {
        public int Value => value;
        public static explicit operator int(ValueSource source) => source.Value;
    }
    public readonly struct ValueTarget(int value) { public int Value => value; }

    public sealed class Container
    {
        public sealed class Nested(int value) { public int Value => value; }
    }

    public sealed class CollisionSource(int value)
    {
        public int Value => value;
        public static explicit operator int(CollisionSource source) => source.Value;
        public static int op_Explicit(CollisionSource source, object target) => -991;
        public sealed class op_ExplicitTo_Type_System_Ns_Int32_From_Type_NativeConversions_Ns_CollisionSource { }
    }
    public sealed class ConversionFailure : Exception { }
}

namespace NativeConversions.Alpha
{
    public sealed class Target(int value) { public int Value => value; }
}
namespace NativeConversions.Beta
{
    public sealed class Target(int value) { public int Value => value; }
}
