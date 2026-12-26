// C#-producer roundtrip consumer battery B — .NET ENUMERABLE / enum / delegate / nullable-value-type interop.
//   netenum    <- il-netenum    `for (x in <.NET IEnumerable<T>>)` over a raw .NET enumerable (GetEnumerator path)
//   netinterop <- il-netinterop  .NET enum (read/pass/==/when), generic delegates (Func + custom Mapper<T>),
//                                nullable value types (int?/double? <-> Int?/Double? both directions)
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
// il-netenum
import Kfc.Nums
import Kfc.Words
import Kfc.EnumerationProbe
import System.Collections.Generic.IEnumerable as ClrEnumerable
// il-netinterop
import I4.Probe
import I4.Color
import I4.GenDel

// il-netinterop top-level helper: a `when` over the projected .NET enum (unique name to avoid collisions).
fun netInteropDescribe(c: Color): String = when (c) {
    Color.Red -> "warm"
    Color.Green -> "fresh"
    else -> "cool"
}

private abstract class ProjectedEnumerable<Tag, E> : ClrEnumerable<E>
private class TextValues : ProjectedEnumerable<Int, String>() {
    override fun GetEnumerator() = EnumerationProbe<String>(arrayOf("direct")).GetEnumerator()
    override fun iterator(): Iterator<String> = listOf("kotlin").iterator()
}

private fun <T> firstNativeElement(values: ClrEnumerable<T>): T? {
    for (value in values) return value
    return null
}

private fun sumNativeElements(values: ClrEnumerable<Int>): Int {
    var sum = 0
    for (value in values) sum += value
    return sum
}

private class DelegatingNativeProbe<T>(values: kotlin.collections.ClrEnumerable<T>) : kotlin.collections.ClrEnumerable<T> by values

private class InheritedPublicRaw : Kfc.PublicRaw()
private class InheritedExplicitRaw : Kfc.ExplicitRaw()
private class InheritedDual : Kfc.DualEnumerable()
private class InheritedRelisted : Kfc.Relisted()
private class InheritedPattern : Kfc.PatternAndRaw()
private class OverridesRaw<I : Iterator<Any?>>(val cursor: I) : Kfc.ExplicitRaw() {
    override fun iterator(): I = cursor
}
private class WrapsRaw : Kfc.PublicRaw() {
    var calls = 0
    override fun iterator(): Iterator<Any?> {
        check(++calls == 1)
        return super.iterator()
    }
}
private class BothRawEntries : System.Collections.IEnumerable {
    override fun iterator(): Iterator<Any?> = listOf<Any?>("Kotlin").iterator()
    override fun GetEnumerator(): System.Collections.IEnumerator = Kfc.PublicRaw().GetEnumerator()
}

private fun firstRawElement(source: System.Collections.IEnumerable): Any? {
    for (element in source) return element
    return null
}

class EnumerableInteropTests {
    @TestAttribute
    fun subclassesInheritTheSelectedNativeIterator() {
        val values: ProjectedEnumerable<Int, String> = TextValues()
        val read: (ProjectedEnumerable<Int, String>) -> Iterator<String> = ProjectedEnumerable<Int, String>::iterator
        assertEquals("kotlin", read(values).next())
        check(read is kotlin.reflect.KFunction<*> && read.name == "iterator")
        check(mutableListOf(read).remove(ProjectedEnumerable<Int, String>::iterator))
        var seen = ""
        for (value in values) seen += value
        assertEquals("kotlin", seen)
        val cursor = InheritedPublicRaw().iterator()
        check(cursor.hasNext() && cursor.next() == 17)
        check(cursor.hasNext() && cursor.next() == "public" && !cursor.hasNext())
        var count = 0
        for (value in InheritedExplicitRaw()) { check(value == "explicit"); count++ }
        check(count == 1)

        // Both CLR slots return object elements, but their implementations differ.
        val dual = InheritedDual()
        check(dual.iterator().next() == "typed")
        val raw = dual as System.Collections.IEnumerable
        check(raw.iterator().next() == "raw")
        val typedView: ClrEnumerable<Any?> = dual
        val typedIterator: () -> Iterator<Any?> = typedView::iterator
        val rawIterator: () -> Iterator<Any?> = raw::iterator
        check(typedIterator().next() == "typed" && rawIterator().next() == "raw")
        check(!mutableListOf(typedIterator).remove(rawIterator))
        check(firstRawElement(raw) == "raw")
        check(InheritedExplicitRaw().iterator(5) == 5)
        val replacement = OverridesRaw(listOf<Any?>("replacement").iterator())
        check(Kfc.ExplicitRaw.First(replacement) == "replacement")
        check(Kfc.ExplicitRaw.First(WrapsRaw()) == 17)
        val both = BothRawEntries()
        check(both.iterator().next() == "Kotlin" && Kfc.ExplicitRaw.First(both) == 17)
        val fromBase: String = InheritedRelisted().iterator().next()
        check(fromBase == "base")
        val pattern = InheritedPattern()
        val fromPattern: String = pattern.iterator().next()
        check(fromPattern == "pattern" && firstRawElement(pattern) == 17)
    }

    @TestAttribute
    fun nativeInterfaceIteration() {
        val ints = EnumerationProbe<Int>(arrayOf(10, 20, 30))
        val view: ClrEnumerable<Int> = ints.Source()
        assertEquals(0, ints.Enumerators)
        assertEquals(0, ints.Moves)
        assertEquals(60, sumNativeElements(view))
        assertEquals(1, ints.Sources)
        assertEquals(1, ints.Enumerators)
        assertEquals(4, ints.Moves)
        assertEquals(3, ints.Currents)
        // Kotlin's iterator protocol does not promise automatic IDisposable.Dispose, including on break.
        assertEquals(0, ints.Disposals)
        val manual = EnumerationProbe<Int>(arrayOf(7))
        val cursor = manual.Source().iterator()
        check(cursor.hasNext() && cursor.hasNext() && manual.Moves == 1 && manual.Currents == 0)
        check(cursor.next() == 7 && !cursor.hasNext() && !cursor.hasNext())
        check(manual.Sources == 1 && manual.Enumerators == 1 && manual.Moves == 2 && manual.Currents == 1)
        val words = EnumerationProbe<String>(arrayOf("a", "bb", "ccc"))
        var joined = ""
        for (word in words.Source()) joined += word
        assertEquals("abbccc", joined)
        val partial = EnumerationProbe<Int>(arrayOf(4, 5, 6))
        for (value in partial.Source()) { assertEquals(4, value); break }
        assertEquals(1, partial.Sources)
        assertEquals(1, partial.Enumerators)
        assertEquals(1, partial.Moves)
        assertEquals(1, partial.Currents)
        assertEquals(0, partial.Disposals)
        val empty = EnumerationProbe<Int>(emptyArray<Int>())
        assertEquals(0, sumNativeElements(empty.Source()))
        assertEquals(1, empty.Moves)
        assertEquals(0, empty.Currents)
        assertEquals(7, firstNativeElement(EnumerationProbe<Int>(arrayOf(7, 8)).Source()))
        assertEquals("a", firstNativeElement(words.Source()))
        assertEquals(null, firstNativeElement(empty.Source()))
        // Foreign iteration capability remains eligible under the existing runtime classifier rules.
        assertEquals(true, (view as Any) is Iterable<*>)
        assertEquals(false, ("text" as Any) is Iterable<*>)
        var repeat = true
        var nestedSum = 0
        while (repeat) for (value in EnumerationProbe<Int>(arrayOf(1, 2)).Source()) {
            nestedSum += value
            repeat = false
        }
        do for (value in EnumerationProbe<Int>(arrayOf(3, 4)).Source()) nestedSum += value while (false)
        assertEquals(10, nestedSum)
    }

    @TestAttribute
    fun nativeIterationInExceptionRegions() {
        val failing = EnumerationProbe<Int>(arrayOf(1))
        failing.FailMove = true
        var caught = false
        try { for (value in failing.Source()) error("must not consume") }
        catch (error: System.InvalidOperationException) { caught = error === failing.Failure }
        assertEquals(true, caught)
        assertEquals(1, failing.Moves)
        assertEquals(0, failing.Currents)
        var result = ""
        try { for (word in EnumerationProbe<String>(arrayOf("t")).Source()) result += word }
        finally { for (word in EnumerationProbe<String>(arrayOf("f")).Source()) result += word }
        try { throw System.InvalidOperationException("catch-loop") }
        catch (error: System.InvalidOperationException) {
            for (word in EnumerationProbe<String>(arrayOf("c")).Source()) result += word
        }
        assertEquals("tfc", result)
        // Resource-owning callers retain explicit control over the native enumerator's lifetime.
        val owned = EnumerationProbe<Int>(arrayOf(9, 10))
        val enumerator = owned.Source().GetEnumerator()
        try { assertEquals(true, (enumerator as System.Collections.IEnumerator).MoveNext()) }
        finally { enumerator.Dispose() }
        assertEquals(1, owned.Disposals)
        val widened = DelegatingNativeProbe<Any>(owned.Source() as Any as kotlin.collections.ClrEnumerable<Int>)
        val view = (widened as Any as ClrEnumerable<Any>).GetEnumerator()
        try {
            check((view as System.Collections.IEnumerator).MoveNext())
            assertEquals(9, view.Current)
        } finally { view.Dispose() }
        assertEquals(2, owned.Disposals)
    }

    @TestAttribute
    fun netenum() {
        var sum = 0
        for (a in Nums()) { sum += a }
        assertEquals(60, sum)                 // 60 — 10+20+30
        var total = 0
        for (w in Words()) { total += w.length }
        assertEquals(6, total)                // 6 — 1+2+3
        val sb = StringBuilder()
        for (w in Words()) { sb.append(w) }
        assertEquals("abbccc", sb.toString()) // abbccc
    }

    @TestAttribute
    fun netinterop() {
        val p = Probe()
        val c = p.First()
        assertEquals("Green", p.NameOf(c))            // Green
        check(!p.NameOf(c).isBlank())
        assertEquals(4, p.Code(Color.Blue))           // 4
        assertEquals(true, c == Color.Green)          // True
        assertEquals("fresh", netInteropDescribe(c))  // fresh
        assertEquals("cool", netInteropDescribe(Color.Blue)) // cool
        assertEquals(15, p.Apply({ x -> x + 5 }, 10)) // 15
        assertEquals(18, GenDel().Run({ v -> v * 3 }, 2)) // 18
        assertEquals(42, p.OrZero(p.MaybeVal(true)))  // 42
        assertEquals(0, p.OrZero(p.MaybeVal(false)))  // 0
        assertEquals(7, p.OrZero(7))                  // 7
        assertEquals(0, p.OrZero(null))               // 0
        assertEquals(1.5, p.Half(3.0))                // 1.5
        val expected: Int? = 42
        assertEquals(true, p.MaybeVal(true) === expected)
        assertEquals(false, p.Half(2.0) === p.Half(4.0))
    }
}
