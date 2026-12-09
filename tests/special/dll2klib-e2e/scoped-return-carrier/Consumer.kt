package scoped.returncarrier

interface Token<T : Element> {
    fun label(): String
}

private object Local : Token<Item> {
    override fun label(): String = "local"
}

class Container {
    class Entry<T>(private val data: T) {
        fun read(): T = data
    }
}

fun main() {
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
}
