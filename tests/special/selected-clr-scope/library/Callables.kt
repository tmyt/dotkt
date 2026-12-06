package ScopeCase

private interface NativeParcel<T> { fun mark(value: T): Int }
interface KotlinPeer<A>

class Payload(val value: Int)

fun readPayload(value: Payload = Payload(41)): Int = value.value

fun increment(value: Int): Int = value + 1
fun increment(value: String): Int = value.length

open class Authored<T>(val value: T) {
    open fun read(): T = value
}

fun authored(): Authored<String> = Authored("library")

fun readDefault(value: Authored<String> = Authored("default")): String = value.read()
