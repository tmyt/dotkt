package scoped.owner

import kotlin.clr.ClrField

// The declarations the consumer's Kotlin classpath selects. Namesake.kt declares the same CLR names with other
// members in another reference that the consumer only compiles and runs against.
open class Base {
    open fun origin(): String = "selected-base"
}

class Item : Base() {
    @ClrField val field: Int = 41
    val property: String get() = "selected-property"
    fun call(): String = "selected-call"
    override fun origin(): String = "selected-item"
    suspend fun suspended(): String = "selected-suspend"

    companion object {
        fun make(): Item = Item()
        val label: String get() = "selected-companion"
    }
}

class Holder<T>(val value: T) {
    fun describe(): String = "selected-holder"
}

fun holderOf(value: Item): Holder<*> = Holder(value)

// `Box` here, `Box<T>` (CLR `Box`1`) in the namesake.
class Box {
    fun size(): Int = 1
}

class Twin {
    fun who(): String = "selected-twin"
}

fun selectedTwin(): String = Twin().who()
