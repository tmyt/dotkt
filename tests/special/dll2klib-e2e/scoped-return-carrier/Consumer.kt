import scoped.returncarrier.Provider
import scoped.returncarrier.token

fun main() {
    val selected = token()
    check(Provider(selected).projected === selected)
}
