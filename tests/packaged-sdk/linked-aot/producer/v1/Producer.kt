package linkedaot

import kotlin.reflect.full.companionObjectInstance

class Owner {
    companion object {
        override fun toString(): String = "original-companion"
    }
}

fun producerPath(): String = Owner.Companion.toString()
inline fun inspect(block: (Any?) -> Any?): Any? = block(Owner::class.companionObjectInstance)
