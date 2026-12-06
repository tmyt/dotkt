import Probe.StructuralEnumeration.AbstractIteratorFactory

abstract class InvalidSuperIterator : AbstractIteratorFactory() {
    override fun iterator(): Iterator<Int> = super.iterator()
}
