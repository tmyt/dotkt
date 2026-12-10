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

interface MapperBase<T> { fun map(value: T): T }
fun interface InheritedMapper<T> : MapperBase<T>
fun <T> mapInherited(mapper: InheritedMapper<T>, value: T): T = mapper.map(value)

interface SuspendRoot<T> { suspend fun echo(value: T): T }
interface SuspendMid<T> : SuspendRoot<T> { override suspend fun echo(value: T): T }
interface SuspendLeaf<T> : SuspendMid<T>
suspend fun <T> echoSuspendLeaf(leaf: SuspendLeaf<T>, value: T): T = leaf.echo(value)

interface DefaultRoot<T> { val answer: Int get() = 47 }
interface DefaultMid<T> : DefaultRoot<T>
interface DefaultLeaf : DefaultMid<Int?>
class DefaultLeafImpl : DefaultLeaf

open class ForwardRoot<T> { fun ping(): String = "ping" }
open class ForwardMiddle<T>(val saved: T) : ForwardRoot<T>()
