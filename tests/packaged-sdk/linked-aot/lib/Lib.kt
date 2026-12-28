package linkedaot

fun runCollections() {
    val values = listOf("a", "bb", "ccc")
    println(values.filter { it.length > 1 }.size)
    println(values.map { it.length + 1 }.sum())
}
