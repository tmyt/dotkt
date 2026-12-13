// Members reached through a star-projected receiver of a self-bounded owner are rebound to their existential slot
// by the declaration the frontend selected. The consumer reaches each one through the shape that used to be searched
// by name: an abstract member inherited by a child view (no declaration of its own on the child), overloads that
// differ only in nullability, and an accessor pair of a mutable property.
package roundtrip.existentialcustody

interface CustodyBase<T : CustodyBase<T>> {
    fun self(): T
    fun name(): String
    val tag: String
}

interface CustodyChild<T : CustodyChild<T>> : CustodyBase<T> {
    fun child(): String
}

class CustodyLeaf : CustodyChild<CustodyLeaf> {
    override fun self(): CustodyLeaf = this
    override fun name(): String = "leaf"
    override val tag: String get() = "tag"
    override fun child(): String = "child"
}

interface CustodyOverloads<T : CustodyOverloads<T>> {
    fun pick(value: Int): String
    fun pick(value: Int?): String
    fun self(): T
    var label: String
}

class CustodyOverloadLeaf : CustodyOverloads<CustodyOverloadLeaf> {
    override fun pick(value: Int): String = "int:$value"
    override fun pick(value: Int?): String = "nullable:$value"
    override fun self(): CustodyOverloadLeaf = this
    override var label: String = "initial"
}

open class CustodyHolder<T>(private val value: T) {
    fun read(): T = value
    fun read(index: Int?): String = "nullable:$index"
    fun read(index: Int): String = "int:$index"
}
