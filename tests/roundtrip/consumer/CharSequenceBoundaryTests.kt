package roundtriptests.charsequenceboundaries

import NUnit.Framework.TestAttribute
import roundtriptests.builderconstruction.checkBuilderConstructorIdentity
import roundtriptests.genericsequence.checkGenericSequence
import roundtrip.portabletext.saveBuilder
import roundtrip.portabletext.textVector
import roundtrip.portabletext.appendText
import roundtrip.portabletext.textKind
import roundtrip.portabletext.echoTextVector
import roundtrip.portabletext.writeTextVector
import roundtrip.upstreamstdlib.BoundarySequence
import roundtrip.upstreamstdlib.LibraryConstructorText
import roundtrip.upstreamstdlib.SequenceSource
import roundtrip.upstreamstdlib.inlineSequenceIndex
import roundtrip.upstreamstdlib.sequenceIndexInLibrary
import roundtrip.upstreamstdlib.sequenceObjectInLibrary
import roundtrip.upstreamstdlib.sequenceElvisInLibrary
import roundtrip.upstreamstdlib.sequenceLengthInLibrary
import roundtrip.upstreamstdlib.LibrarySequenceVector
import roundtriptests.sequenceresults.LocalSequenceResult

private class StringSource(private val text: String?) : SequenceSource() {
    var reads = 0
    override val source: String? get() { reads++; return text }
}

private open class CollapsedText(val value: CharSequence?) {
    constructor(a: String, b: String) : this(a + b)
}
private class DerivedText(a: String, b: String) : CollapsedText(a + b)
private class ImportedText(value: BoundarySequence?) : CollapsedText(value)
private class ImportedBase : roundtrip.portabletext.TextBase("base", arrayOf<CharSequence>("element"))

class CharSequenceBoundaryTests {
    @TestAttribute
    fun textArrayReturnsPreserveTheOriginalStorage() {
        check(echoTextVector(arrayOf<CharSequence>("direct"))[0] == "direct")
        check(echoTextVector(Array<CharSequence>(1) { "init" })[0] == "init")
        val derived = ImportedBase()
        check(derived.text == "base" && derived.vector[0] == "element")
        val builder = StringBuilder("before")
        val target: Appendable = object : Appendable {
            override fun append(value: Char) = builder
            override fun append(value: CharSequence?) = builder
            override fun append(value: CharSequence?, startIndex: Int, endIndex: Int): Appendable = builder
        }
        check(appendText(target, "text") === builder)
        val append: (Char) -> Appendable = target::append
        check(append('!') === builder && target.append("abc", 1, 2) === builder)
        val kind: (CharSequence) -> Int = ::textKind
        check(textKind(target) == 3 && kind(builder) == 2 && textKind(builder as Any) == 1)
        val original = textVector(builder)
        builder.append("!")
        val returned = echoTextVector(original)
        check(returned === original && returned[0] === builder && returned[0].length == 7)
        writeTextVector(returned, builder)
        builder.append("?")
        check(original[0] === builder && original[0][7] == '?')
        returned[0] = "after"
        check(original[0] == "after")
        val foreign = LibrarySequenceVector()
        val copy = arrayOf<CharSequence>(*foreign.values, "tail")
        check(copy[0] === foreign.values[0] && copy[1] == "tail" && foreign.length() == 6)
        foreign.values[0] = "field"
        check(foreign.length() == 5)
        foreign.elements()[0] = "foreign"
        check(foreign.length() == 7)

        fun fresh(init: (Int) -> StringBuilder?): Array<CharSequence?> = Array(3, init)
        fun required(values: Array<CharSequence?>?): Array<CharSequence?> = values!!
        var calls = 0
        val live = fresh { i -> check(i == calls++); if (i == 1) null else builder }
        builder.append(".")
        check(required(live) === live && calls == 3)
        check(live[0] === builder && live[1] == null && live[2]?.length == 9)
        val text: CharSequence = "abc"
        check(arrayListOf(text).contains(text) && setOf(text, text).size == 1)
        listOf(text, builder).toTypedArray().copyInto(returned, endIndex = 1)
        check(original[0] === text)
    }

    @TestAttribute
    fun importedReceiverBodiesAndInlineSplicesUseTheSelectedRepresentation() {
        checkGenericSequence("abc")
        checkBuilderConstructorIdentity()
        val builder = StringBuilder("abc")
        val savedPresent = saveBuilder { builder }
        val savedAbsent = saveBuilder { null }
        fun imported(value: StringBuilder?) = LibraryConstructorText(value)
        val stored = imported(builder)
        builder.append('d')
        check(savedPresent.value === builder && savedAbsent.value == null)
        check(stored.size() == 4 && imported(null).size() == -1)
        fun rawString(value: Any?) = value is String
        check(rawString(CollapsedText("a", "b").value))
        check(rawString(DerivedText("c", "d").value))
        val original = BoundarySequence("abc")
        check(ImportedText(original).value === original && ImportedText(null).value == null)
        var evaluations = 0
        var callbacks = 0
        fun stringOnce(): String { evaluations++; return "abc" }
        check(inlineSequenceIndex(stringOnce(), { it == 'b' }) { callbacks++; it } == 1)
        check(evaluations == 1 && callbacks == 1)
        check(sequenceIndexInLibrary(stringOnce()) { it == 'b' } == 1)
        check(evaluations == 2)
        val custom = BoundarySequence("abc")
        check(sequenceIndexInLibrary(custom) { it == 'b' } == 1)
        check(custom.length == 3 && custom.toString() == "rendered")
    }

    @TestAttribute
    fun localGenericMembersReturnCollapsedStrings() {
        val holder = LocalSequenceResult(42, "hello")
        var reads = 0
        fun once(): LocalSequenceResult<Int> { reads++; return holder }
        check(once().source?.length == 5 && reads == 1)
        check(once().read()?.length == 5 && reads == 2)
        check(holder.lengthOf(once().read()) == 5 && reads == 3)
        var arguments = 0
        fun argument(): Int { arguments++; return arguments }
        check(sequenceLengthInLibrary(holder.pick(argument())) == 5 && arguments == 1)
        check(sequenceLengthInLibrary(LocalSequenceResult.text(0)) == 5)
        check(LocalSequenceResult(1, null).source == null && holder.item == 42)
    }

    @TestAttribute
    fun importedConditionalBodiesRetainCustomIdentityAndNullSemantics() {
        val present = StringSource("abc")
        val absent = StringSource(null)
        check(present.first() == 'a' && present.reads == 1)
        check(absent.first() == null && absent.reads == 1)
        val custom = BoundarySequence("abc")
        check(sequenceObjectInLibrary(true, custom).toString() == "raw")
        check(sequenceObjectInLibrary(false, custom) === custom)
        check(sequenceElvisInLibrary(null) == "raw")
        check(sequenceElvisInLibrary(custom) == "rendered")
    }
}
