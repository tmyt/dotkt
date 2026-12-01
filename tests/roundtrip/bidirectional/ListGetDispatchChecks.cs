using System;
using System.Collections;
using System.Collections.Generic;
using roundtrip.inheritedabstractcollections;

// Shared by the JIT test and the existing NativeAOT dispatch acceptance executable.
static class ListGetDispatchChecks
{
    public static void CheckInsert()
    {
        var entry = NativeListInsertKt.erasedInsertEntry();
        var same = new SameMutableFace();
        NativeListInsertKt.listInsert(same, 0, same.Value);
        Same(same.Value, same.Inserted);
        Equal(1, same.Inserts);
        Equal(0, same.sourceInserts);
        try
        {
            NativeListInsertKt.listInsert(same, 0, entry);
            throw new Exception("An erased Kotlin value crossed a native Insert slot");
        }
        catch (InvalidCastException) { }
        Equal(1, same.Inserts);
        Equal(0, same.sourceInserts);

        var native = new List<CursorEntry<object>>();
        NativeListInsertKt.listInsert(native, 0, same.Value);
        Same(same.Value, native[0]);

        var source = new InheritedInsert();
        NativeListInsertKt.listInsert(source, 0, entry);
        Same(entry, source.inserted);
        Equal(1, source.sourceInserts);
    }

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
        Same(same.Value, NativeListGetKt.listGetStar(same, 0));
        Same(same.Value, NativeListGetKt.listGetStar(same, 0)); // Cached negative dispatch proof.
        Equal(null, NativeListGetKt.listGetStar(same, 1));
        Equal(3, same.Calls);
        Equal(0, same.reads);
        try { NativeListGetKt.listGetStar(same, 2); throw new Exception("Missing native exception"); }
        catch (ArgumentException failure) { if (!ReferenceEquals(failure, same.Failure)) throw; }
        Equal(4, same.Calls);
        Equal(0, same.reads);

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
        Same(mutable.Value, NativeListGetKt.mutableListGetStar(mutable, 0));
        Same(mutable.Value, NativeListGetKt.mutableListGetStar(mutable, 0));
        Equal(null, NativeListGetKt.mutableListGetStar(mutable, 1));
        Same(NativeListGetKt.listGetStar(new ErasedEntries(), 0), NativeListGetKt.listGetStar(mutable, 0));
        Equal(3, mutable.Calls);
        Equal(1, mutable.reads);
        Equal("foreign", NativeListGetKt.listGetStar(new List<string> { "foreign" }, 0));

        CheckNativeClassSlot(42);
        var original = new object();
        Same(original, CheckNativeClassSlot(original));
        CheckKotlinAliasClassSlot(37);
        CheckKotlinAliasClassSlot<object>(37);
    }

    static void CheckKotlinAliasClassSlot<T>(T value)
    {
        var list = new NativeClassWithIndexerDecoy<T> { value };
        Equal(42, NativeListGetKt.checkKotlinArrayListClassDispatch(list));
        Equal(2, list.Count);
        Equal(42, list[0]);
        Equal(value, list[1]);
    }

    static object CheckNativeClassSlot<T>(T expected)
    {
        var list = new NativeClassWithIndexerDecoy<T> { expected };
        var result = NativeListGetKt.nativeListGetStar(list, 0);
        Equal(expected, result);
        try
        {
            NativeListGetKt.nativeListGetStar(list, 1);
            throw new Exception("Missing selected List<T> bounds exception");
        }
        catch (ArgumentOutOfRangeException) { }
        return result;
    }

    static void Equal(object expected, object actual)
    {
        if (!Equals(expected, actual)) throw new Exception($"Expected {expected}, got {actual}");
    }
    static void Same(object expected, object actual)
    {
        if (!ReferenceEquals(expected, actual)) throw new Exception("The selected getter changed value identity");
    }
    static void Ambiguous(Func<object> action)
    {
        try { action(); }
        catch (InvalidOperationException) { return; }
        throw new Exception("An unqualified mixed CLR face was not ambiguous");
    }

    sealed class Inherited : NativeGetList { }
    sealed class InheritedInsert : SourceInsertList { }
    sealed class NativeEntry : CursorEntry<object> { }
    sealed class NativeClassWithIndexerDecoy<T> : List<T>, IList<T>, IReadOnlyList<T>
    {
        T IList<T>.this[int index]
        {
            get => throw new Exception("The explicit CLR interface indexer is not the selected class method.");
            set => throw new NotSupportedException();
        }
        T IReadOnlyList<T>.this[int index]
            => throw new Exception("The read-only CLR interface indexer is not the selected class method.");
        void IList<T>.Insert(int index, T value)
            => throw new Exception("The explicit CLR insert is not the selected class method.");
    }
    sealed class SameFace : ErasedEntries, IReadOnlyList<CursorEntry<object>>
    {
        public int Calls;
        public readonly CursorEntry<object> Value = new NativeEntry();
        public readonly ArgumentException Failure = new("native index");
        CursorEntry<object> IReadOnlyList<CursorEntry<object>>.this[int index]
            { get { Calls++; if (index == 1) return null; if (index != 0) throw Failure; return Value; } }
        int IReadOnlyCollection<CursorEntry<object>>.Count => 2;
        IEnumerator<CursorEntry<object>> IEnumerable<CursorEntry<object>>.GetEnumerator() => throw new NotSupportedException();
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
    sealed class SameMutableFace : SourceInsertList, IList<CursorEntry<object>>
    {
        public int Calls;
        public int Inserts;
        public CursorEntry<object> Inserted;
        public readonly CursorEntry<object> Value = new NativeEntry();
        CursorEntry<object> IList<CursorEntry<object>>.this[int index]
            { get { Calls++; return index == 0 ? Value : null; } set => throw new NotSupportedException(); }
        int ICollection<CursorEntry<object>>.Count => 2;
        bool ICollection<CursorEntry<object>>.IsReadOnly => true;
        void ICollection<CursorEntry<object>>.Add(CursorEntry<object> item) => throw new NotSupportedException();
        void ICollection<CursorEntry<object>>.Clear() => throw new NotSupportedException();
        bool ICollection<CursorEntry<object>>.Contains(CursorEntry<object> item) => throw new NotSupportedException();
        void ICollection<CursorEntry<object>>.CopyTo(CursorEntry<object>[] array, int index) => throw new NotSupportedException();
        bool ICollection<CursorEntry<object>>.Remove(CursorEntry<object> item) => throw new NotSupportedException();
        int IList<CursorEntry<object>>.IndexOf(CursorEntry<object> item) => throw new NotSupportedException();
        void IList<CursorEntry<object>>.Insert(int index, CursorEntry<object> item)
        {
            Equal(0, index);
            Inserts++;
            Inserted = item;
        }
        void IList<CursorEntry<object>>.RemoveAt(int index) => throw new NotSupportedException();
        IEnumerator<CursorEntry<object>> IEnumerable<CursorEntry<object>>.GetEnumerator() => throw new NotSupportedException();
    }
}
