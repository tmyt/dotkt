package scope.overrideowner

open class SelectedBound
interface Reader<T : SelectedBound> {
    fun <A : T> read(item: A): A
}
typealias SelectedReader<T> = Reader<T>

interface PlainReader {
    fun <T> read(item: T): T
}
