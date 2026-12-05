import callableScope.fromA
import callableScope.fromB

fun main() {
    check(fromA { it + 1 } == 23)
    check(fromB { it + 1 } == 45)
}
