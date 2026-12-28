import backendsession.selected

fun answer(): String = selected(2)

inline fun <reified E : Enum<E>> parse(name: String): E = enumValueOf<E>(name)
