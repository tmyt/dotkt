package roundtriptests.lambdaresult

class ResultBox<T>(private val value: T?) {
    fun get(): T? = value
    suspend fun load(): T? = value
}
suspend fun <T> resultWithin(block: suspend () -> T): T = block()
suspend fun <T> resultOrNull(block: suspend () -> T): T? = block()
inline fun <T> resultGuarded(block: () -> T): T { try { return block() } finally { } }
suspend inline fun <T> resultLength(crossinline block: suspend () -> T): Int = resultWithin { block() }.toString().length
