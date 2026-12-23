// Function-typed members that a consumer reaches through a star projection or fills through generic code.
// The caller then no longer sees the delegate type of the slot, only the value it passes.
package roundtrip.functionobjects

interface Key
class Name(val text: String) : Key
class Holder<K : Key>(val key: K, val callback: (K) -> Any?)

abstract class Store<T : Key> {
    var callback: ((T) -> Any?)? = null
    abstract fun <K : T> zero(value: K, action: () -> K?): K?
    abstract fun <K : T> one(value: K, action: (K) -> Any?): Any?
    abstract fun <K : T> two(value: K, action: ((K, Int) -> Int)?): Int?
    abstract fun <K : T> three(value: K, action: (K, Int?, String) -> Int?): Int?
    abstract fun <K : T> four(value: K, action: (K, Double, Char, List<K>) -> K): K
    abstract fun <K : T> five(value: K, action: (K, Int, String?, Long, Boolean) -> Unit)
    abstract fun <K : T> same(value: K, action: (K) -> Any?): Any?
    abstract fun <K : T> hold(value: K, action: (K) -> Any?): Holder<*>
}

class PlainStore<T : Key> : Store<T>() {
    override fun <K : T> zero(value: K, action: () -> K?): K? = action()
    override fun <K : T> one(value: K, action: (K) -> Any?): Any? = action(value)
    override fun <K : T> two(value: K, action: ((K, Int) -> Int)?): Int? = action?.invoke(value, 2)
    override fun <K : T> three(value: K, action: (K, Int?, String) -> Int?): Int? = action(value, null, "three")
    override fun <K : T> four(value: K, action: (K, Double, Char, List<K>) -> K): K = action(value, 4.5, 'c', listOf(value))
    override fun <K : T> five(value: K, action: (K, Int, String?, Long, Boolean) -> Unit) = action(value, 1, null, 3L, true)
    override fun <K : T> same(value: K, action: (K) -> Any?): Any? = action
    override fun <K : T> hold(value: K, action: (K) -> Any?): Holder<*> = Holder(value, action)
}

fun openStore(): Store<*> = PlainStore<Name>()

// A builder that keeps its entries behind a star projection and calls them with the key's own type.
class Entry<K : Any>(val key: K, private val content: (K) -> Any?) { fun run() { content(key) } }
class Provider<K : Any>(val content: (K) -> Any?) { var label: (K) -> Any = { it } }
class Scope<T : Any> {
    private val providers = mutableListOf<Provider<*>>()
    fun <K : T> add(content: (K) -> Any?) { providers.add(Provider(content)) }
    inline fun <reified K : T> entry(noinline content: (K) -> Any?) = add(content)
    @Suppress("UNCHECKED_CAST")
    fun entry(key: T, index: Int): Entry<T> = (providers[index] as Provider<T>).run { Entry(key, content) }
}
inline fun <T : Any> scope(build: Scope<T>.() -> Unit): Scope<T> = Scope<T>().apply(build)

fun <T> appendAndReplace(list: MutableList<T>, value: T) { list.add(value); list.add(0, value); list[1] = value }
fun <V> replaceEach(list: MutableList<V>, value: V) {
    val iterator = list.listIterator()
    while (iterator.hasNext()) { iterator.next(); iterator.set(value) }
    iterator.add(value)
}
fun <V> putAndGet(map: MutableMap<String, V>, value: V): V? { map["a"] = value; return map["a"] }
fun <T> store(array: Array<T>, index: Int, value: T) { array[index] = value }

class ProducerFunction : (Int) -> Int, () -> Int {
    override fun invoke(): Int = 7
    override fun invoke(p1: Int): Int = p1 + 1
}
fun producerFunction(): (Int) -> Int = ProducerFunction()
