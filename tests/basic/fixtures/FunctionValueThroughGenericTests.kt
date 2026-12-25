import NUnit.Framework.TestAttribute
import kotlin.coroutines.*

// A generic function that returns `T?` hands a function value back as an object. Every place that takes the result
// has to restore the representation in which function values are stored, not the declared parameter types.
private fun <T> T.keepIf(on: Boolean): T? = if (on) this else null
private inline fun <T> T.keepIfInline(test: (T) -> Boolean): T? = if (test(this)) this else null
private fun <T : Any> passBounded(value: T?): T? = value
private fun <T> firstOf(values: List<T>): T? = if (values.isEmpty()) null else values[0]
private fun <K, V> lookup(map: Map<K, V>, key: K): V? = map[key]
private fun <T> choose(first: T?, second: T?): T? = first ?: second
private inline fun <T, R : Comparable<R>> bestOf(values: List<T>, rank: (T) -> R): T? {
    if (values.isEmpty()) return null
    var best = values[0]
    for (value in values) if (rank(value) > rank(best)) best = value
    return best
}
private class GenericCell<T>(var value: T?) {
    fun get(): T? = value
    fun swap(next: T?): T? { val old = value; value = next; return old }
}

private fun callNone(f: (() -> Int)?): Int? = f?.invoke()
private fun call(f: ((Int) -> Int)?): Int? = f?.invoke(1)
private fun callText(f: ((String?) -> String?)?): String = "${f?.invoke(null)} ${f?.invoke("a")}"
private fun callNullable(f: ((Int?) -> Int?)?): String = "${f?.invoke(null)} ${f?.invoke(3)}"
private fun callUnit(f: ((StringBuilder) -> Unit)?): String { val text = StringBuilder(); f?.invoke(text); return text.toString() }
private fun callTwo(f: ((Int, String) -> Long)?): Long? = f?.invoke(2, "b")
private fun callFive(f: ((Int, Int?, String, Long, Char) -> String)?): String? = f?.invoke(1, null, "c", 4L, 'e')
private fun callReceiver(f: (String.(Int) -> String)?): String? = if (f == null) null else "r".f(1)
private fun callNested(f: ((Int) -> ((Int) -> Int)?)?): Int? = f?.invoke(1)?.invoke(2)
private fun <T> callGeneric(value: T, f: ((T) -> T)?): T? = if (f == null) null else f(value)
private fun <T> callAfter(value: T?, f: ((Int) -> Int)?): String = "$value ${f?.invoke(1)}"
private fun callDefault(f: ((Int) -> Int)? = { it + 9 }): Int? = f?.invoke(1)
private suspend fun callSuspend(f: (suspend (Int) -> Int)?): Int? = f?.invoke(1)
private open class CallbackOwner(val first: ((Int) -> Int)?) {
    var second: ((Int) -> Int)? = null
    open fun use(f: ((Int) -> Int)?): Int? = f?.invoke(1)
}
private class GenericCallbackOwner<T>(val first: ((T) -> T)?) { var second: ((T) -> T)? = null }
private fun <T> returnedGeneric(f: (T) -> T, on: Boolean): ((T) -> T)? = f.takeIf { on }
private fun acceptsFunctionRoot(value: Function<*>): Function<*> = value
private class FunctionRootOnly : Function<Int>
private interface FunctionRootUnary : (Int) -> Int
private class FunctionRootImplementation : FunctionRootUnary {
    override fun invoke(value: Int): Int = value + 1
}
private class FunctionRootSuspend : suspend () -> Unit {
    override suspend fun invoke() {}
}
private inline fun <reified T> matchesFunctionRootShape(value: Any): Boolean = value is T && value as? T != null

class FunctionValueThroughGenericTests {
    private val on = true
    private val next: (Int) -> Int = { it + 1 }
    private val skip: (Int) -> Int = { it + 2 }

    private fun <T> runNow(block: suspend () -> T): T {
        var result: Result<T>? = null
        block.startCoroutine(object : Continuation<T> {
            override val context = EmptyCoroutineContext
            override fun resumeWith(value: Result<T>) { result = value }
        })
        return result!!.getOrThrow()
    }

    @TestAttribute
    fun takeIfKeepsFunctionsOfEveryShape() {
        val none: () -> Int = { 7 }
        check(callNone(none.takeIf { on }) == 7)
        check(call(next.takeIf { on }) == 2 && call(next.takeIf { !on }) == null)
        val text: (String?) -> String? = { it?.plus("!") }
        check(callText(text.takeIf { on }) == "null a!")
        val nullable: (Int?) -> Int? = { it?.plus(1) }
        check(callNullable(nullable.takeIf { on }) == "null 4")
        val unit: (StringBuilder) -> Unit = { it.append("u") }
        check(callUnit(unit.takeIf { on }) == "u")
        val two: (Int, String) -> Long = { a, b -> a + b.length.toLong() }
        check(callTwo(two.takeIf { on }) == 3L)
        val five: (Int, Int?, String, Long, Char) -> String = { a, b, c, d, e -> "$a$b$c$d$e" }
        check(callFive(five.takeIf { on }) == "1nullc4e")
        val receiver: String.(Int) -> String = { this + it }
        check(callReceiver(receiver.takeIf { on }) == "r1")
        val nested: (Int) -> ((Int) -> Int)? = { a -> { b -> a + b } }
        check(callNested(nested.takeIf { on }) == 3)
        check(next.takeIf { on } === next && next.keepIf(on) == next)
    }

    @TestAttribute
    fun scopeFunctionsPassFunctionValuesOn() {
        check(call(next.takeUnless { !on }) == 2)
        check(call(next.takeIf { on }.also { }) == 2)
        check(call(next.takeIf { on }?.let { it }) == 2)
        check(call(next.run { takeIf { on } }) == 2 && call(run { next.takeIf { on } }) == 2)
        check(call(with(next) { takeIf { on } }) == 2)
        check(call(next.takeIf { on }.apply { }) == 2)
        check(call(next.takeIf { !on } ?: skip.takeIf { on }) == 3)
        check(call(if (on) next.keepIf(on) else null) == 2)
    }

    @TestAttribute
    fun genericHelpersReturnTheFunctionValue() {
        check(call(next.keepIf(on)) == 2 && call(next.keepIfInline { on }) == 2)
        check(call(passBounded(next)) == 2)
        check(call(choose(null, next)) == 2)
        check(call(bestOf(listOf(next, skip)) { it(1) }) == 3)
        check(callGeneric(1, next.takeIf { on }) == 2)
        check(callAfter<String>(null, next.takeIf { on }) == "null 2")
        check(callDefault(next.takeIf { on }) == 2)
        val cell = GenericCell(next)
        check(call(cell.get()) == 2 && call(cell.value) == 2)
        check(call(cell.swap(skip.takeIf { on })) == 2 && call(cell.value) == 3)
        check(call(returnedGeneric(next, on)) == 2)
        check(acceptsFunctionRoot { x: Int -> x + 1 } is Function1<*, *>)
        val erased: Any = next.keepIf(on)!!
        check(erased is Function<*> && (erased as Function<*>) === next)
        val unrelated: Any? = "not a function"
        check((unrelated as? Function<*>) == null)
        val marker: Any = FunctionRootOnly()
        val nominal: Any = object : (Int) -> Int { override fun invoke(value: Int): Int = value + 1 }
        val property: Any = this::next
        check(marker is Function<*> && nominal is Function<*> && property is Function<*>)
        val nominalVector = arrayOf<FunctionRootUnary>(FunctionRootImplementation())
        check(matchesFunctionRootShape<Array<out Function<*>>>(nominalVector))
    }

    @TestAttribute
    fun collectionLookupsReturnTheFunctionValue() {
        val functions = listOf(next, skip)
        check(call(functions.firstOrNull()) == 2 && call(functions.getOrNull(1)) == 3 && call(firstOf(functions)) == 2)
        check(call(functions.find { it(1) == 3 }) == 3 && call(functions.maxByOrNull { it(1) }) == 3)
        check(call(arrayOf(next, skip).firstOrNull()) == 2 && call(sequenceOf(next).firstOrNull()) == 2)
        val map = mutableMapOf("a" to next)
        check(call(map["a"]) == 2 && call(map["b"]) == null && call(lookup(map, "a")) == 2)
        check(call(map.put("a", skip)) == 2 && call(map.remove("a")) == 3)
        check(call(functions.mapNotNull { it.takeIf { f -> f(1) == 2 } }.singleOrNull()) == 2)
    }

    @TestAttribute
    fun storedSlotsReceiveTheFunctionValue() {
        val owner = CallbackOwner(next.takeIf { on })
        check(call(owner.first) == 2)
        owner.second = skip.keepIf(on)
        check(call(owner.second) == 3 && owner.use(next.keepIf(on)) == 2)
        val generic = GenericCallbackOwner(next.takeIf { on })
        generic.second = skip.takeIf { on }
        check(call(generic.first) == 2 && call(generic.second) == 3)
        val derived = object : CallbackOwner(next.takeIf { on }) { override fun use(f: ((Int) -> Int)?) = call(f) }
        check(call(derived.first) == 2 && derived.use(next.takeIf { on }) == 2)
        var captured: ((Int) -> Int)? = null
        val set = { captured = next.takeIf { on } }
        set()
        check(call(captured) == 2)
    }

    @TestAttribute
    fun suspendFunctionValuesAndBodiesPassThroughGenerics() {
        val suspending: suspend (Int) -> Int = { value -> suspendCoroutine<Unit> { it.resume(Unit) }; value + 1 }
        val erased: Any = suspending
        check(erased is Function<*>)
        check(matchesFunctionRootShape<Function<*>>(FunctionRootSuspend()))
        check(runNow { callSuspend(suspending.takeIf { on }) } == 2)
        check(runNow { callSuspend(listOf(suspending).firstOrNull()) } == 2)
        check(runNow {
            val kept = next.takeIf { on }
            suspendCoroutine<Unit> { it.resume(Unit) }
            "${call(kept)} ${call(skip.takeIf { on })}"
        } == "2 3")
    }
}
