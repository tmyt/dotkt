package roundtrip.sourceowner

class Cell<T>(var value: T)
open class Base<T>(value: T?) { val cell = Cell<T?>(value) }
class Derived<A, B>(val tag: A, value: B?) : Base<B>(value)
class NullableDerived(value: Int?) : Base<Int?>(value)
class NullableLayer<T>(value: T?) : Base<T?>(value)

interface Contract<T> { val box: Cell<T?> }
open class ContractBase<T>(value: T?) : Contract<T> {
    override val box = Cell<T?>(value)
}
class ContractDerived<A, B>(val tag: A, value: B?) : ContractBase<B>(value)

interface Root<T> {
    val item: Cell<T?>
    fun echo(value: T): T
}
interface Mid<T> : Root<T> {
    override fun echo(value: T): T
}
interface Leaf<T> : Mid<T>
class LeafImpl(value: Int?) : Leaf<Int?> {
    override val item = Cell<Int?>(value)
    override fun echo(value: Int?): Int? = value
}
fun <T> echoLeaf(leaf: Leaf<T>, value: T): T = leaf.echo(value)

interface DefaultRoot<T> { val answer: Int get() = 47 }
interface DefaultMid<T> : DefaultRoot<T>
interface DefaultLeaf : DefaultMid<Int?>
class DefaultLeafImpl : DefaultLeaf

open class ForwardRoot<T> { fun ping(): String = "ping" }
open class ForwardMiddle<T>(val saved: T) : ForwardRoot<T>()
