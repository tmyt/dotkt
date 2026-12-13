package scoped.owner

// Same CLR type names as Selected.kt, different members. Every use in the consumer must still bind to Selected.kt.
open class Base {
    open fun other(): String = "namesake-base"
}

class Item {
    fun unrelated(): Int = 0

    companion object {
        fun other(): Int = 0
    }
}

class Holder<T>(val other: T) {
    fun unrelated(): Int = 0
}

class Box<T>(val content: T) {
    fun size(): Int = 2
}

class Twin {
    fun who(): String = "namesake-twin"
}
