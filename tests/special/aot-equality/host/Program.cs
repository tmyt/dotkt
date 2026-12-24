using EqualityInterop;

EqualityKt.checkRuntimeMetadata();
object value = new();
int[] element = [1, 2];
var published = EqualityKt.publishedArrayList(element);
if (published is not IList<int[]> { IsReadOnly: true } || published is not IReadOnlyList<int[]> readOnly
    || !ReferenceEquals(readOnly[0], element))
    throw new Exception("Completed generic list lost its native array element or read-only face");
if (!EqualityKt.opaqueEquals(value, value) || EqualityKt.opaqueEquals(value, new object())
    || !EqualityKt.opaqueEquals(null, null) || EqualityKt.opaqueHash(value) != value.GetHashCode())
    throw new Exception("Ordinary Object slots");

var overridden = new InheritsEquals();
if (EqualityKt.opaqueEquals(overridden, overridden) || overridden.Calls != 1
    || EqualityKt.opaqueHash(new HashOnly()) != 73)
    throw new Exception("Collection override dispatch");
Console.WriteLine("Kotlin equality and hashing passed");
var description = new AuthoredDescription { 7 };
if (EqualityKt.cyclicDefaultDescriptions() != "[[(this Collection)]]|{right={left=(this Map)}}"
    || EqualityKt.opaqueDescription(new List<int> { 7 }) != "[7]"
    || EqualityKt.opaqueDescription(description) != "authored" || description.Calls != 1)
    throw new Exception("Kotlin description lost its default or authored target under NativeAOT");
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
var setCursor = new SplitCurrentSet { 7 };
var setPeer = new HashSet<int> { 7 };
var mapCursor = new SplitCurrentMap { [7] = 11 };
var mapPeer = new Dictionary<int, int> { [7] = 11 };
var selectedMapHash = EqualityKt.opaqueHash(mapCursor);
if (!EqualityKt.opaqueEquals(setCursor, setPeer) || !EqualityKt.opaqueEquals(setPeer, setCursor)
    || EqualityKt.opaqueHash(setCursor) != EqualityKt.opaqueHash(setPeer)
    || selectedMapHash != 12 || selectedMapHash != EqualityKt.opaqueHash(mapPeer)
    || mapCursor.Cursor.Opens != 1 || mapCursor.Cursor.Reads != 1 || mapCursor.Cursor.Disposes != 1
    || setCursor.Cursor.RawReads != 0 || mapCursor.Cursor.RawReads != 0
    || setCursor.Cursor.Opens != setCursor.Cursor.Disposes || mapCursor.Cursor.Opens != mapCursor.Cursor.Disposes)
    throw new Exception("Set/map operations lost their selected cursor contract or disposal");
Console.WriteLine("Selected set/map cursor values passed");
var nullKeyCursor = new SplitCurrentNullKeyMap();
if (EqualityKt.opaqueHash(nullKeyCursor) != "null-value".GetHashCode()
    || nullKeyCursor.Cursor.RawReads != 0 || nullKeyCursor.Cursor.Opens != nullKeyCursor.Cursor.Disposes)
    throw new Exception("Map null entry hash lost the selected cursor");
setCursor.Cursor.ThrowOnCurrent = true;
try { EqualityKt.opaqueHash(setCursor); throw new Exception("Current did not throw"); }
catch (SelectedCurrentFailure) { }
if (setCursor.Cursor.Opens != setCursor.Cursor.Disposes)
    throw new Exception("Selected Current failure leaked its cursor");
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
sealed class AuthoredDescription : List<int>
{
    public int Calls;
    public override string ToString() { Calls++; return "authored"; }
}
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
