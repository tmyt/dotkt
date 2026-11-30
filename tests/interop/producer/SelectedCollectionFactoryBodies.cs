using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace CollectionFactoryWitness;

// Invoke the retained shipping bodies, not a Kotlin marker-replacement call.
// The arguments are the same source/storage/native-element MethodSpec carried
// by a normal Kotlin call; E is deliberately independent of T and S.
public static class SelectedBodies
{
    public static T NullValue<T>() => default!;

    public static E First<T, S, E>(string factory, object element)
    {
        var values = Array.CreateInstance(typeof(S), 1);
        values.SetValue(element, 0);
        var declaration = Assembly.Load("DotKt.Stdlib")
            .GetType("kotlin.collections.CollectionsKt", true)!
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(method => method.Name == factory && method.IsGenericMethodDefinition
                && method.GetGenericArguments().Length == 3 && method.GetParameters().Length == 1);
        try
        {
            var list = (IReadOnlyList<E>)declaration.MakeGenericMethod(typeof(T), typeof(S), typeof(E)).Invoke(null, [values])!;
            return list[0];
        }
        catch (TargetInvocationException failure) when (failure.InnerException != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure.InnerException).Throw();
            throw;
        }
    }
}

public static class BuilderNativeContracts
{
    public static void ArrayElement(object original, object kotlinView, object element)
    {
        Require(ReferenceEquals(original, kotlinView), "exact array list view must preserve identity");
        Require(original is IReadOnlyList<int[]> read && ReferenceEquals(read[0], element), "exact read-only array element");
        Require(original is IList<int[]> list && list.IsReadOnly && ReferenceEquals(list[0], element), "exact array storage face");
    }

    public static void List(object original, IReadOnlyList<string> view)
    {
        Require(ReferenceEquals(original, view), "list view must retain the compatible original reference");
        Require(original is IList<string>, "readonly list must retain its native list storage face");
        var storage = (IList<string>)original;
        Require(storage.IsReadOnly, "list storage must advertise IsReadOnly");
        var before = view.ToArray();
        Blocked(() => storage.Add("added"), "ICollection.Add");
        Blocked(() => storage[0] = "changed", "IList setter");
        Require(view.SequenceEqual(before), "list original/view changed after rejected writes");
    }

    public static void Set(object original, IReadOnlyCollection<string> view)
    {
        Require(ReferenceEquals(original, view), "set view must retain the compatible original reference");
        Require(original is ICollection<string>, "readonly set must retain its native collection storage face");
        var storage = (ICollection<string>)original;
        Require(storage.IsReadOnly, "set storage must advertise IsReadOnly");
        var before = view.ToArray();
        Blocked(() => storage.Add("added"), "set ICollection.Add");
        if (original is ISet<string> set) Blocked(() => set.Add("added"), "ISet.Add");
        Require(view.Count == before.Length && new HashSet<string>(view).SetEquals(before), "set original/view changed after rejected writes");
    }

    public static void Map(object original, IReadOnlyDictionary<string, string> view)
    {
        Require(ReferenceEquals(original, view), "map view must retain the compatible original reference");
        Require(original is IDictionary<string, string>, "readonly map must retain its native dictionary storage face");
        var storage = (IDictionary<string, string>)original;
        var entries = (ICollection<KeyValuePair<string, string>>)storage;
        Require(entries.IsReadOnly, "dictionary entry storage must advertise IsReadOnly");
        var before = view.ToArray();
        var keys = storage.Keys;
        var values = storage.Values;
        Require(keys.IsReadOnly && values.IsReadOnly, "map key/value views must advertise IsReadOnly");
        Blocked(() => storage[before[0].Key] = "changed", "IDictionary setter");
        Blocked(() => keys.Remove(before[0].Key), "dictionary Keys.Remove");
        Blocked(() => values.Clear(), "dictionary Values.Clear");
        if (original is System.Collections.IDictionary raw)
        {
            Require(raw.IsReadOnly, "raw dictionary must advertise IsReadOnly");
            Blocked(() => raw[before[0].Key] = "changed", "raw IDictionary setter");
        }
        Require(view.SequenceEqual(before)
            && before.All(entry => storage.TryGetValue(entry.Key, out var value) && value == entry.Value),
            "map original/view changed after rejected writes");
        Require(keys.SequenceEqual(before.Select(entry => entry.Key))
            && values.SequenceEqual(before.Select(entry => entry.Value)), "retained map key/value views changed after rejected writes");
    }

    static void Blocked(Action mutation, string operation)
    {
        try { mutation(); }
        catch (NotSupportedException) { return; }
        throw new InvalidOperationException("Readonly builder result accepted " + operation);
    }

    static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
}

// Neither CompilerGenerated nor a raw IEnumerator surface licenses Kotlin's
// erased payload path. The selected native generic slots are authoritative.
[System.Runtime.CompilerServices.CompilerGenerated]
public sealed class SplitCopySource : IReadOnlyCollection<int>
{
    public int Count => 1;
    public int Enumerations { get; private set; }
    public int RawEnumerations { get; private set; }
    public int Reads { get; private set; }
    public int RawReads { get; private set; }
    public int Disposals { get; private set; }
    public IEnumerator<int> GetEnumerator() { Enumerations++; return new Cursor(this); }
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator()
    {
        RawEnumerations++;
        throw new InvalidOperationException("Native raw GetEnumerator was selected");
    }

    [System.Runtime.CompilerServices.CompilerGenerated]
    sealed class Cursor(SplitCopySource source) : IEnumerator<int>
    {
        bool moved;
        public int Current { get { source.Reads++; return 73; } }
        object System.Collections.IEnumerator.Current
        {
            get { source.RawReads++; return "not the selected int slot"; }
        }
        public bool MoveNext() { if (moved) return false; moved = true; return true; }
        public void Reset() => throw new NotSupportedException();
        public void Dispose() => source.Disposals++;
    }
}

// Array's ordinary Kotlin value and its native element witness differ. Both
// real CLR faces exist, so a copy must agree with the selected source operation.
public sealed class DualArrayCopySource : IReadOnlyCollection<Array>, IReadOnlyCollection<int[]>
{
    readonly Array ordinary = new[] { 31 };
    readonly int[] exact = [73];
    public int Count => 1;
    IEnumerator<Array> IEnumerable<Array>.GetEnumerator() { yield return ordinary; }
    IEnumerator<int[]> IEnumerable<int[]>.GetEnumerator() { yield return exact; }
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() =>
        ((IEnumerable<Array>)this).GetEnumerator();
}

public sealed class ExactCopySource<T> : ICollection<T>
{
    readonly T value;
    public ExactCopySource(T value) => this.value = value;
    public int Copies { get; private set; }
    public int Enumerations { get; private set; }
    public int Count => 1;
    public bool IsReadOnly => true;
    public void CopyTo(T[] array, int index) { Copies++; array[index] = value; }
    public IEnumerator<T> GetEnumerator() { Enumerations++; throw new InvalidOperationException("Exact native CopyTo path was lost"); }
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    public bool Contains(T item) => EqualityComparer<T>.Default.Equals(value, item);
    public void Add(T item) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public bool Remove(T item) => throw new NotSupportedException();
}
