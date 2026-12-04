package slotcontract

interface Bound<T> {
    fun bounce(f: suspend () -> T): suspend () -> T
    val callback: suspend () -> T
    fun echo(value: T): T
}
