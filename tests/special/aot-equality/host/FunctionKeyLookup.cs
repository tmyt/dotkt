using System.Collections;
using Function = System.Func<object, object>;

// A raw dictionary call converts a function object when it reaches an implementation that a class inherits from
// Dictionary. An implementation of the class itself takes the object. The two have to stay distinguishable
// without rooted metadata.
static class FunctionKeyLookup
{
    public static void Check()
    {
        var derived = new DerivedKeys();
        if (!EqualityKt.storesFunctionKey(derived)) throw new Exception("Function key in a derived dictionary");
        var split = new SplitFunctionKeys();
        if (!EqualityKt.storesFunctionKey(split) || split.Converted)
            throw new Exception("Function key in a dictionary with raw methods of its own");
        Console.WriteLine("Function keys in derived dictionaries passed");
    }

    sealed class DerivedKeys : Dictionary<Function, int> { }

    sealed class SplitFunctionKeys : Dictionary<Function, int>, IDictionary
    {
        readonly Hashtable raw = new();
        public bool Converted { get; private set; }
        object See(object key) { Converted |= key is Delegate; return key; }
        object? IDictionary.this[object key] { get => raw[See(key)]; set => raw[See(key)] = value; }
        bool IDictionary.Contains(object key) => raw.Contains(See(key));
        void IDictionary.Remove(object key) => raw.Remove(See(key));
        int ICollection.Count => raw.Count;
    }
}
