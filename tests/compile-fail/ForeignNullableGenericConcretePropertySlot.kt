// #86 — a CONCRETE virtual property whose type crosses, overridden.
//
// Unlike the abstract accessor case, leaving this getter inherited is sufficient.
// The explicit Kotlin override still has to fill the selected native getter slot.
import plainnet.PropBase
import System.Collections.Generic.List

class CConcreteProp : PropBase() {
    override val Items: List<Int?> get() = List<Int?>()
}

fun main() {
    println(CConcreteProp().Tag.substring(0, 2))
}
