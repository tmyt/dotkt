import Probe.StructuralEnumeration.IRefLikePermittingConsumer
import Probe.StructuralEnumeration.RefLikePermittingSource

class InvalidOpenStructuralIterator : IRefLikePermittingConsumer {
    override fun <T> HasNext(source: RefLikePermittingSource<T>): Boolean = source.iterator().hasNext()
}
