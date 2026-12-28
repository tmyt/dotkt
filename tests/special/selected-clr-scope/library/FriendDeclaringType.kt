package scope.friendowner

internal class HiddenOwner(val value: Int) {
    fun read() = value
    class Nested(val value: Int)
}

internal fun makeHiddenOwner() = HiddenOwner(42)

class PublicOwner(val value: Int)
