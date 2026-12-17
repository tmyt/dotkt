package scope.consumer

import scope.collections.LibraryList

private class RuntimeFunction : (Int) -> Int {
    override fun invoke(value: Int): Int = value * 2
}

private class RuntimeList : List<Int> by listOf(42)

private class RuntimeDerivedList : LibraryList<Int>(42) {
    override fun get(index: Int): Int = super.get(index) + 1
}

fun checkRuntimeContractProviders() {
    val source: (Int) -> Int = RuntimeFunction()
    check(source(21) == 42)
    val callback: () -> Any = { "selected" }
    check(System.Func1<Any>(callback)() == "selected")
    val values: List<Int> = RuntimeList()
    check(values.size == 1 && values[0] == 42)
    val inherited: List<Int> = RuntimeDerivedList()
    check(inherited.size == 1 && inherited[0] == 43)
    val mutable: MutableList<Int> = mutableListOf(1)
    val projected: MutableList<in Int> = mutable
    projected.add(21)
    projected[0] = 42
    projected.removeAt(1)
    check(mutable == listOf(42))
}
