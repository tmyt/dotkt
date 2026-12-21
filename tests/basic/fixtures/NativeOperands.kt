import kotlin.clr.byref

class NativeOperandView {
    fun load() = System.GC.KeepAlive(this)
    fun typed(other: NativeOperandView) {
        val local = other
        System.GC.KeepAlive(other)
        System.GC.KeepAlive(local)
    }
    fun dynamic(value: Any) {
        val local = value
        System.GC.KeepAlive(local)
    }
    fun vector(value: Array<Any>) = System.GC.KeepAlive(value)
    fun <T> generic(value: T) = System.GC.KeepAlive(value)
    fun swap(value: Any) {
        var x = value
        System.Threading.Interlocked.Exchange<Any>(byref(x), this)
    }
    fun mixed(value: Any) = System.Object.ReferenceEquals(this, value)
    fun list(value: System.Collections.IList) = System.GC.KeepAlive(value)
    fun clear(value: System.Array) = System.Array.Clear(value, 0, 0)
    fun batch(a: Any, b: Any) = System.Object.ReferenceEquals(a, b)

    fun snapshot(other: NativeOperandView, value: Any): Boolean {
        var first = this
        return System.Object.ReferenceEquals(first, if (first === this) { first = other; value } else other)
    }
}
