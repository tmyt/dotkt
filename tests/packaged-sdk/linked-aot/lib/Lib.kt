package linkedaot

fun runCollections() {
    val values = listOf("a", "bb", "ccc")
    println(values.filter { it.length > 1 }.size)
    println(values.map { it.length + 1 }.sum())
}

// This splice contains a classifier lookup, not a direct reference to the companion.
private fun oldLookup(): Any? = inspect { it }

fun runDiscovery() {
    println(producerPath())
    val companion = oldLookup()
    check(companion != null && companion === oldLookup())
    println(companion.toString())
}
