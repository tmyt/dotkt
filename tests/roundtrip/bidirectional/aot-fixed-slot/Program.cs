using System;
using System.Collections;
using System.Collections.Generic;

var reader = new DerivedReader();
var key = new MoreSpecificKey();
if (!ReferenceEquals(key, FixedNativePairKt.readSelf(reader, key)) || reader.Calls != 1)
    throw new System.Exception("The separate Kotlin interface missed the native override");
var ordinary = new OrdinarySelfReader();
if (!ReferenceEquals(key, FixedNativePairKt.readSelf(ordinary, key)) || ordinary.calls != 1)
    throw new System.Exception("The interface default dispatch missed the ordinary Kotlin override");
FixedNativePairKt.checkRelatedCalls();
RuntimeMetadataKt.checkRuntimeMetadata();
ListGetDispatchChecks.Run();
ListGetDispatchChecks.CheckInsert();
NativeCollectionMembershipKt.checkAotCollectionOperations();
ComparisonArrayPublicationChecks.Run();
StdlibArrayPublicationKt.checkInheritedArrayLookup(new InheritedLookup());
var nativeMap = new Dictionary<Array, int>(new SameKey()) { [Array.Empty<object>()] = 41 };
StdlibArrayPublicationKt.runStdlibArrayBoundary(nativeMap, 6, false);

sealed class SameKey : IEqualityComparer<Array>
{
    public int GetHashCode(Array key) => 0;
    public bool Equals(Array left, Array right) => true;
}

sealed class MoreSpecificKey : SelfKey {}
sealed class DerivedReader : KotlinSelfReader
{
    public int Calls;
    public override T PickSelf<T>(T key)
    {
        if (typeof(T) != typeof(SelfKey)) throw new System.Exception("Lost the declared type argument");
        Calls++;
        return key;
    }
}

// Only the inherited ContainsKey is used. Trimming unrelated implementations
// must not turn this Kotlin lookup into a CLR array publication.
sealed class InheritedLookup : KotlinArrayLookup, IDictionary<Array, object>
{
    public object this[Array key] { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public ICollection<Array> Keys => throw new NotSupportedException();
    public ICollection<object> Values => throw new NotSupportedException();
    public int Count => throw new NotSupportedException();
    public bool IsReadOnly => throw new NotSupportedException();
    public void Add(Array key, object value) => throw new NotSupportedException();
    public bool Remove(Array key) => throw new NotSupportedException();
    public bool TryGetValue(Array key, out object value) => throw new NotSupportedException();
    public void Add(KeyValuePair<Array, object> item) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public bool Contains(KeyValuePair<Array, object> item) => throw new NotSupportedException();
    public void CopyTo(KeyValuePair<Array, object>[] array, int index) => throw new NotSupportedException();
    public bool Remove(KeyValuePair<Array, object> item) => throw new NotSupportedException();
    public IEnumerator<KeyValuePair<Array, object>> GetEnumerator() => throw new NotSupportedException();
    IEnumerator IEnumerable.GetEnumerator() => throw new NotSupportedException();
}
