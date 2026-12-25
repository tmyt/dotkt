package roundtriptests.functiongeneric

import NUnit.Framework.TestAttribute
import roundtrip.functiongeneric.*

class FunctionValueThroughGenericTests {
    private val on = true
    private val next: (Int) -> Int = { it + 1 }
    private val skip: (Int) -> Int = { it + 2 }
    private val orZero: (Int?) -> Int = { (it ?: 0) + 5 }

    @TestAttribute
    fun importedFunctionsTakeTheResultOfAGenericCall() {
        check(call(next.takeIf { on }) == 2 && call(next.takeIf { !on }) == null)
        check(call(next.keepIf(on)) == 2 && call(next.keepIfInline { on }) == 2)
        val nullable: (Int?) -> Int? = { it?.plus(1) }
        check(callNullable(nullable.takeIf { on }) == "null 4")
        val five: (Int, Int?, String, Long, Char) -> String = { a, b, c, d, e -> "$a$b$c$d$e" }
        check(callFive(five.takeIf { on }) == "1nullc4e")
        check(callGeneric(null, orZero.takeIf { on }) == 5 && callGeneric(1, orZero.keepIf(on)) == 6)
        check(callAfter<String>(null, next.takeIf { on }) == "null 2")
        check(isSame(next.takeIf { on }, next) && isSame(next.keepIf(on), next))
        check(call(lookup(mapOf("a" to next), "a")) == 2 && call(listOf(next, skip).getOrNull(1)) == 3)
        check(functionRoot<Int>(next) === next && boundedFunctionRoot(next) === next)
        check(nullableFunctionRoot(null) == null && nullableFunctionRoot(next) === next)
        checkCallableReferencesAcrossAssemblies()
    }

    private fun checkCallableReferencesAcrossAssemblies() {
        val receiver = ReferenceReceiver(3)
        val imported = receiver.referenceFromProducer()
        val inline = receiver.inlineReferenceFromProducer()
        val local: () -> Unit = receiver::update
        val other: () -> Unit = ReferenceReceiver(5)::update
        val callbacks = mutableListOf(imported, inline)
        check(!callbacks.remove(other) && callbacks.remove(local) && callbacks.remove(local))
        val reflected: Any = imported
        check(reflected is kotlin.reflect.KFunction<*> && reflected.name == "update")
        check(imported == local && imported.hashCode() == local.hashCode())
        imported()
        inline()
        check(receiver.count == 6)

        val items: Iterable<String> = listOf("one")
        val importedIterator = items.iteratorFromProducer()
        check(importedIterator().next() == "one")
        check(mutableListOf(importedIterator).remove(items::iterator))

        val first = List<String>::indexOf
        val last = List<String>::lastIndexOf
        check(!mutableListOf(first).remove(last))
        check(first(listOf("x", "x"), "x") == 0 && last(listOf("x", "x"), "x") == 1)
    }

    @TestAttribute
    fun importedSlotsStoreTheResultOfAGenericCall() {
        val owner = CallbackOwner(next.takeIf { on })
        owner.second = skip.takeIf { on }
        check(call(owner.first) == 2 && call(owner.second) == 3 && owner.use(next.keepIf(on)) == 2)
        val generic = GenericCallbackOwner(null, orZero.takeIf { on })
        generic.second = skip.keepIf(on)
        check(generic.first!!(1) == 6 && generic.second!!(1) == 3 && generic.use(orZero.takeIf { on }) == 5)
        val derived = object : CallbackOwner(next.takeIf { on }) { override fun use(f: ((Int) -> Int)?) = call(f) }
        check(call(derived.first) == 2 && derived.use(next.takeIf { on }) == 2)
        val sink = object : CallbackSink { override fun put(f: ((Int) -> Int)?) = call(f) }
        check(sink.put(next.takeIf { on }) == 2)
    }

    @TestAttribute
    fun membersInheritedFromTwoInterfacesTakeTheResultOfAGenericCall() {
        val text: (Int?) -> String = { "got $it" }
        val taker = joinedTaker()
        check(taker.take(3, text.takeIf { on }) == "got 3" && taker.take(3, text.keepIf(on)) == "got 3")
        check(taker.take(3, text.takeIf { !on }) == "none" && taker.take(3, text) == "got 3")
    }
}
