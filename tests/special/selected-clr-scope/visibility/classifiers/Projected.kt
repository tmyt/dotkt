package scope.classifiers

class Peer {
    fun selected(): Int = 42
    class Nested {
        fun selected(): Int = 42
    }
}

class AliasTarget {
    fun selected(): Int = 42
}

typealias PeerAlias = AliasTarget

fun makePeer(): Peer = Peer()
fun makeNested(): Peer.Nested = Peer.Nested()
fun makeAliased(): PeerAlias = AliasTarget()
