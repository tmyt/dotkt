package ScopeCase

interface KotlinPeer<A>

class Payload(val value: Int)

sealed class Choice
class FirstChoice : Choice()
class SecondChoice : Choice()

fun readPayload(value: Payload = Payload(41)): Int = value.value

fun increment(value: Int): Int = value + 1
fun increment(value: String): Int = value.length

open class Authored<T>(val value: T) {
    open fun read(): T = value
    inline fun <R> use(block: (T) -> R): R = block(value)
}

fun authored(): Authored<String> = Authored("library")

fun readDefault(value: Authored<String> = Authored("default")): String = value.read()
