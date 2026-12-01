using System;
using System.Collections.Generic;

namespace CollectionFactoryWitness;

public static class CollectionCopyInputs
{
    public static T NullValue<T>() => default!;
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
