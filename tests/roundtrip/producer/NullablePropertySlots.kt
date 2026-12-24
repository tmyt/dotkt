package nullablepropertyslots

interface Source<out T> { val item: T }
interface DerivedSource<out T> : Source<T>
interface MutableSource<T> { var item: T }
abstract class BaseSource<T> { abstract val item: T }

abstract class NullableResults {
    open val length: Long? get() = null
    open fun size(): Int? = null
    open fun size(scale: Int): Int? = scale
}

fun lengthOf(value: NullableResults): Long? = value.length
fun sizeOf(value: NullableResults): Int? = value.size()
