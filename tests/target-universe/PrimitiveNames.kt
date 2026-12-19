package System

class String
class Int32

private fun echo(value: String): String = value
private fun echo(value: kotlin.String): kotlin.String = value
private fun echo(value: Int32): Int32 = value
private fun echo(value: Int): Int = value

fun checkPrimitiveNames() {
    val text = String()
    val number = Int32()
    check(echo(text) === text && echo("text") == "text")
    check(echo(number) === number && echo(42) == 42)
}
