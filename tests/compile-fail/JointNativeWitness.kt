import ProjectedNativeBase.*

class Leaf<T> : Root(), IMark
class Record<A> : IRelated<A, A, SplitPair<A, A>> where A : Root, A : IMark
class Factory<A> where A : Root, A : IMark { fun make() = Record<A>() }

fun main() { Factory<Leaf<*>>() }
