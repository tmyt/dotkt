package scoped.returncarrier

import producerText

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
}
