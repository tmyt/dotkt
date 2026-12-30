package fixture

annotation class Scope
class Group {
    private var active = false
    fun begin(id: Int) { active = true }
    fun end() { check(active); println("end") }
}

// A second read would leave the original group open.
val current: Group get() = Group()
@Scope fun render() { println(answer()) }
fun main() { render() }
