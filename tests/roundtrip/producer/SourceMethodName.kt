package roundtrip.sourcemethodname

class SourceMethodBox<T>(private val item: T) {
    fun same(): T = item

    @kotlin.clr.ClrName("ClrDifferent")
    fun aliased(): T = item
}
