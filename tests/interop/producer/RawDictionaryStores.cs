using System.Collections;
using System.Collections.Generic;
namespace RawDictionaryStores;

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

public class DerivedSplit<T> : SplitKeys<T> { }

public class SplitValues<T> : Dictionary<int, T>, IDictionary
{
    private readonly Hashtable raw = new();
    public object Raw(int key) => raw[key];
    object IDictionary.this[object key] { get => raw[key]; set => raw[key] = value; }
    bool IDictionary.Contains(object key) => raw.Contains(key);
    void IDictionary.Remove(object key) => raw.Remove(key);
    IDictionaryEnumerator IDictionary.GetEnumerator() => raw.GetEnumerator();
    int ICollection.Count => raw.Count;
}

public class DerivedKeys<T> : Dictionary<T, int> { }
