package scope.consumer

private class RuntimeFunction : (Int) -> Int {
    override fun invoke(value: Int): Int = value * 2
}

private class RuntimeList : List<Int> by listOf(42)

fun checkRuntimeContractProviders() {
    val source: (Int) -> Int = RuntimeFunction()
    check(source(21) == 42)
    val callback: () -> Any = { "selected" }
    check(System.Func1<Any>(callback)() == "selected")
    val values: List<Int> = RuntimeList()
    check(values.size == 1 && values[0] == 42)
}
