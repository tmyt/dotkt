package scoped.returncarrier

interface Element
class Item : Element
interface Token<T : Element> {
    fun label(): String
}
object Expected : Token<Item> {
    override fun label(): String = "producer"
}

class Provider(private val stored: Token<*>) {
    val projected: Token<*> get() = stored
}

fun token(): Token<*> = Expected

class Container {
    companion object {
        fun companionLabel(): String = "producer companion"
    }

    class Entry<T>(private val data: T) {
        fun read(): T = data
    }
}

val entries = arrayOf(Container.Entry("producer"))

fun readEntries(values: Array<Container.Entry<String>>): String = values[0].read()

open class Parent<T>(val item: T)
class Derived : Parent<Container.Entry<String?>>(Container.Entry("inherited"))

fun derived() = Derived()

fun companionSlot() = Parent(Container.Companion)

fun companionValues(): List<Container.Companion> = listOf(Container.Companion)

fun readCompanionSlot(slot: Parent<Container.Companion>): String = slot.item.companionLabel()

interface NullableList : List<Int?>

open class CompletionRoot
class CompletionLeaf : CompletionRoot()

interface OrdinaryCompletion {
    suspend fun <U : CompletionRoot> copy(value: U): Any
}

interface CompletionInterface<T> {
    suspend fun <U : T> complete(value: U, pause: suspend () -> Unit): Any
}

interface CompletionSink<T : CompletionRoot> {
    suspend fun <U : T> accept(value: U, pause: suspend () -> Unit)
}

open class CompletionClass<T> {
    open suspend fun <U : T> complete(value: U, pause: suspend () -> Unit): Any {
        pause()
        return "base"
    }
}
