package fixture

import InheritedStatics.Leaf
import InheritedStatics.Middle
import pluginprobe.api.Tag
import pluginprobe.api.marked
import pluginprobe.api.number
import kotlin.clr.byref

fun original(): String = Leaf.Method()
fun replacement(): String = Middle.Method()
private fun nullableDispatch(relay: pluginprobe.api.Relay<String>?): String {
    val bound = relay!!::echo
    return bound(relay!!.echo(relay!![7]))
}
private enum class Density { LOW, MEDIUM, HIGH }
private fun nullableOrdinal(density: Density?): Int = if (density == null) -1 else density.ordinal
private fun compositeDiscard(value: Int): Any = value
private fun observe(value: Int) { check(value == 0) }
private fun withCompositeLocal() {
    var slot = pluginprobe.api.CompositeBox("initial")
    observe(0)
    check(FixtureNative.CompositeRef.Replace(byref(slot), byref(slot)))
    check(slot.value == "updated")
}
fun main() {
    val marked = Marked()
    check(makeBounded(marked, "unconstrained").value.first === marked)
    var ran = false
    check(pluginprobe.api.reordered({ ran = true }, 39) == 39 && ran)
    check(pluginprobe.api.publishedAnswer() == 42)
    check(pluginprobe.api.publishedValue == 41)
    check(nullableDispatch(pluginprobe.api.TextRelay()) == "nullable receiver 7")
    check(nullableOrdinal(Density.HIGH) == 2 && nullableOrdinal(Density.LOW) == 0 && nullableOrdinal(null) == -1)
    check(FixtureNative.CompositeRef.InternalTypesKeepClrVisibility())
    val match: MatchResult = Regex("source").find("source")!!
    check(FixtureNative.CompositeRef.EchoMatch(match) === match)
    withCompositeLocal()
    var evaluations = 0
    check(compositeDiscard(++evaluations) === Unit && evaluations == 1)
    val result: Int
    pluginprobe.api.once { result = pluginprobe.api.render(content = { "source" }) }
    check(result == 73)
    check(pluginprobe.api.render(content = 19) == 19)
    check(pluginprobe.api.Sample().number == 73)
    check(pluginprobe.api.ClearedConstructor(23).value == 23)
    val changed = pluginprobe.api.ReorderedConstructor({ it + 1 }, 40)
    check(changed.callback(changed.value) == 41)
    check(pluginprobe.api.CopiedConstructor(31).value == 31)
    val writable = pluginprobe.api.Writable()
    writable.number = 42
    check(!FixtureNative.CompositeRef.HasWritablePropertyRow())
    check(writable.number == 73 && pluginprobe.api.transformedDefault == 73)
    pluginprobe.api.customRead = 20
    check(pluginprobe.api.customRead == 21)
    check(pluginprobe.api.Codes.code == 7 && with(pluginprobe.api.Codes) { "value".code } == 73)
    check(pluginprobe.api.CompositeBox("source").number == 73)
    check(Tag.marked { 1 } == 73)
    check(pluginprobe.api.Scope.Nested<Int>().render(3) { it.toString() } == 73)
    check(construct()().value == "closed")
    check(constructLocal(41) == "local")
    check(constructInBody<Int>()())
    check(shared()(listOf(listOf("x"))) == 1)
    check(original() == "middle method")
    println(answer())
}
