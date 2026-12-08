import scoped.constructor.Holder
import scoped.constructor.Marked

fun main() {
    val exact: Any = Holder<Marked<*>, Marked<*>>(42)
    val default: Any = Holder<Marked<*>, Marked<*>>()
    check(exact.toString() == "42" && default.toString() == "default")
}
