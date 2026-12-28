import FinalInheritedClassImplementation.Joined

class Bare : Joined() {
    override fun Lookup(key: String): String = "kotlin"
}
