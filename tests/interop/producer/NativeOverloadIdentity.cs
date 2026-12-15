namespace NativeOverloadIdentity;

public static class Selection
{
    public static string Last;
}

public interface ISlot<T>
{
    T Echo<U>(T value, U marker) where U : class { Selection.Last = "owner"; return value; }
    string Echo<U>(int value, U marker) where U : class { Selection.Last = "int"; return "int-overload"; }
    T Plain(T value) => value;
    string Plain(int value) => "plain-int-overload";
    T Optional<U>(T value, string marker = "owner-default") where U : class => value;
    string Optional<U>(int value, string marker = "int-default") where U : class => marker;
}

public interface IReverseSlot<T>
{
    string Echo<U>(int value, U marker) where U : class { Selection.Last = "reverse-int"; return "reverse-int-overload"; }
    T Echo<U>(T value, U marker) where U : class { Selection.Last = "reverse-owner"; return value; }
    string Plain(int value) => "reverse-plain-int-overload";
    T Plain(T value) => value;
    string Optional<U>(int value, string marker = "reverse-int-default") where U : class => marker;
    T Optional<U>(T value, string marker = "reverse-owner-default") where U : class => value;
}

public class ClassSlot<T>
{
    public T Echo<U>(T value, U marker) where U : class => value;
    public string Echo<U>(int value, U marker) where U : class => "class-int-overload";
}

public interface IIndexedSlot<T>
{
    T this[T value] => value;
    string this[int value] => "int-indexer";
}

public interface IReverseIndexedSlot<T>
{
    string this[int value] => "reverse-int-indexer";
    T this[T value] => value;
}

public interface ICompletedSlot<T>
{
    T Mirror(T value);
    T GenericMirror<U>(T value, U marker) where U : class;
    T Defaulted(T value, int repeat = 1);
}

internal interface IHiddenCompletedSlot<T> : ICompletedSlot<T>
{
    T ICompletedSlot<T>.Mirror(T value) => value;
    T ICompletedSlot<T>.GenericMirror<U>(T value, U marker) => value;
    T ICompletedSlot<T>.Defaulted(T value, int repeat) => repeat == 1 ? value : default!;
}

public sealed class CompletedSlot : IHiddenCompletedSlot<string> { }
public sealed class GenericCompletedSlot<A, B> : IHiddenCompletedSlot<B> { }
public sealed class DualCompletedSlot : IHiddenCompletedSlot<string>, IHiddenCompletedSlot<long> { }

public interface IDefaultRead<T> { T Read(T value, T fallback = default) => fallback; }
public sealed class DualDefaultRead : IDefaultRead<int>, IDefaultRead<string> { }

public interface ICompletedProperty<T> { T ItemValue { get; set; } }
public interface ICompletedIndexer<T> { T this[T key] { get; set; } }
internal static class AccessorStorage<T> { internal static T Value = default!; }
internal interface IHiddenCompletedProperty<T> : ICompletedProperty<T>
{
    T ICompletedProperty<T>.ItemValue
    {
        get => AccessorStorage<T>.Value;
        set => AccessorStorage<T>.Value = value;
    }
}
internal interface IHiddenCompletedIndexer<T> : ICompletedIndexer<T>
{
    T ICompletedIndexer<T>.this[T key]
    {
        get => AccessorStorage<T>.Value;
        set => AccessorStorage<T>.Value = value;
    }
}
public sealed class CompletedProperty<A, B> : IHiddenCompletedProperty<B> { }
public sealed class DualCompletedIndexer : IHiddenCompletedIndexer<string>, IHiddenCompletedIndexer<long> { }
