package ScopeCase

private interface NativeParcel<T> { fun mark(value: T): Int }
interface KotlinPeer<A>

interface ScopeSelector<T> {
    fun <R : T> select(value: R): R
}

private class TextSelector : ScopeSelector<CharSequence> {
    override fun <R : CharSequence> select(value: R): R = value
}

fun scopeSelection(): ScopeSelector<CharSequence> = TextSelector()
fun eraseSelection(value: ScopeSelector<*>): Any = value

class Payload(val value: Int)
class SuspendReceiver

sealed class Choice
class FirstChoice : Choice()
class SecondChoice : Choice()

fun readPayload(value: Payload = Payload(41)): Int = value.value

object SelectedSingleton {
    const val INSTANCE = 73
}

@Suppress("NOTHING_TO_INLINE")
inline fun producerSingleton(): SelectedSingleton = SelectedSingleton

fun defaultSingleton(value: SelectedSingleton = SelectedSingleton): SelectedSingleton = value

fun increment(value: Int): Int = value + 1
fun increment(value: String): Int = value.length

open class Authored<T>(val value: T) {
    companion object {
        fun tag(): String = "companion"
    }

    open fun read(): T = value
    inline fun <R> use(block: (T) -> R): R = block(value)
}

fun authored(): Authored<String> = Authored("library")
fun authoredCompanion(): Authored.Companion = inlineAuthoredCompanion()

@Suppress("NOTHING_TO_INLINE")
inline fun inlineAuthoredCompanion(): Authored.Companion = Authored.Companion

fun readDefault(value: Authored<String> = Authored("default")): String = value.read()
