package scoped.constructor

import System.IO.MemoryStream
import scoped.contract.ImportedTag

open class Base : MemoryStream()
interface Tag
class Marked<T> : Base(), Tag, ImportedTag<Int>

class Holder<A : Base, B> where B : Base, B : Tag, B : ImportedTag<Int> {
    private val chosen: String
    constructor() { chosen = "default" }
    constructor(marker: Int) { chosen = "$marker" }
    override fun toString(): String = chosen
}
