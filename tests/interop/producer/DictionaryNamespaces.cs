using System.Collections;
using System.Collections.Generic;

// A namespace does not identify a framework type or the order of its generic parameters.
namespace System.Collections.Specialized;

public class Callbacks<T> : Dictionary<int, T> { }
public class Swapped<V, K> : Dictionary<K, V> { }
public class ObjectTable<T> : Hashtable { }

// IDictionary is implemented again over a store of its own, so its slots are plain objects.
public class SplitKeys<T> : Dictionary<T, int>, IDictionary
{
    private readonly Hashtable raw = new();
    public void Seed(object key) => raw.Add(key, 12);
    public bool Has(object key) => raw.Contains(key);
    object IDictionary.this[object key] { get => raw[key]; set => raw[key] = value; }
    bool IDictionary.Contains(object key) => raw.Contains(key);
    void IDictionary.Remove(object key) => raw.Remove(key);
    IDictionaryEnumerator IDictionary.GetEnumerator() => raw.GetEnumerator();
    int ICollection.Count => raw.Count;
}
