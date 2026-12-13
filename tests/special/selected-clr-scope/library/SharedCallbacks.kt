package scope.callbacks

fun libraryCallback(value: Int): String {
    val render: (Int) -> String = { (it + value).toString() }
    return listOf(1).joinToString(transform = render)
}
