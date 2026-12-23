package DotKt.Runtime.CompilerServices

import kotlin.collections.ClrRawEnumerable
import kotlin.collections.ClrRawEnumerator

/** Physical input of a selected Kotlin collection-copy constructor, never a native argument conversion. */
@PublishedApi
internal fun collectionCopySource(source: Any?, preferredView: Any?): Any? =
    if (source === null) null else CollectionCopySource(source, preferredView as StarProjectionType)

private class CollectionCopySource(private val source: Any, private val preferred: StarProjectionType) : ClrRawEnumerable {
    override fun GetEnumerator(): ClrRawEnumerator {
        // Reuse the collection operation's source-view authority, including
        // exact element preference and ambiguity. Value-type widening cannot
        // be decided by an IEnumerable<object> covariance test.
        val element = preferred.getGenericArguments()[0]
        val family = projectedCollectionFamily(source, preferred)
            ?: return CollectionCopyEnumerator((source as ClrRawEnumerable).GetEnumerator(), null, element) as ClrRawEnumerator
        val selected = projectedFamilyEnumeratorMethod(family)
        val enumerator = try {
            selected.invoke(source, arrayOfNulls<Any?>(0))
                ?: throw IllegalStateException("Collection GetEnumerator returned null")
        } catch (failure: StarProjectionInvocationException) {
            throw (failure.innerException ?: failure)
        }
        return CollectionCopyEnumerator(enumerator as ClrRawEnumerator,
            projectedEnumeratorCurrent(enumerator, selected), element) as ClrRawEnumerator
    }
}

// This is deliberately the native Current publication boundary: Cast<E> will
// consume the exact construction element, not the source collection's ordinary T.
// An object that implements a function type enters a delegate element as its callable view.
private class CollectionCopyEnumerator(
    private val enumerator: ClrRawEnumerator, private val value: ProjectedEnumeratorCurrent?,
    private val element: StarProjectionType
) : System.Collections.IEnumerator, System.IDisposable {
    override val Current: Any? get() =
        kotlinFunctionSlot(if (value == null) enumerator.current() else value.current(), element)
    override fun MoveNext(): Boolean = enumerator.MoveNext()
    override fun Reset() = (enumerator as System.Collections.IEnumerator).Reset()
    override fun Dispose() {
        if (enumerator is System.IDisposable) enumerator.Dispose()
    }
}
