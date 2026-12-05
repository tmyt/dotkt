import callableScope.fromA
import callableScope.fromB
import callableScope.GenericTwin
import callableScope.StaticTwin
import callableScope.representationA
import callableScope.representationB

fun main() {
    check(fromA { it + 1 } == 23)
    check(fromB { it + 1 } == 45)
    check(representationA() == 63)
    check(representationB() == 123)
    check(GenericTwin.companionValue() == 31)
    check(StaticTwin.staticValue() == 32)
}
