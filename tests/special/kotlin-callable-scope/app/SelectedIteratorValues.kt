import kotlin.collections.NamesakeIterator
import kotlin.collections.SelectedIteratorAlias

private fun <T> readAlias(source: SelectedIteratorAlias<T>): T = source.next()
private fun <T> readInherited(source: NamesakeIterator<T>): T = source.next()

private fun <T> readNext(source: ListIterator<T>): Any? = source.next()
private fun <T> readMutable(source: MutableIterator<T>): T = source.next()
private fun <T> readPrevious(source: MutableListIterator<T>): Any? = source.previous()

fun checkSelectedIteratorValues() {
    check(readAlias(NamesakeIterator(41)) == 41)
    check(readInherited(NamesakeIterator(42)) == 42)
    check(readNext(listOf(43).listIterator()) == 43)
    check(readPrevious(mutableListOf(44).listIterator(1)) == 44)
    check(readMutable(mutableListOf(45).iterator()) == 45)
}
