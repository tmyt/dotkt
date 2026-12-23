package roundtrip.nullableconditionals

class NullableCell<T>(val item: T?) {
    fun read(): T? = item
}

// Only an inline call with a lambda argument is spliced into the consumer.
inline fun safeSize(sizes: Map<String, Long>?, key: () -> String): Long? = sizes?.get(key())
inline fun safeSizeOf(sizes: () -> Map<String, Long>?): Long? = sizes()?.get("a")
inline fun <V> safeValue(values: Map<String, V>?, key: () -> String): V? = values?.get(key())
inline fun eitherNumber(first: Int?, second: () -> Long): Any = first ?: second()
inline fun eitherFlag(first: Boolean?, second: () -> Boolean?): Boolean? = first ?: second()
fun safeSizeCompiled(sizes: Map<String, Long>?): Long? = sizes?.get("a")
fun eitherNumberCompiled(first: Int?, second: Long): Any = first ?: second
