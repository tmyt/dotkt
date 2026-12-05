package payloadScope

class Payload(val value: Int)
class Outer { class Nested<T>(val value: T) }

fun defaultMatches(value: Any = Payload(41), matches: Boolean = value is Payload): Boolean = matches
fun nestedDefaultMatches(value: Any = Outer.Nested(Payload(42)), matches: Boolean = value is Outer.Nested<*>): Boolean = matches
fun producerPayload(): Any = Payload(43)
inline fun inlineMatches(value: Any, result: (Boolean) -> Boolean): Boolean = result(value is Payload)
