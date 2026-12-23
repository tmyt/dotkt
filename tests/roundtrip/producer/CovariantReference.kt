package roundtrip.covariantreference

import kotlin.coroutines.Continuation
import kotlin.coroutines.EmptyCoroutineContext

open class ReferencedCovariantCompletion<T> : Continuation<T> {
    override val context = EmptyCoroutineContext
    override fun resumeWith(result: Result<T>) {}
}

class ReferencedDerivedCovariantCompletion : ReferencedCovariantCompletion<Int>() {
    override val context = EmptyCoroutineContext
}

open class ReferencedCovariantValue(val value: Int)

class ReferencedNarrowCovariantValue(value: Int) : ReferencedCovariantValue(value)

interface ReferencedCompanionCovariantSlot<T> {
    fun storage(): Array<T?>
    fun make(): ReferencedCovariantValue
}

interface ReferencedCovariantRoot<T> {
    val item: T
    fun make(): T
    fun makeWith(seed: Int): T
    fun <X> makeFrom(seed: X): T
}

interface ReferencedCovariantSlot : ReferencedCovariantRoot<ReferencedCovariantValue>

interface FactoryResult<V> { fun read(): Any }
interface ReferencedFactory {
    fun <V : Any> create(value: (Int) -> V): FactoryResult<V>
}

abstract class EntrySource {
    abstract fun entry(): MutableMap.MutableEntry<String, Int>
}

// Both declarations lower to the same broad signature. A downstream covariant DIM may use one exact bridge body for
// both MethodImpl rows; the consumer fixture pins that CoreCLR-valid inherited-interface shape.
interface ReferencedRedeclaredCovariantRoot {
    fun makeRedeclared(): ReferencedCovariantValue
}

interface ReferencedRedeclaredCovariantSlot : ReferencedRedeclaredCovariantRoot {
    override fun makeRedeclared(): ReferencedCovariantValue
}

interface ReferencedConstrainedCovariantRoot<T, U> {
    fun <X : T> makeConstrained(seed: X): ReferencedCovariantValue
}

interface ReferencedSuspendCovariantControl {
    suspend fun load(): ReferencedCovariantValue
}

interface ReferencedSuspendCovariantSlot {
    suspend fun loadCovariant(): ReferencedCovariantValue
}

class ReferencedSuspendCovariantImplementation : ReferencedSuspendCovariantSlot {
    override suspend fun loadCovariant(): ReferencedNarrowCovariantValue =
        ReferencedNarrowCovariantValue(66)
}
