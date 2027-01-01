package linkedaot

class Owner {
    companion object {
        override fun toString(): String = "retained-companion"
    }
}

// Only an already-emitted client still performs the companion lookup.
fun producerPath(): String = "replacement-path"
inline fun inspect(block: (Any?) -> Any?): Any? = block(null)
