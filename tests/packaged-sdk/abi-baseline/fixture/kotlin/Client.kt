import abi.baseline.*

private fun escape(): Int {
    // This only compiles if the imported transform is still inline.
    transform { return encode(it, 4) }
    error("non-local return was not taken")
}

fun main() {
    println("inline=${transform { it * 2 }}")
    println("non-local=${escape()}")
    val combine = object : Combine {
        override fun mix(left: Int, right: Int): Int = 100 * left - right
    }
    println("dispatch=${route(Step(5), combine, 4)}")
    println("generic=${second("discard", 23)}")
}
