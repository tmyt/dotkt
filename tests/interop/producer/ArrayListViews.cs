using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace ArrayListViews;

public static class NativeArrayWrites
{
    public static int[] Integers() => [1, 2, 1];
    public static string[] Strings() => ["first", "middle", "first"];
    public static TimeSpan[] Durations() => [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1)];
    public static void Write<T>(T[] values, T value) { values[0] = value; values[2] = value; }
    public static void WriteInts(int[] values, int value) { values[0] = value; values[2] = value; }
    public static T First<T>(IReadOnlyList<T> values) => values[0];
    public static IReadOnlyList<T> EchoList<T>(IReadOnlyList<T> values) => values;
    public static IReadOnlyCollection<T> EchoCollection<T>(IReadOnlyCollection<T> values) => values;
    public static IReadOnlyCollection<int?> EchoNullableCollection(IReadOnlyCollection<int?> values) => values;
    public static IReadOnlyCollection<int?> OtherNullableCollection(IReadOnlyCollection<int?> values) => new int?[] { 17, null };
    public static IReadOnlyCollection<int?> OtherNullableSet() => new HashSet<int?> { 17 };
    private static int nullableReads;
    public static void ResetNullableReads() => nullableReads = 0;
    public static int NullableReads() => nullableReads;
    public static IReadOnlyCollection<int?> ReadNullableCollection(IReadOnlyCollection<int?> values, bool echo)
    {
        nullableReads++;
        return echo ? values : new int?[] { 17, null };
    }
#nullable enable annotations
    public static IReadOnlyCollection<int?>? ReadMaybeNullableCollection(IReadOnlyCollection<int?> values, int kind)
    {
        nullableReads++;
        return kind == 0 ? values : kind == 1 ? new int?[] { 17, null } : null;
    }
#nullable restore annotations
    private static IReadOnlyCollection<int?> savedNullableView;
    public static void SaveNullableView(IReadOnlyCollection<int?> value) => savedNullableView = value;
    public static bool SameSavedNullableView(IReadOnlyCollection<int?> value) => ReferenceEquals(savedNullableView, value);
    public static bool SameSavedNullableObject(object value) => ReferenceEquals(savedNullableView, value);
    public static bool SameNullableView(IReadOnlyCollection<int?> first, IReadOnlyCollection<int?> second) => ReferenceEquals(first, second);
    public static bool SameNullableEnumerable(IEnumerable<int?> first, IEnumerable<int?> second) => ReferenceEquals(first, second);
    public static int? FirstNullable(IReadOnlyList<int?> values) => values[0];
    public static bool EmptyNullableNativeEnumeration(IReadOnlyCollection<int?> values)
    {
        using var enumerator = values.GetEnumerator();
        var raw = ((System.Collections.IEnumerable)values).GetEnumerator();
        try { return values.Count == 0 && !enumerator.MoveNext() && !raw.MoveNext(); }
        finally { (raw as IDisposable)?.Dispose(); }
    }
    // Invoke the selected source bodies: consumer factory markers deliberately
    // remain enabled while the independent native-view boundary is established.
    public static object SourceEmptyList() => SourceFactoryBody("kotlin.collections.CollectionsKt", "emptyList");
    public static object SourceEmptySet() => SourceFactoryBody("kotlin.collections.SetsKt", "emptySet");
    private static object SourceFactoryBody(string owner, string method) => Assembly.Load("DotKt.Stdlib")
        .GetType(owner, throwOnError: true)!.GetMethods(BindingFlags.Public | BindingFlags.Static)
        .Single(candidate => candidate.Name == method && candidate.IsGenericMethodDefinition
            && candidate.GetGenericArguments().Length == 1 && candidate.GetParameters().Length == 0)
        .MakeGenericMethod(typeof(int)).Invoke(null, null)!;
    public static bool EmptyNativeEnumeration<T>(IReadOnlyCollection<T> values)
    {
        using var enumerator = values.GetEnumerator();
        var raw = ((System.Collections.IEnumerable)values).GetEnumerator();
        try { return values.Count == 0 && !enumerator.MoveNext() && !raw.MoveNext(); }
        finally { (raw as IDisposable)?.Dispose(); }
    }
    public static bool Same(object first, object second) => ReferenceEquals(first, second);
    public static T Identity<T>(T value) => value;
    public static object SourceViewForWitness(object value, int witness) => Assembly.Load("DotKt.Stdlib")
        .GetType("DotKt.Runtime.CompilerServices.StarProjectionRuntimeKt", throwOnError: true)!
        .GetMethod("kotlinCollectionSourceValue", BindingFlags.Public | BindingFlags.Static)!.Invoke(null, [value, witness])!;
    public static bool SameList<T>(object first, IReadOnlyList<T> second) => ReferenceEquals(first, second);
    public static bool ReplaceListAndObserve(ref IReadOnlyList<int> slot, IReadOnlyList<int> replacement, Action callback)
    {
        slot = replacement;
        callback();
        return ReferenceEquals(slot, replacement);
    }
    public static bool InitializeListAndObserve(out IReadOnlyList<int> slot, IReadOnlyList<int> replacement, Action callback)
    {
        slot = replacement;
        callback();
        return ReferenceEquals(slot, replacement);
    }
    public static int Sum(IReadOnlyList<int> values)
    {
        if (values.Count != 3) throw new InvalidOperationException("Unexpected view size");
        int total = 0;
        foreach (int value in values) total += value;
        return total;
    }
}
