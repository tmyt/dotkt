package scope.overrideowner

internal open class ShadowBound
internal interface Reader<T : ShadowBound> {
    fun <A : T> read(item: A): A
}
