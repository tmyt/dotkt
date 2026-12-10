import ScopedIndexers.Indexed
import ScopedIndexers.IndexedFace
import ScopedIndexers.Middle

private var written = 0

private class SelectedOverride : Middle() {
    override operator fun get(index: Int): Int = super.get(index) + 5

    override operator fun set(index: Int, value: Int) {
        written = value + index
        super.set(index, value)
    }
}

private class InterfaceFirst : IndexedFace, Middle() {
    override operator fun get(index: Int): Int = index + 100
}

private class BaseFirst : Middle(), IndexedFace {
    override operator fun get(index: Int): Int = index + 200
}

fun main() {
    val base: Indexed = SelectedOverride()
    base[2] = 8
    check(written == 10 && base[2] == 7)
    val interfaceFirst = InterfaceFirst()
    val baseFirst = BaseFirst()
    check((interfaceFirst as Indexed)[2] == 102)
    check((interfaceFirst as IndexedFace)[2] == 102)
    check((baseFirst as Indexed)[2] == 202)
    check((baseFirst as IndexedFace)[2] == 202)
}
