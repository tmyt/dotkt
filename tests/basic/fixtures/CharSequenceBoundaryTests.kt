import NUnit.Framework.TestAttribute
import kotlin.time.Duration.Companion.milliseconds

private class BoundaryText(private val text: String) : CharSequence {
    override val length: Int get() = text.length
    override fun get(index: Int): Char = text[index]
    override fun subSequence(startIndex: Int, endIndex: Int): CharSequence =
        BoundaryText(text.substring(startIndex, endIndex))
    override fun toString(): String = "rendered"
}

private inline fun CharSequence.boundaryIndex(predicate: (Char) -> Boolean): Int {
    for (index in 0 until length) if (predicate(get(index))) return index
    return -1
}

private fun boundaryObject(flag: Boolean, other: CharSequence): Any = if (flag) "raw" else other
private fun boundaryRendered(flag: Boolean, other: CharSequence): String = (if (flag) "raw" else other).toString()
private fun boundaryElvis(other: CharSequence?): String = (other ?: "raw").toString()
private fun boundaryNullable(flag: Boolean, value: String?, other: CharSequence): Any? =
    if (flag) value else other
private fun boundaryAbsent(): CharSequence? = null

private fun <T : CharSequence> boundaryLength(produce: () -> T): Int = produce().length
private fun <T : CharSequence> boundaryIdentity(produce: () -> T): T = produce()
@Suppress("UNCHECKED_CAST")
private fun <T : CharSequence> boundaryCast(value: Any?): T = value as T
@Suppress("UNCHECKED_CAST")
private fun <T : CharSequence> boundarySafeCast(value: Any?): T? = value as? T
private fun <T : CharSequence> boundaryStore(dst: Array<CharSequence>, read: System.Func1<T>) { dst[0] = read() }

@Suppress("UNCHECKED_CAST")
private fun <T : CharSequence> textView(value: Any): Array<T> = value as Array<T>

private inline fun <reified T> boundaryMatches(value: Any?) = value is T
private inline fun <reified T> boundaryForwardedArray(value: () -> Any) = boundaryMatches<Array<T>>(value())

class CharSequenceBoundaryTests {
    @TestAttribute
    fun genericWitnessAcceptsStringsAndPreservesCustomValues() {
        val text = "four"
        val custom = BoundaryText("three")
        check(!"ab cd".substring(3).isBlank())
        val absent: String? = null
        check(boundaryLength<CharSequence> { absent ?: return@boundaryLength "abc" } == 3)
        var calls = 0
        check(boundaryLength { calls++; text } == 4 && calls == 1)
        check(boundaryLength { calls++; custom } == 5 && calls == 2)
        check(boundaryIdentity { calls++; text } === text && calls == 3)
        check(boundaryIdentity { calls++; custom } === custom && calls == 4)
        check(boundaryCast<String>(text) === text && boundaryCast<BoundaryText>(custom) === custom)
        check(boundarySafeCast<String>(text) === text && boundarySafeCast<String>(42) == null)
        var rejected = false
        try { boundaryCast<String>(42) } catch (_: System.InvalidCastException) { rejected = true }
        check(rejected)
        val dst = arrayOf<CharSequence>(custom)
        boundaryStore(dst, System.Func1<String> { calls++; text })
        check(dst[0].length == 4 && calls == 5)
        val adapted: Any = dst[0]
        check(adapted === text)
        val builder = StringBuilder(text)
        check(boundaryMatches<CharSequence>(builder) && boundaryMatches<CharSequence>(text))
        check(boundaryMatches<Appendable>(builder) && !boundaryMatches<Appendable>(text))
        check(boundaryMatches<Array<CharSequence>>(dst) && !boundaryMatches<Array<CharSequence>>(arrayOf<Any>(custom)))
        check(boundaryForwardedArray<CharSequence> { dst } && !boundaryForwardedArray<CharSequence> { arrayOf<Any>(Any()) })
        check(boundaryForwardedArray<Any> { dst })
        check(CharSequence::class.isInstance(text) && Appendable::class.isInstance(builder))
        check(textView<CharSequence>(dst) === dst)
        check(boundaryMatches<Array<Array<CharSequence>>>(arrayOf(dst)))
        val untyped: Any = arrayOf<Any>(custom)
        @Suppress("UNCHECKED_CAST")
        check((untyped as? Array<CharSequence>) == null)
        val sequence: CharSequence = text
        val values = arrayListOf(builder, sequence, custom)
        check(values.contains(sequence) && setOf(sequence, sequence).size == 1)
        listOf(sequence).toTypedArray().copyInto(dst)
        check(dst[0] === text)
    }

    @TestAttribute
    fun boundAnyReferencesKeepCustomCharSequenceVirtualDispatch() {
        class MutableSequence(var text: String) : CharSequence {
            var strings = 0
            var hashes = 0
            var equalities = 0
            override val length: Int get() = text.length
            override fun get(index: Int): Char = text[index]
            override fun subSequence(startIndex: Int, endIndex: Int): String =
                text.substring(startIndex, endIndex)
            override fun toString(): String { strings++; return "custom:" + text }
            override fun hashCode(): Int { hashes++; return 1000 + text.length }
            override fun equals(other: Any?): Boolean { equalities++; return other == "key:" + text }
        }
        val sequence = MutableSequence("before")
        val view: CharSequence = sequence
        check(view.subSequence(1, 4).toString() == "efo" && sequence.subSequence(1, 4) == "efo")
        var evaluations = 0
        fun receiver(): CharSequence { evaluations++; return sequence }
        val text = receiver()::toString
        check(evaluations == 1)
        val hash = receiver()::hashCode
        check(evaluations == 2)
        val equal = receiver()::equals
        check(evaluations == 3)
        sequence.text = "after"
        check(text() == "custom:after" && text() == "custom:after")
        check(hash() == 1005 && hash() == 1005)
        check(equal("key:after") && !equal("key:before") && !equal(null))
        check(evaluations == 3 && sequence.strings == 2 && sequence.hashes == 2 && sequence.equalities == 3)
    }

    @TestAttribute
    fun inlineReceiversAdaptStringsWithoutSnapshottingCustomSequences() {
        var evaluations = 0
        var predicates = 0
        fun stringOnce(): String { evaluations++; return "abc" }
        check(stringOnce().boundaryIndex { predicates++; it == 'b' } == 1)
        check(evaluations == 1 && predicates == 2)
        val custom = BoundaryText("abc")
        check(custom.boundaryIndex { it == 'b' } == 1)
        // Unlike the local inline function, these bodies are imported from the stdlib DLL.
        val sequence: CharSequence = "a.b"
        check(stringOnce().indexOfFirst { it == 'b' } == 1 && evaluations == 2)
        check(sequence.indexOfLast { it == 'b' } == 2)
        check("a.b".filter { it != '.' } == "ab")
        check(custom.indexOfFirst { it == 'b' } == 1)
        check(StringBuilder("a.b").indexOfFirst { it == 'b' } == 2)
        check(".a.".trim { it == '.' } == "a")
        check(custom.length == 3 && custom.toString() == "rendered")
    }

    @TestAttribute
    fun conditionalAndElvisJoinsHonorTheirOwnCharSequenceSlot() {
        val custom = BoundaryText("abc")
        var evaluations = 0
        fun customOnce(): CharSequence { evaluations++; return custom }
        check(boundaryObject(true, customOnce()).toString() == "raw")
        check(boundaryObject(false, customOnce()) === custom)
        check(evaluations == 2)
        check(boundaryRendered(true, custom) == "raw")
        check(boundaryRendered(false, custom) == "rendered")
        check(boundaryElvis(null) == "raw" && boundaryElvis(custom) == "rendered")
        check(boundaryNullable(true, null, custom) == null)
        check(boundaryNullable(true, "text", custom).toString() == "text")
        check(boundaryNullable(false, null, custom) === custom)
    }

    @TestAttribute
    fun indentationFilterAndFractionalDurationExecuteActualStdlibBodies() {
        check("  a\n    b".trimIndent() == "a\n  b")
        check("  |a\n  |b".trimMargin() == "a\nb")
        check("  |a\n  |b".replaceIndentByMargin("--") == "--a\n--b")
        val filter: (String, (Char) -> Boolean) -> String = String::filter
        check(filter("a1b2") { it in 'a'..'z' } == "ab")
        check(1250.milliseconds.toString() == "1.25s")
        check(1234.milliseconds.toString() == "1.234s")
    }

    @TestAttribute
    fun nullableStringBuilderBodiesPreserveNullAndCustomRendering() {
        val absent = boundaryAbsent()
        val custom: CharSequence = BoundaryText("abc")
        check(StringBuilder().append(absent).toString() == "null")
        check(StringBuilder("X").insert(0, absent).toString() == "nullX")
        check(StringBuilder().append(custom).toString() == "rendered")
        check(StringBuilder("X").insert(0, custom).toString() == "renderedX")
        check(StringBuilder().append("text" as CharSequence?).toString() == "text")
    }
}
