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
    val inlineDefaultOwn = inlineDefaultMatches(producerPayload()) { it }
    val inlineDefaultLocal = inlineDefaultMatches(local) { it }
    val inlineTyped = inlineTypedDefault { inlineMatches(it) { matches -> matches } }
    check(defaultOwn && !defaultLocal && nestedOwn && !nestedLocal && inlineOwn && !inlineLocal &&
        inlineDefaultOwn && !inlineDefaultLocal && inlineTyped) {
        "Frozen type operands selected wrong declarations: default=($defaultOwn, $defaultLocal), " +
            "nested=($nestedOwn, $nestedLocal), inline=($inlineOwn, $inlineLocal), " +
            "inlineDefault=($inlineDefaultOwn, $inlineDefaultLocal), inlineTyped=$inlineTyped"
    }
}
