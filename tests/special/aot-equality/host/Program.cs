using EqualityInterop;

object value = new();
if (!EqualityKt.opaqueEquals(value, value) || EqualityKt.opaqueEquals(value, new object())
    || !EqualityKt.opaqueEquals(null, null) || EqualityKt.opaqueHash(value) != value.GetHashCode())
    throw new Exception("Ordinary Object slots");

var overridden = new InheritsEquals();
if (EqualityKt.opaqueEquals(overridden, overridden) || overridden.Calls != 1
    || EqualityKt.opaqueHash(new HashOnly()) != 73)
    throw new Exception("Collection override dispatch");
Console.WriteLine("Kotlin equality and hashing passed");
MapLookupMetadata.Check();
SourceListEquality.Check();

if (EqualityKt.projectedSize(new List<int> { 11, 12 }) != 2 ||
    !EqualityKt.opaqueEquals(new List<int> { 2, 3 }, new List<int> { 2, 3 }) ||
    EqualityKt.opaqueEquals(new List<int> { 2, 3 }, new List<int> { 3, 2 }))
    throw new Exception("Projected list size and structural equality");
var split = new ExplicitCounts();
object fallback = new SortedList<int, int> { [0] = 93 }.Values;
if (fallback is not IList<int> || fallback is IReadOnlyList<int>) throw new Exception("Expected an IList-only control");
if (!Equals(EqualityKt.projectedFirst(split), 71) || !Equals(EqualityKt.projectedFirst(fallback), 93))
    throw new Exception("Read-only indexing did not preserve the preferred and fallback generic indexers");
if (EqualityKt.projectedSize(split) != 17 || EqualityKt.projectedMutableSize(split) != 23)
    throw new Exception("Read-only and mutable explicit Count slots were conflated");
if (!EqualityKt.opaqueEquals(new ExplicitSequence { 0 }, new List<int> { 42 }))
    throw new Exception("Structural equality did not use the selected generic enumerator");
Console.WriteLine("Projected CLR collection slots passed");

var authored = new SkeletalNumbers();
var native = new List<int> { 7, 9 };
var typed = new SplitCurrent { 7, 9 };
if (!EqualityKt.opaqueEquals(native, typed) || !EqualityKt.opaqueEquals(typed, native)
    || EqualityKt.opaqueHash(typed) != EqualityKt.opaqueHash(native))
    throw new Exception("Bound list equality and hashing must use the same selected generic Current");
var multiple = new DualNumbers();
var independent = new IndependentSequence();
if (!EqualityKt.opaqueEquals(new List<int> { 11, 13 }, independent) || independent.Opens != 1)
    throw new Exception("Equality must read the selected cursor once, not reopen the Kotlin iterator");
if (!EqualityKt.opaqueEquals(multiple, authored) || !EqualityKt.opaqueEquals(authored, multiple)
    || !EqualityKt.opaqueEquals(authored, new SplitCurrent { 7, 9 })
    || EqualityKt.opaqueEquals(authored, new List<int> { 9, 7 })
    || authored.closeCount() != 0 || multiple.closeCount() != 0)
    throw new Exception("Skeletal equality did not preserve the original Kotlin iterator or the selected CLR slot");

sealed class DualNumbers : SkeletalNumbers, IReadOnlyList<string>
{
    int IReadOnlyCollection<string>.Count => throw new Exception("Wrong Count");
    string IReadOnlyList<string>.this[int i] => throw new Exception("Wrong indexer");
    IEnumerator<string> IEnumerable<string>.GetEnumerator() => throw new Exception("Wrong enumerator");
}
sealed class IndependentSequence : SkeletalNumbers, IEnumerable<int>
{
    public int Opens { get; private set; }
    IEnumerator<int> IEnumerable<int>.GetEnumerator()
    {
        Opens++;
        yield return 11;
        yield return 13;
    }
}

class Overrides : List<int>
{
    public int Calls;
    public override bool Equals(object? other) { Calls++; return false; }
    public override int GetHashCode() => 41;
}
sealed class InheritsEquals : Overrides {}
sealed class HashOnly : List<int> { public override int GetHashCode() => 73; }
sealed class ExplicitSequence : List<int>, IEnumerable<int>
{
    IEnumerator<int> IEnumerable<int>.GetEnumerator() { yield return 42; }
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => throw new Exception("Wrong enumerator");
}
sealed class ExplicitCounts : List<int>, IReadOnlyList<int>, IList<int>
{
    int IReadOnlyList<int>.this[int i] => 71;
    int IList<int>.this[int i] { get => 93; set => throw new NotSupportedException(); }
    int IReadOnlyCollection<int>.Count => 17;
    int ICollection<int>.Count => 23;
}
