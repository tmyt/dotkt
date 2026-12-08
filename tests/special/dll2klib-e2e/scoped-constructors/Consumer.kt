import System.IO.MemoryStream
import scoped.constructor.Holder
import scoped.constructor.Marked
import scoped.constructor.Tag

private class Relay<A : MemoryStream, B> where B : MemoryStream, B : Tag {
    fun create(marker: Int): Any = Holder<A, B>(marker)
}

fun main() {
    val exact: Any = Holder<Marked<*>, Marked<*>>(42)
    val default: Any = Holder<Marked<*>, Marked<*>>()
    val forwarded = Relay<Marked<*>, Marked<*>>().create(17)
    check(exact.toString() == "42" && default.toString() == "default")
    check(forwarded.toString() == "17")
}
