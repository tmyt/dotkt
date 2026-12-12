// Unbound member references through a star projection must keep the selected overload. Same-name overloads and a
// same-name member on a different-arity owner make every reference distinguishable only by its declaration identity.
package starmemberrefs

open class StarRefBox<T>(private val value: T) {
    fun read(): T = value
    fun read(index: Int): String = "read($index)"
    open fun describe(): String = "box"
}

interface StarRefSource<T> {
    fun read(): T
    fun read(index: Int): Int
}

class StarRefIntSource : StarRefSource<Int> {
    override fun read(): Int = 7
    override fun read(index: Int): Int = index * 2
}

class StarRefPair<A, B>(private val first: A) {
    fun read(): A = first
}
