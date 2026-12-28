open class TargetBase(val number: Int) {
    protected open fun read() = number
}

class TargetDerived(number: Int) : TargetBase(number) {
    override fun read() = -1
    internal inline fun inlineBase(transform: (Int) -> Int) = transform(super.read())
    fun deferredBase(): () -> Int = { super.read() }
}
