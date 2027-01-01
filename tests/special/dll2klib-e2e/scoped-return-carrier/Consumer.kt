package scoped.returncarrier

import producerText
import System.Collections.Generic.List as NativeList
import System.Func1
import System.Threading.Tasks.Task

interface Token<T : Element> {
    fun label(): String
}

private object Local : Token<Item> {
    override fun label(): String = "local"
}

class Container {
    companion object {
        fun companionLabel(): String = "local companion"
    }

    class Entry<T>(private val data: T) {
        fun read(): T = data
    }
}

class InterfaceCompletion<T> : CompletionInterface<T> {
    override suspend fun <U : T> complete(value: U, pause: suspend () -> Unit): String {
        pause()
        return "interface"
    }
}

class ClassCompletion : CompletionClass<CompletionRoot>() {
    override suspend fun <U : CompletionRoot> complete(value: U, pause: suspend () -> Unit): String {
        pause()
        return "class"
    }
}

private class OrdinaryImplementation : OrdinaryCompletion {
    override suspend fun <U : CompletionRoot> copy(value: U): NativeList<U> =
        NativeList<U>().apply { Add(value) }
}

private class KotlinSink(private val expected: CompletionLeaf) : CompletionSink<CompletionRoot> {
    private var calls = 0

    override suspend fun <U : CompletionRoot> accept(value: U, pause: suspend () -> Unit) {
        check(value === expected && ++calls == 1)
        pause()
    }
}

fun completionSink(expected: CompletionLeaf): CompletionSink<CompletionRoot> = KotlinSink(expected)
fun retainCompletionSink(sink: CompletionSink<CompletionRoot>): CompletionSink<CompletionRoot> = sink
fun optionalSink(sink: CompletionSink<CompletionRoot>?): CompletionSink<CompletionRoot>? = sink

open class SinkRegistry(private var current: CompletionSink<CompletionRoot>) {
    operator fun get(key: String): CompletionSink<CompletionRoot> = current
    open operator fun set(key: String, value: CompletionSink<CompletionRoot>) { current = value }
}

fun enqueueSink(sink: CompletionSink<CompletionRoot>, queue: System.Collections.Generic.Queue<CompletionRoot>): CompletionSink<CompletionRoot> {
    queue.Enqueue(CompletionLeaf())
    return sink
}

suspend fun acceptFromKotlin(receiver: CompletionSink<CompletionRoot>, value: CompletionLeaf) {
    receiver.accept(value) { error("The native sink does not invoke the callback") }
}

fun completionPause(): Any = suspend { }

suspend fun completeFromKotlin(
    receiver: CompletionClass<CompletionRoot>, value: CompletionLeaf, pause: Func1<Task>,
): Any = receiver.complete(value) { pause().await() }

suspend fun completeFromKotlin(
    receiver: CompletionInterface<CompletionRoot>, value: CompletionLeaf, pause: Func1<Task>,
): Any = receiver.complete(value) { pause().await() }

suspend fun main() {
    val local: Token<*> = Local
    check(local.label() == "local")
    val selected = token()
    check(selected.label() == "producer")
    check(Provider(selected).projected === selected)
    val localEntries = arrayOf(Container.Entry("local"))
    check(localEntries[0].read() == "local")
    check(entries[0].read() == "producer")
    check(readEntries(entries) == "producer")
    check(derived().item.read() == "inherited")
    check(Container.companionLabel() == "local companion")
    check(companionSlot().item.companionLabel() == "producer companion")
    check(companionValues()[0] === companionSlot().item)
    check(readCompanionSlot(companionSlot()) == "producer companion")
    check(producerText().number == 37)
    val throughInterface: CompletionInterface<CompletionRoot> = InterfaceCompletion<CompletionRoot>()
    val throughClass: CompletionClass<CompletionRoot> = ClassCompletion()
    check(throughInterface.complete(CompletionLeaf()) {} == "interface")
    check(throughClass.complete(CompletionLeaf()) {} == "class")
    val ordinary: OrdinaryCompletion = OrdinaryImplementation()
    val leaf = CompletionLeaf()
    check((ordinary.copy(leaf) as NativeList<CompletionLeaf>)[0] === leaf)
}
