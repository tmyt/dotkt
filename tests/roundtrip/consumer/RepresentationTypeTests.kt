package roundtriptests.representationtypes

import NUnit.Framework.TestAttribute
import roundtrip.representationtypes.*

class RepresentationTypeTests {
    @TestAttribute
    fun ordinaryArgumentsReturnsAndAuthoredSupertypesKeepKotlinClassifiers() {
        val custom = RepresentationText("abc")
        check(representationAt("abc", 1) == 'b')
        check(representationAt(custom, 1) == 'b')
        check(echoRepresentation(custom) === custom)
        check(echoRepresentation("abc").toString() == "abc")
        check(nullableRepresentation(null) == null)
        check(nullableRepresentation(custom) === custom)
        check(custom.length == 3 && custom.toString() == "rendered")
    }

    @TestAttribute
    fun genericFramesAndNativeNominalTypesRemainExact() {
        val custom = RepresentationText("abc")
        check(genericRepresentation(42, custom) == 42)
        check(genericRepresentation("value", "abc") == "value")
        check(boundedRepresentation(custom) === custom)
        val box = RepresentationBox(custom)
        check(box.value === custom)
        check(boxedRepresentation(box) === custom)
        val native = System.Version(1, 2)
        check(nativeRepresentation(native) === native)
        check(nativeRepresentation(native).Major == 1)
        val receiver = RepresentationReceiver(17)
        var evaluations = 0
        fun textOnce(): String {
            evaluations++
            return "abc"
        }
        check(receiver.select(textOnce(), "picked") == "picked")
        check(evaluations == 1)
        check(receiver.select(custom, 42) == 42)
        check(receiver.echo(custom) === custom)
        check(receiver.select(textOnce(), native) === native)
        check(evaluations == 2 && receiver.value == 17)
    }

    @TestAttribute
    fun scalarSlotsKeepClrValuesAndKotlinNullability() {
        val slots = ScalarTypeSlots(5, null)
        check(slots.count == 5 && slots.text == null)
        slots.text = "value"
        check(slots.text == "value" && slots.fraction == 1.25f)
        slots.fraction = 2.5f
        check(slots.fraction == 2.5f)
        check(slots.total(null) == null && slots.total(7) == 12)
        check(slots.identity(null) == null && slots.identity(slots) === slots)
        check(SCALAR_UNSIGNED.toLong() == 0xf1000001L && SCALAR_CHARACTER.code == 0x03a9)
    }
}
