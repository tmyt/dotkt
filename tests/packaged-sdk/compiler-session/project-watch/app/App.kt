import graph.*

fun <T> unrelated(value: T): T = value

fun render() = helper().toString() + "/" + expanded { 100 } + "/" + withDefault()

fun main() {
    while (System.Console.ReadLine() != null) println(System.Environment.ProcessId.toString() + "/" + render())
}
