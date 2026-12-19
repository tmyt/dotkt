class void(val value: Int)
class long<T>(val item: T) {
    class Nested(val item: void)
}

fun readItem(x: long<*>): Any? = x.item
fun defaultValue(x: void = void(23)): void = x
inline fun inlineValue(n: () -> Int): void = void(n())
