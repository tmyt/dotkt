package scope.friendfields

internal val initial = 41
internal var mutable = 1

class PublicRestricted internal constructor(val x: Int) {
    constructor(value: String) : this(value.length)
}
