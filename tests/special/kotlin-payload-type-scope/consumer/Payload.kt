package payloadScope

class Payload(val value: String)
class Outer { class Nested<T>(val value: T) }

fun main() {
    val local = Payload("consumer")
    val defaultOwn = defaultMatches()
    val defaultLocal = defaultMatches(local)
    val nestedOwn = nestedDefaultMatches()
    val nestedLocal = nestedDefaultMatches(Outer.Nested(local))
    val inlineOwn = inlineMatches(producerPayload()) { it }
    val inlineLocal = inlineMatches(local) { it }
    check(defaultOwn && !defaultLocal && nestedOwn && !nestedLocal && inlineOwn && !inlineLocal) {
        "Frozen type operands selected wrong declarations: default=($defaultOwn, $defaultLocal), " +
            "nested=($nestedOwn, $nestedLocal), inline=($inlineOwn, $inlineLocal)"
    }
}
