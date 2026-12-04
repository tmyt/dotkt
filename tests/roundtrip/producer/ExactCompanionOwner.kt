// Keep these in the root package: the space must be the first character of the CLR name.
class ` ExactCompanionOwner` {
    companion object { fun value(): Int = 42 }
}

class ExactCompanionOwner {
    companion object { fun value(): Int = 17 }
}
