using System;

namespace GenericValueInterop;

public sealed class ObservedClassLookup : roundtrip.kclassvalues.ClassLookup
{
    public override string typeName<T>(object key) => typeof(T).FullName!;
    public override string presentName<T>(object key) => typeof(T).FullName!;
    private Array values = Array.Empty<object>();
    public void UseValues(object array) => values = (Array)array;
    public override Array emptyValues<T>(object key) => values;
    public static bool NullableComponents(roundtrip.kclassvalues.ClassLookup lookup, object intKey, object stringKey) =>
        lookup.emptyValues<int>(intKey) is object[] { Length: 1 } ints && ints.GetType() == typeof(object[]) && ints[0] is null
        && lookup.emptyValues<string>(stringKey) is string[] { Length: 1 } strings && strings[0] is null;
    public static string RuntimeTypeName(object value) => value.GetType().FullName!;
}

public sealed class ClrLookup : roundtrip.kclassvalues.LookupOwner<int, string>, roundtrip.kclassvalues.LookupBoth
{
    public override Array lookup<T>(string key) => new T[key.Length];
    public Array produce<T>() => Array.Empty<T>();
    public static bool Verify()
    {
        var client = new ClrLookup();
        roundtrip.kclassvalues.LookupOwner<int, string> owner = client;
        object?[] numbers = [42];
        string?[] words = ["ok"];
        return ((roundtrip.kclassvalues.LookupLeft)client).produce<string>() is string[] { Length: 0 }
            && ((roundtrip.kclassvalues.LookupRight)client).produce<Uri>() is Uri[] { Length: 0 }
            && owner.lookup<string>("key") is string[] { Length: 3 }
            && owner.choose<string, int>(words, numbers) is object[] { Length: 1 } xs && xs[0] is 42 && words[0] is null
            && owner.choose<int, string>(numbers, words) is string[] { Length: 1 } ys && ys[0] is null && numbers[0] is null;
    }
}

public static class GenericFrameApi
{
    public static bool IsStringConstruction<T>() =>
        typeof(T).IsGenericType && Array.Exists(typeof(T).GetGenericArguments(), type => type == typeof(string));

    public static T ReplaceAndObserve<T>(ref T first, ref T second, T replacement)
    {
        first = replacement;
        if (!ReferenceEquals(second, replacement))
            throw new InvalidOperationException("The two managed references must alias the same location.");
        return second;
    }

    public static T SetAndObserve<T>(ref T first, out T second, T replacement)
    {
        second = replacement;
        if (!System.Collections.Generic.EqualityComparer<T>.Default.Equals(first, replacement))
            throw new InvalidOperationException("The ref and out arguments must alias the same location.");
        return first;
    }

    public static ref T Reference<T>(ref T value) => ref value;
}

public sealed class NativeCell<T>(T value)
{
    public T Value { get; } = value;
    public T Read() => Value;
}

public interface NativeValueEcho
{
    T Echo<T>(T value);
}

public sealed class NativeRefCtor<T>
{
    public NativeRefCtor(ref T value, T replacement) => value = replacement;
}

public interface NativeBoundedValueEcho
{
    T Echo<T>(T value) where T : roundtrip.constructorcarrier.BoundCounter<int>;
}

public struct NativeBoundCounter : roundtrip.constructorcarrier.BoundCounter<int>, IComparable<NativeBoundCounter>
{
    int value;
    public NativeBoundCounter(int initial) => value = initial;
    public void increment() => value++;
    public int count() => value;
    public int CompareTo(NativeBoundCounter other) => value.CompareTo(other.value);
}
