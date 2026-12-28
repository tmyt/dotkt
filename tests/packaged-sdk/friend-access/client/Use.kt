import friendaccess.GenericSecret
import friendaccess.PublicBox
import friendaccess.Restricted
import friendaccess.makeSecret

fun hiddenOwner() = GenericSecret(42).item
fun hiddenArgument() = PublicBox(makeSecret()).item.x

fun main() {
    println(hiddenOwner())
    println(hiddenArgument())
    check(Restricted(42).item == 42)
}
