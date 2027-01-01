using System;

namespace ByRefLikeInterop;

// A plain user-defined `ref struct` — byref-like WITHOUT being Span/ReadOnlySpan, so a consumer that recognized
// byref-like-ness by type NAME would miss it. The CLR forbids a value of it as the type of an instance field of a
// non-byref-like type, which is what a coroutine state machine's spill slot is.
public ref struct Tally
{
    public int V;
    public Tally(int v) { V = v; }
}

public ref struct ScopeCollisionTicket { }

// Legal same-stem CLR declarations with different generic arity. The generic declaration is byref-like; the
// non-generic declaration is an ordinary heap class and may therefore live in a coroutine state-machine field.
public sealed class StorageCollision
{
    public StorageCollision(int value) => Value = value;
    public int Value { get; }
}

public ref struct StorageCollision<T>
{
    public T Value;
    public StorageCollision(T value) => Value = value;
}

public sealed class SegmentStorageOuter<T>
{
    public ref struct Leaf<U>
    {
        public U Value;
        public Leaf(U value) => Value = value;
    }
}

public sealed class SegmentStorageOuter
{
    public sealed class Leaf<T, U>
    {
        public Leaf(int value) => Value = value;
        public int Value { get; }
    }
}

public static class ByRefLikeApi
{
    public static int ReadStack(IValueRelay relay) => relay.Read(new StackValue(11));
    public static int ReadHeap(IValueRelay relay) => relay.Read(new HeapValue(7), 3);
    public static RelayResult MakeStack(IStackFactory factory) => factory.Make<StackValue>();
    public static int ReadKeyed(KeyedRelay<int> relay)
    {
        int key = 2;
        return relay.Read(new StackValue(7), in key) + relay.Read(new HeapValue(11), "abc");
    }

    public static Tally MakeTally(int v) => new Tally(v);
    public static int ReadTally(Tally t) => t.V;
    public static ScopeCollisionTicket MakeScopeCollisionTicket(int value) => default;

    // A BCL byref-like arriving through an ordinary .NET signature (no `stackBuffer` involved, so it is usable
    // inside a suspend body).
    public static ReadOnlySpan<char> Chars(string s) => s.AsSpan();
    public static int CharsLength(ReadOnlySpan<char> s) => s.Length;

    // `System.Span<T>`, which dll2klib surfaces as the kotc INTRINSIC `kotlin.clr.Span<T>` rather than as an
    // projected metadata record — the one byref-like spelling that cannot come from the metadata flag.
    public static Span<int> MakeSpan(int[] a) => a.AsSpan();
    public static int SpanLength(Span<int> s) => s.Length;
    public static Span<T> MakeGenericSpan<T>(T[] values) => values.AsSpan();
    public static int GenericSpanLength<T>(Span<T> span) => span.Length;
}

public interface IRelayValue { int Read(); }
public interface IValueRelay
{
    int Read<T>(T value) where T : IRelayValue, allows ref struct;
    int Read<T>(T value, int offset) where T : IRelayValue;
}
readonly ref struct StackValue(int value) : IRelayValue { public int Read() => value; }
sealed class HeapValue(int value) : IRelayValue { public int Read() => value; }

public class RelayResult { public int Tag; }
public sealed class SpecificRelayResult : RelayResult {}
public interface IStackFactory { SpecificRelayResult Make<T>() where T : allows ref struct; }
public abstract class StackFactoryBase
{
    public abstract SpecificRelayResult Make<T>() where T : allows ref struct;
}
public class NativeStackFactory
{
    public SpecificRelayResult Make<T>() where T : allows ref struct => new() { Tag = 23 };
}
internal interface IHiddenStackDefault : IStackFactory
{
    SpecificRelayResult IStackFactory.Make<T>() => new() { Tag = 37 };
}
public class NativeHiddenStackFactory : IHiddenStackDefault { }
public class NativeHeapFactory
{
    public virtual SpecificRelayResult Make<T>() => new() { Tag = 29 };
}
public interface IReferenceFactory { SpecificRelayResult Make<T>() where T : class; }
public interface IReabstractReferenceFactory : IReferenceFactory { abstract SpecificRelayResult IReferenceFactory.Make<T>(); }
public interface IDerivedReferenceFactory : IReabstractReferenceFactory { }
public interface IPlainFactory { SpecificRelayResult Make<T>(); }
public class ReferenceFactoryBase { public virtual SpecificRelayResult Make<T>() where T : class => new() { Tag = 41 }; }
#nullable enable
public class FactoryBox<T> { public int Tag; }
public interface IBoxFactory { FactoryBox<T?> Box<T>() where T : class; }
public class BoxFactoryBase { public virtual FactoryBox<T?> Box<T>() where T : class => new() { Tag = 47 }; }
#nullable restore
public abstract class KeyedRelay<K>
{
    // A virtual `in` parameter carries a required modifier in the native slot.
    public abstract int Read<T>(T value, in K key) where T : IRelayValue, allows ref struct;
    public abstract int Read<T>(T value, string key) where T : IRelayValue;
}
