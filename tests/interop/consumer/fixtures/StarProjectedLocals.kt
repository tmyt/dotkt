import ForeignStar.IRead
import System.Collections.Generic.List as NetList
import kotlin.clr.ClrRef

fun peekAcrossFiles(target: ClrRef<MutableList<*>>, skipped: Int = 0, last: Int) = target.value

inline fun peekInline(target: ClrRef<MutableList<*>>, run: () -> Unit): MutableList<*> {
    run()
    return target.value
}

// Sorted after its callers: every call copies these closures, and each copy keeps the names of their locals.
inline fun <T> inlinedReader(source: IRead<T>, crossinline prefix: () -> String): () -> String = {
    val view: IRead<*> = source
    prefix() + view.ReadView()
}

inline fun <T> inlinedCounter(items: NetList<T>, crossinline prefix: () -> String): () -> String = {
    val view: NetList<*> = items
    prefix() + view.Count
}

inline fun <T> inlinedDescription(value: T, crossinline prefix: () -> String): () -> String = {
    val current = value
    if (current is InlinedName) current.greet(prefix()) else prefix() + current
}

class InlinedName(private val first: String) {
    fun greet(greeting: String): String = greeting + " " + first
}
