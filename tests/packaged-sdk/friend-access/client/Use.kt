import friendaccess.Restricted

fun main() {
    println(hiddenOwner())
    println(hiddenArgument())
    check(Restricted(42).item == 42)
}
