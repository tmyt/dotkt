package roundtrip.authoredcollectiondispatch

interface Resettable : MutableCollection<String> {
    override fun clear()
}

interface ResetChild : Resettable

fun directReset(value: Resettable) = value.clear()
fun inheritedReset(value: ResetChild) = value.clear()
fun nativeReset(value: MutableCollection<String>) = value.clear()

open class ResetBase : AbstractMutableCollection<String>(), Resettable {
    var calls: Int = 0
    override val size: Int get() = 0
    override fun iterator(): MutableIterator<String> = arrayListOf<String>().iterator()
    override fun add(element: String): Boolean = false
    override fun clear() { calls += 1 }
}

class ResetDerived : ResetBase(), ResetChild {
    override fun clear() { calls += 10 }
}

fun baseReset(value: ResetBase) = value.clear()
