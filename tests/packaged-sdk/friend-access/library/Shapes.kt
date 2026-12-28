package friendaccess

internal class Secret(val x: Int)
internal fun makeSecret() = Secret(42)
class PublicBox<T>(val item: T)
internal class GenericSecret<T>(val item: T)
internal class Restricted<T> internal constructor(internal val item: T)
