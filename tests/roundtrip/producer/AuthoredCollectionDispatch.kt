package roundtrip.authoredcollectiondispatch

interface Resettable : MutableCollection<String> {
    override fun clear()
    override fun add(element: String): Boolean
}

interface ResetChild : Resettable

fun directReset(value: Resettable) = value.clear()
fun inheritedReset(value: ResetChild) = value.clear()
fun nativeReset(value: MutableCollection<String>) = value.clear()
fun directAdd(value: Resettable, element: String) = value.add(element)
fun inheritedAdd(value: ResetChild, element: String) = value.add(element)
fun nativeAdd(value: MutableCollection<String>, element: String) = value.add(element)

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

open class DefaultReset : AbstractMutableCollection<String>() {
    var iteratorCalls = 0
    override val size get() = 0
    override fun add(element: String) = false
    override fun iterator(): MutableIterator<String> {
        iteratorCalls++
        return arrayListOf<String>().iterator()
    }
}

fun inheritedDefaultReset(value: DefaultReset) = value.clear()
