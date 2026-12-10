import ScopedIndexers.Indexed
import ScopedIndexers.Middle

private var written = 0

private class SelectedOverride : Middle() {
    override operator fun get(index: Int): Int = super.get(index) + 5

    override operator fun set(index: Int, value: Int) {
        written = value + index
        super.set(index, value)
    }
}

fun main() {
    val base: Indexed = SelectedOverride()
    base[2] = 8
    check(written == 10 && base[2] == 7)
}
