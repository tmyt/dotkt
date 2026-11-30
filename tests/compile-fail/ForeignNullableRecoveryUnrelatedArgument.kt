import fgn.Api

private var escapedNullableCollection: Any? = null
private fun rememberNullableCollection(value: Any?): Any? {
    escapedNullableCollection = value
    return setOf("separate result")
}

fun main() {
    // The classifier consumes remember's separate result, not this foreign
    // argument. A result-only recovery edge cannot authorize its escape.
    println(rememberNullableCollection(Api().MakeReadonly()) as? Set<*>)
}
