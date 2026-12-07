import Probe.StructuralEnumeration.RefLikeElementSource

fun consumeRefLikeElement() {
    val iterator = RefLikeElementSource().iterator()
    check(iterator.hasNext())
    iterator.next()
}
