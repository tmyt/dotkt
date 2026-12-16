package callableScope

import kotlin.clr.ClrField

data class CopyValue(val value: Int)
data class FieldCopyValue(@ClrField val value: Int)

interface RemoteResource : System.IDisposable
fun releaseInProducer(resource: RemoteResource) = resource.Dispose()

internal class Twin {
    fun value(): Int = 11
}

@PublishedApi
internal fun initialValue(): Int = Twin().value()

inline fun fromA(value: Int = initialValue(), transform: (Int) -> Int): Int =
    transform(value + initialValue())

class GenericTwin<T> {
    companion object {
        fun companionValue(): Int = 31
        val companionProperty: Int get() = 34
        suspend fun companionSuspended(value: Int): Int = 31 + value
    }
}

class StaticTwin<T> {
    companion {
        fun staticValue(): Int = 32
        suspend fun staticSuspended(value: Int): Int = 32 + value
    }
}

fun representationA(): Int = GenericTwin.companionValue() + StaticTwin.staticValue()

class CompanionTwin { companion object }
fun producerCompanion(): Any = CompanionTwin.Companion
fun isProducerCompanion(candidate: Any): Boolean = candidate === CompanionTwin.Companion

class FieldTwin<T>(@ClrField val value: T)

class StaticNest {
    class Nested<T> {
        companion { @ClrField var field: Int = 37 }
    }
}

class FrameTwin<T : Any>(val value: T?) {
    inner class Unused

    fun setFirst(items: Array<T>, next: T) {
        items[0] = next
    }
}

class PlainFrame<T> {
    inline fun run(block: () -> Int): Int = block()
}

class NestedFrameTwin<T : Any>(val outer: T) {
    inner class Child<U>(val inner: U) {
        fun read(): Pair<T, U> = outer to inner
    }
}
