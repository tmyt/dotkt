package scoped.constructor

import System.IO.MemoryStream

interface Tag
class Marked<T> : MemoryStream(), Tag

class Holder<A : MemoryStream, B> where B : MemoryStream, B : Tag {
    private val chosen: String
    constructor() { chosen = "default" }
    constructor(marker: Int) { chosen = "$marker" }
    override fun toString(): String = chosen
}
