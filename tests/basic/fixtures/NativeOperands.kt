import kotlin.clr.byref

class NativeOperandView {
    fun load() = System.GC.KeepAlive(this)
    fun boxed(value: Int) = System.GC.KeepAlive(value)
    fun invoke(action: NativeOperandView.() -> Unit) = action()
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

    fun enqueue(queue: System.Collections.Queue, value: Any) {
        queue.Enqueue(value)
    }

    fun snapshotReceiver(value: Any): Int {
        val original = System.Collections.Queue()
        var queue = original
        queue.Enqueue(if (queue === original) { queue = System.Collections.Queue(); value } else null)
        return original.Count
    }

    fun snapshot(other: NativeOperandView, value: Any): Boolean {
        var first = this
        return System.Object.ReferenceEquals(first, if (first === this) { first = other; value } else other)
    }
}
