package scoped.returncarrier

interface Element
class Item : Element
interface Token<T : Element>
object Expected : Token<Item>

class Provider(private val stored: Token<*>) {
    val projected: Token<*> get() = stored
}

fun token(): Token<*> = Expected
