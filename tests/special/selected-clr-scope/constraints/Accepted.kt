package ScopedConstraints

open class LocalArgument
class LocalBound<T : LocalArgument>(val value: ReferenceBox<T>)

fun readSelectedCarrier(): Int = ConstraintApi.Value().Value
fun constructObject() = Fresh<Any>()
fun readLocalReference(): LocalArgument = ConstraintApi.Reference(LocalArgument())
