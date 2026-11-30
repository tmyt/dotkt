using System;
using System.Collections;
using System.Collections.Generic;

// Shared by the JIT test and the existing NativeAOT dispatch acceptance executable.
static class ListGetDispatchChecks
{
    public static void Run()
    {
        NativeListGetKt.checkErasedListGetFaces();
        var inherited = new Inherited();
        Equal("source", NativeListGetKt.listGetStar(inherited, 0));
        Equal(1, inherited.getCalls());
        try { NativeListGetKt.listGetStar(inherited, 1); throw new Exception("Missing source exception"); }
        catch (ArgumentException failure) { Equal("source index", failure.Message); }
        Equal(2, inherited.getCalls());

        var same = new SameFace();
        Equal("native", NativeListGetKt.listGetStar(same, 0));
        Equal("native", NativeListGetKt.listGetStar(same, 0)); // Cached negative dispatch proof.
        Equal(2, same.Calls);
        Equal(0, same.getCalls());
        try { NativeListGetKt.listGetStar(same, 1); throw new Exception("Missing native exception"); }
        catch (ArgumentException failure) { if (!ReferenceEquals(failure, same.Failure)) throw; }
        Equal(3, same.Calls);

        var mixed = new DifferentFace();
        Equal("native object", NativeListGetKt.listGetObject(mixed));
        Equal("source", NativeListGetKt.listGetString(mixed));
        Ambiguous(() => NativeListGetKt.listGetStar(mixed, 0));
        Ambiguous(() => NativeListGetKt.listGetSize(mixed));
        Equal(1, mixed.Calls);
        Equal(1, mixed.getCalls());

        var grouped = new ReadOnlyOverrideOnMutable();
        Equal("native readonly", NativeListGetKt.listGetStar(grouped, 0));
        Equal("mutable source", NativeListGetKt.mutableListGetStar(grouped, 0));
        Equal(1, grouped.Calls);
        Equal(1, grouped.getCalls());

        var mutable = new SameMutableFace();
        Equal("native mutable", NativeListGetKt.mutableListGetStar(mutable, 0));
        Equal("mutable source", NativeListGetKt.listGetStar(mutable, 0));
        Equal(1, mutable.Calls);
        Equal(1, mutable.getCalls());
        Equal("foreign", NativeListGetKt.listGetStar(new List<string> { "foreign" }, 0));
    }

    static void Equal(object expected, object actual)
    {
        if (!Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}");
    }
    static void Ambiguous(Func<object> action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("An unqualified mixed CLR face was not ambiguous");
    }

    sealed class Inherited : NativeGetList { }
    sealed class SameFace : NativeGetList, IReadOnlyList<string>
    {
        public int Calls;
        public readonly ArgumentException Failure = new("native index");
        string IReadOnlyList<string>.this[int index] { get { Calls++; if (index != 0) throw Failure; return "native"; } }
        int IReadOnlyCollection<string>.Count => 1;
        IEnumerator<string> IEnumerable<string>.GetEnumerator() => throw new NotSupportedException();
    }
    sealed class DifferentFace : NativeGetList, IReadOnlyList<object>
    {
        public int Calls;
        object IReadOnlyList<object>.this[int index] { get { Calls++; return "native object"; } }
        int IReadOnlyCollection<object>.Count => 1;
        IEnumerator<object> IEnumerable<object>.GetEnumerator() => throw new NotSupportedException();
    }
    sealed class ReadOnlyOverrideOnMutable : NativeGetMutableList, IReadOnlyList<string>
    {
        public int Calls;
        string IReadOnlyList<string>.this[int index] { get { Calls++; return "native readonly"; } }
        int IReadOnlyCollection<string>.Count => 1;
        IEnumerator<string> IEnumerable<string>.GetEnumerator() => throw new NotSupportedException();
    }
    sealed class SameMutableFace : NativeGetMutableList, IList<string>
    {
        public int Calls;
        string IList<string>.this[int index] { get { Calls++; return "native mutable"; } set => throw new NotSupportedException(); }
        int ICollection<string>.Count => 1;
        bool ICollection<string>.IsReadOnly => true;
        void ICollection<string>.Add(string item) => throw new NotSupportedException();
        void ICollection<string>.Clear() => throw new NotSupportedException();
        bool ICollection<string>.Contains(string item) => throw new NotSupportedException();
        void ICollection<string>.CopyTo(string[] array, int index) => throw new NotSupportedException();
        bool ICollection<string>.Remove(string item) => throw new NotSupportedException();
        int IList<string>.IndexOf(string item) => throw new NotSupportedException();
        void IList<string>.Insert(int index, string item) => throw new NotSupportedException();
        void IList<string>.RemoveAt(int index) => throw new NotSupportedException();
        IEnumerator<string> IEnumerable<string>.GetEnumerator() => throw new NotSupportedException();
    }
}
