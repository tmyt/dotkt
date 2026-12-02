// Erased native collection facades shared by collection operations. They retain
// boxed ordinary values without requiring value-type covariance on CLR generics.
package kotlin.collections

/** Non-generic `System.Collections.ICollection` — the detection facade for "is this an erased collection?".
 *  `Count` is the non-generic size accessor (IDictionary : ICollection), read covariance-safely (value-type-independent). */
@kotlin.clr.ClrTypeAlias("System.Collections.ICollection")
internal interface ClrRawCollection {
    @kotlin.clr.ClrProperty(kotlin.clr.READ, "Count") fun count(): Int
}

/** Non-generic `System.Collections.IEnumerable` — its `GetEnumerator()` yields the erased (`Current: Any?`) enumerator. */
@kotlin.clr.ClrTypeAlias("System.Collections.IEnumerable")
internal interface ClrRawEnumerable {
    fun GetEnumerator(): ClrRawEnumerator
}

/** Non-generic `System.Collections.IEnumerator` — `Current` is `object`, so a value-type element arrives boxed to Any?. */
@kotlin.clr.ClrTypeAlias("System.Collections.IEnumerator")
internal interface ClrRawEnumerator {
    fun MoveNext(): Boolean
    @kotlin.clr.ClrProperty(kotlin.clr.READ, "Current") fun current(): Any?
}

/** Non-generic `System.Collections.IDictionary` — detection facade + its `IDictionaryEnumerator` (Key/Value: Any?).
 *  `Contains(object)` / `get_Item(object): object` are the covariance-safe key-test / value-read (every `Dictionary<K,V>`
 *  implements this base interface regardless of V, so they never hit the generic value-type invariance of IDictionary<K,V>). */
@kotlin.clr.ClrTypeAlias("System.Collections.IDictionary")
internal interface ClrRawDictionary {
    fun GetEnumerator(): ClrRawDictionaryEnumerator
    fun Contains(key: Any?): Boolean
    @kotlin.clr.ClrIntrinsic("get_Item") fun rawGet(key: Any?): Any?
    @kotlin.clr.ClrIntrinsic("set_Item") fun rawSet(key: Any?, value: Any?): Unit
    /** Non-generic `IDictionary.Remove(object)` — VOID (unlike generic `IDictionary<K,V>.Remove(K): bool`). */
    @kotlin.clr.ClrIntrinsic("Remove") fun rawRemove(key: Any?): Unit
    @kotlin.clr.ClrIntrinsic("Clear") fun rawClear(): Unit
}

/** Non-generic `System.Collections.IDictionaryEnumerator` — `Key`/`Value` are `object` (erased entry access). */
@kotlin.clr.ClrTypeAlias("System.Collections.IDictionaryEnumerator")
internal interface ClrRawDictionaryEnumerator {
    fun MoveNext(): Boolean
    @kotlin.clr.ClrProperty(kotlin.clr.READ, "Key") fun key(): Any?
    @kotlin.clr.ClrProperty(kotlin.clr.READ, "Value") fun value(): Any?
}
