import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import kotlin.coroutines.*

open class OwnerSuspendSink<in T> {
    open suspend fun <R : T> render(value: R, pause: suspend () -> Unit): String {
        pause()
        val captured = { value.toString() }
        return captured()
    }

    suspend fun <R : T> echo(value: R, pause: suspend () -> Unit): R {
        pause()
        return value
    }

    suspend fun <R : System.Collections.Generic.IReadOnlyCollection<T>> count(value: R, pause: suspend () -> Unit): String {
        pause()
        val alias = value
        check(value.Count == alias.Count)
        return alias.Count.toString()
    }
}

open class OwnerSuspendAnimal
interface OwnerSuspendPet
class OwnerSuspendDog : OwnerSuspendAnimal(), OwnerSuspendPet {
    override fun toString(): String = "dog"
}

class OwnerSuspendAnimalSink : OwnerSuspendSink<OwnerSuspendAnimal>() {
    override suspend fun <R : OwnerSuspendAnimal> render(value: R, pause: suspend () -> Unit): String {
        pause()
        val captured = { "derived:$value" }
        return captured()
    }
}

class OwnerSuspendGenericSink<in T> : OwnerSuspendSink<T>() {
    override suspend fun <R : T> render(value: R, pause: suspend () -> Unit): String {
        pause()
        return "generic:$value"
    }
}

class OwnerSuspendShadowFrame<T>(val owner: T) {
    suspend fun <T> render(value: T, pause: suspend () -> Unit): String {
        pause()
        return "$owner:$value"
    }
}

interface OwnerSuspendDefaultSink<in T> {
    suspend fun <R : T> render(value: R, pause: suspend () -> Unit): String {
        pause()
        return "default:$value"
    }
}
class OwnerSuspendDefaultImpl : OwnerSuspendDefaultSink<Any>

class OwnerSuspendComparer : System.Collections.Generic.IComparer<Any> {
    override fun Compare(x: Any?, y: Any?): Int = x.toString().toInt()
}
class OwnerSuspendCovariantValue<out T>(val item: T) {
    suspend fun <R : System.Collections.Generic.IComparer<T>> render(value: R, pause: suspend () -> Unit): String {
        pause()
        val alias = value
        val read = { alias.Compare(item, item) }
        check(alias.Compare(item, item) == read())
        return value.Compare(item, item).toString()
    }

}

class OwnerSuspendProjectedValue<out T> {
    suspend fun <R : MutableList<in T>> size(value: R, pause: suspend () -> Unit): String {
        pause()
        return value.size.toString()
    }
}

// Resume only after startCoroutine returns, so every call crosses a real suspension boundary.
private fun ownerSuspendRun(expected: String, body: suspend (suspend () -> Unit) -> String) {
    var actual = "pending"
    var pending: Continuation<Unit>? = null
    val pause: suspend () -> Unit = { suspendCoroutine<Unit> { pending = it } }
    val action: suspend () -> String = { body(pause) }
    action.startCoroutine(object : Continuation<String> {
        override val context: CoroutineContext = EmptyCoroutineContext
        override fun resumeWith(result: Result<String>) { actual = result.getOrThrow() }
    })
    assertEquals("pending", actual)
    pending!!.resume(Unit)
    assertEquals(expected, actual)
}

private suspend fun <T> ownerSuspendWithin(block: suspend () -> T): T = block()

private interface OwnerSuspendStore {
    suspend fun <T : Any> find(read: () -> T, pause: suspend () -> Unit): T?
    suspend fun <T : Any> all(read: () -> T, pause: suspend () -> Unit): List<T> {
        pause()
        return listOf(read())
    }
}

private open class OwnerSuspendMemory(private val empty: Boolean = false) : OwnerSuspendStore {
    override suspend fun <T : Any> find(read: () -> T, pause: suspend () -> Unit): T? =
        ownerSuspendWithin { pause(); if (empty) null else read() }

    open suspend fun <T> pets(read: () -> T, pause: suspend () -> Unit): Any
        where T : OwnerSuspendAnimal, T : OwnerSuspendPet {
        pause()
        return listOf(read())
    }
}

class OwnerConstrainedSuspendTests {
    @TestAttribute
    fun ownerAndMethodFramesSurviveSuspensionAndOverrides() {
        val strings: OwnerSuspendSink<String> = OwnerSuspendSink<Any>()
        ownerSuspendRun("text") { pause -> strings.render("text", pause) }
        ownerSuspendRun("text") { pause -> strings.echo("text", pause) }
        val integers: OwnerSuspendSink<Int> = OwnerSuspendSink<Any>()
        ownerSuspendRun("42") { pause -> integers.render(42, pause) }
        ownerSuspendRun("43") { pause -> integers.echo(43, pause).toString() }
        val animals: OwnerSuspendSink<OwnerSuspendDog> = OwnerSuspendAnimalSink()
        ownerSuspendRun("derived:dog") { pause -> animals.render(OwnerSuspendDog(), pause) }
        val generic: OwnerSuspendSink<Int> = OwnerSuspendGenericSink<Any>()
        ownerSuspendRun("generic:44") { pause -> generic.render(44, pause) }
        ownerSuspendRun("owner:17") { pause -> OwnerSuspendShadowFrame("owner").render(17, pause) }
        val defaultSink: OwnerSuspendDefaultSink<String> = OwnerSuspendDefaultImpl()
        ownerSuspendRun("default:text") { pause -> defaultSink.render("text", pause) }
        val covariant: OwnerSuspendCovariantValue<Any> = OwnerSuspendCovariantValue(19)
        ownerSuspendRun("19") { pause -> covariant.render(OwnerSuspendComparer(), pause) }
        val collection = System.Collections.Generic.List<Int>()
        collection.Add(1)
        ownerSuspendRun("1") { pause -> generic.count(collection, pause) }
        val projected: OwnerSuspendProjectedValue<Any> = OwnerSuspendProjectedValue<Int>()
        ownerSuspendRun("2") { pause -> projected.size(mutableListOf<Any>(1, 2), pause) }
        val projectedStrings: OwnerSuspendProjectedValue<String> = OwnerSuspendProjectedValue<Nothing>()
        ownerSuspendRun("1") { pause -> projectedStrings.size(mutableListOf("text"), pause) }
        val store: OwnerSuspendStore = OwnerSuspendMemory()
        ownerSuspendRun("text") { pause -> store.find({ "text" }, pause)!! }
        ownerSuspendRun("empty") { pause -> OwnerSuspendMemory(true).find({ 42 }, pause)?.toString() ?: "empty" }
        ownerSuspendRun("42") { pause -> store.all({ 42 }, pause).single().toString() }
        ownerSuspendRun("dog") { pause -> (OwnerSuspendMemory().pets({ OwnerSuspendDog() }, pause) as List<*>).single().toString() }
    }
}
