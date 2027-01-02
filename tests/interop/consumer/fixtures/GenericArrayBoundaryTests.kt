import GenericArrayBoundaries.Api
import GenericArrayBoundaries.ArrayElements
import GenericArrayBoundaries.Cell
import GenericArrayBoundaries.Transform
import GenericArrayBoundaries.JaggedTransform
import GenericArrayBoundaries.ScalarValue
import NUnit.Framework.TestAttribute
import kotlin.clr.byref

private class GenericArrayEcho : Transform {
    override fun <T> Apply(values: Array<T>): Array<T> = values
}

private class GenericNativeScalar<T>(private val original: T) : ScalarValue<T> {
    override val Value: T get() = original
}

private class GenericJaggedArrayEcho : JaggedTransform {
    override fun <T> Apply(values: Array<Array<T>>): Array<Array<T>> = values
}

private fun swapProjected(values: Array<*>): String = Api.SwapFirstPair(values)

private fun swapNames(vararg values: String): String = Api.SwapFirstPair(values)

private fun <T> forwardSwap(values: Array<T>): String = Api.SwapFirstPair(values)

private fun swapForwarded(values: Array<*>): String = forwardSwap(values)

private fun <T> checkNativeJaggedArrays(values: Array<Array<T>>, replacement: Array<Array<T>>) {
    val nested = System.Collections.Generic.List<Array<Array<T>>>()
    nested.Add(values)
    check(Api.NestedJagged(nested) === values)
    check(Api.InvokeJagged(GenericJaggedArrayEcho(), values) === values)
    var slot = values
    Api.ReplaceJagged(byref(slot), replacement)
    check(slot === replacement)
    val cell = Cell(values)
    var live by byref(Api.Live(cell))
    live = replacement
    check(cell.Value === replacement)
}

private fun <T> checkNativeArrayBoundaries(values: Array<T>, replacement: Array<T>, element: T) {
    check(Api.Echo(values) === values)
    var slot = values
    Api.Replace(byref(slot), replacement)
    check(slot === replacement)
    val cell = Cell(values)
    var live by byref(Api.Live(cell))
    live = replacement
    check(cell.Value === replacement)
    var first by byref(Api.Element(values, 0))
    first = element
    check(values[0] === element || values[0] == element)
    val nested = System.Collections.Generic.List<Array<T>>()
    nested.Add(values)
    check(Api.Nested(nested) === values)
    check(Api.Invoke(GenericArrayEcho(), values) === values)
}

class GenericArrayBoundaryTests {
    @TestAttribute
    fun genericRefReturnsCopyValuesAndPreserveExplicitLiveLocations() {
        val values = arrayOf(41)
        val snapshot: Int = Api.Element<Int>(values, 0)
        var index = 0
        var live by byref(Api.Element<Int>(index = index++, values = values))
        live = 42
        check(index == 1 && values[0] == 42)
        Api.ReplaceElement(byref(live), 43)
        check(values[0] == 43 && live == 43)
        check(snapshot == 41)

        val texts = arrayOf("first")
        val text: String = ArrayElements().Element<String>(texts, 0)
        texts[0] = "replacement"
        check(text == "first")
    }

    @TestAttribute
    fun nativeGenericArraysKeepExactSignaturesAndLiveLocations() {
        checkNativeArrayBoundaries(arrayOf("first"), arrayOf("replacement"), "changed")
        checkNativeArrayBoundaries(arrayOf(1), arrayOf(2), 3)
        checkNativeJaggedArrays(arrayOf(arrayOf("first")), arrayOf(arrayOf("replacement")))
        checkNativeJaggedArrays(arrayOf(arrayOf(1)), arrayOf(arrayOf(2)))
        val scalar = GenericNativeScalar(42)
        check(Api.ReadScalar(scalar) == 42 && Api.ScalarSignatureMatches(scalar))
        checkProjectedNativeGenericVectors()
    }

    private fun checkProjectedNativeGenericVectors() {
        val numbers = arrayOf(1, 2)
        check(Api.SwapFirstPair(numbers) == "System.Int32")
        check(numbers[0] == 2 && numbers[1] == 1)
        check(swapProjected(numbers) == "System.Int32")
        check(numbers[0] == 1 && numbers[1] == 2)

        // A String[] could reach an object[] parameter by CLR covariance, but T must still be String.
        val texts = arrayOf("first", "second")
        check(swapProjected(texts) == "System.String")
        check(texts[0] == "second" && texts[1] == "first")
        check(swapProjected(emptyArray<String>()) == "System.String")
        check(swapNames("left", "right") == "System.String")

        var order = ""
        val projected: Array<*> = numbers
        check(run { order += "r"; ArrayElements() }.SwapFirstPair(run { order += "v"; projected }) == "System.Int32")
        check(order == "rv")
        check(numbers[0] == 2 && numbers[1] == 1)

        check(swapForwarded(numbers) == "System.Int32")
        check(numbers[0] == 1 && numbers[1] == 2)
        check(swapForwarded(texts) == "System.String")
        check(texts[0] == "first" && texts[1] == "second")

        val rows = arrayOf<Array<*>>(numbers, texts)
        check(Api.SwapFirstPair(rows) == "System.Array")
        check(rows[0] === texts && rows[1] === numbers)
    }
}
