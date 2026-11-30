using System;
using System.Collections.Generic;

namespace CollectionFactoryWitness;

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
