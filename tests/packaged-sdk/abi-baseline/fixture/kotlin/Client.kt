import abi.baseline.*
import kotlin.coroutines.*
import kotlin.reflect.KTypeParameter
import kotlin.reflect.full.companionObjectInstance

// The frontend selects the redeclaration and an inherited CLR binding.
private fun <T> clearViews(list: MutableList<T>, set: MutableSet<T>) {
    list.clear()
    set.clear()
}

private fun escape(): Int {
    // This only compiles if the imported transform is still inline.
    transform { return encode(it, 4) }
    error("non-local return was not taken")
}

private fun verifyReplayTargets(replacement: Boolean) {
    val expected = if (replacement) "61/73/89" else "17/23/37"
    inspectReplayTargets(ReplayStep()) { field, slot, method ->
        val actual = "$field/$slot/$method"
        check(actual == expected) { "Expected field/slot/method $expected, got $actual" }
        return
    }
    error("non-local return from inspectReplayTargets was not taken")
}

fun main(args: Array<String>) {
    verifyReplayTargets(args.size == 1 && args[0] == "--selected-replacement")
    val list = mutableListOf(1)
    val set = mutableSetOf(2)
    clearViews(list, set)
    check(list.isEmpty() && set.isEmpty())
    check(Step::class.companionObjectInstance === Step.Companion)
    val shape = declaredShape<Int> { it }
    check(shape.arguments.single().type!!.classifier is KTypeParameter)
    check(shape == producerShape() && shape != distinctShape<Int>())
    println("inline=${transform { it * 2 }}")
    println("non-local=${escape()}")
    val combine = object : Combine {
        override fun mix(left: Int, right: Int): Int = 100 * left - right
    }
    println("dispatch=${route(Step(5), combine, 4)}")
    println("generic=${second("discard", 23)}")

    val shared: NullableTexts = arrayOf("first", null)
    var calls = 0
    val updated = updateSharedTexts(shared) { value ->
        when (++calls) {
            1 -> { check(value == "first"); null }
            2 -> { check(value == null && shared[0] == null); "second" }
            else -> error("unexpected shared-text callback")
        }
    }
    check(updated === shared && calls == 2 && shared[0] == null && shared[1] == "second")
    println("shared=${shared[0]}/${shared[1]}")
    // The star reads its declared bound. The selected overload must
    // exclude the more specific HIDDEN entry in either producer image.
    val source: StepSource<*> = StepSource(Step(7))
    val current: Step = source.current
    check(selectText(current) == "public:$current")
    // CLR type arguments alone cannot distinguish these two calls.
    check(StepSource.accepts<String?>("same") && !StepSource.accepts<String>("same"))
    println("visibility=${selectText("text")}")

    var pending: Continuation<Int>? = null
    var answer: Int? = null
    val deferred: suspend () -> Int = {
        resumeThrough { suspendCoroutine<Int> { pending = it } }
    }
    deferred.startCoroutine(Continuation(EmptyCoroutineContext) { answer = it.getOrThrow() })
    check(answer == null)
    checkNotNull(pending).resume(40)
    println("resumed=$answer")
}
