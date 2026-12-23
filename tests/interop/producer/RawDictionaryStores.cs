using System.Collections;
using System.Collections.Generic;
namespace RawDictionaryStores;

public class DerivedSplit<T> : System.Collections.Specialized.SplitKeys<T> { }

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

// Only the lookup is implemented again. The other members are still those of Dictionary.
public class SplitLookup<T> : Dictionary<T, int>, IDictionary
{
    public readonly ArrayList Asked = new();
    bool IDictionary.Contains(object key) { Asked.Add(key); return false; }
}

public class DerivedKeys<T> : Dictionary<T, int> { }
