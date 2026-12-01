#nullable disable
using System;
using System.Collections;
using System.Collections.Generic;

namespace EqualityInterop;

public static class CurrentPeers
{
    public static HashSet<int> Set(int value) => new() { value };
    public static Dictionary<int, int> Map(int mapValue) => new() { [7] = mapValue };
}

public sealed class SelectedCursorState
{
    public int Opens, Reads, RawReads, Disposes;
    public bool ThrowOnCurrent;
}

public sealed class SelectedCurrentFailure : InvalidOperationException
{
    public SelectedCurrentFailure() : base("selected Current") { }
}

sealed class SelectedCursor<T>(IEnumerator<T> source, SelectedCursorState state) : IEnumerator<T>
{
    public T Current
    {
        get
        {
            state.Reads++;
            if (state.ThrowOnCurrent) throw new SelectedCurrentFailure();
            return source.Current;
        }
    }
    object IEnumerator.Current
    {
        get { state.RawReads++; throw new InvalidOperationException("raw Current"); }
    }
    public bool MoveNext() => source.MoveNext();
    public void Dispose() { state.Disposes++; source.Dispose(); }
    public void Reset() => throw new NotSupportedException();
}

public sealed class SplitCurrentSet : HashSet<int>, IEnumerable<int>
{
    public SelectedCursorState Cursor { get; } = new();
    IEnumerator<int> IEnumerable<int>.GetEnumerator()
    {
        Cursor.Opens++;
        return new SelectedCursor<int>(base.GetEnumerator(), Cursor);
    }
}

public sealed class SplitCurrentNullableSet : HashSet<string>, IEnumerable<string>
{
    public SelectedCursorState Cursor { get; } = new();
    public SplitCurrentNullableSet() { Add(null); Add("value"); }
    IEnumerator<string> IEnumerable<string>.GetEnumerator()
    {
        Cursor.Opens++;
        return new SelectedCursor<string>(base.GetEnumerator(), Cursor);
    }
}

public sealed class SplitCurrentMap : Dictionary<int, int>, IEnumerable<KeyValuePair<int, int>>
{
    public SelectedCursorState Cursor { get; } = new();
    IEnumerator<KeyValuePair<int, int>> IEnumerable<KeyValuePair<int, int>>.GetEnumerator()
    {
        Cursor.Opens++;
        return new SelectedCursor<KeyValuePair<int, int>>(base.GetEnumerator(), Cursor);
    }
}

public sealed class SplitCurrentNullableMap : Dictionary<int, string>, IEnumerable<KeyValuePair<int, string>>
{
    public SelectedCursorState Cursor { get; } = new();
    public SplitCurrentNullableMap() { Add(7, null); }
    IEnumerator<KeyValuePair<int, string>> IEnumerable<KeyValuePair<int, string>>.GetEnumerator()
    {
        Cursor.Opens++;
        return new SelectedCursor<KeyValuePair<int, string>>(base.GetEnumerator(), Cursor);
    }
}

// A legal reimplementation of the bound readonly surface, with a null key.
// Its public entry contract, not Dictionary's private storage, owns that value.
public sealed class SplitCurrentNullKeyMap : Dictionary<object, string>,
    IReadOnlyDictionary<object, string>, IEnumerable<KeyValuePair<object, string>>
{
    public SelectedCursorState Cursor { get; } = new();
    int IReadOnlyCollection<KeyValuePair<object, string>>.Count => 1;
    IEnumerable<object> IReadOnlyDictionary<object, string>.Keys => new object[] { null };
    IEnumerable<string> IReadOnlyDictionary<object, string>.Values => new[] { "null-value" };
    bool IReadOnlyDictionary<object, string>.ContainsKey(object key) => key == null
        ? throw new ArgumentNullException(nameof(key)) : false;
    string IReadOnlyDictionary<object, string>.this[object key] => key == null
        ? throw new ArgumentNullException(nameof(key)) : throw new KeyNotFoundException();
    IEnumerator<KeyValuePair<object, string>> IEnumerable<KeyValuePair<object, string>>.GetEnumerator()
    {
        Cursor.Opens++;
        return new SelectedCursor<KeyValuePair<object, string>>(
            new List<KeyValuePair<object, string>> { new(null, "null-value") }.GetEnumerator(), Cursor);
    }
}
