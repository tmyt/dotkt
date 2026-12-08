package scope.classifiers

class Peer {
    fun local() = -1
    class Nested { fun local() = -2 }
}

class AliasTarget { fun local() = -3 }
typealias PeerAlias = AliasTarget

fun sourceSelection(): Int = Peer().local() + Peer.Nested().local()
fun metadataSelection(): Int = makePeer().selected() + makeNested().selected()
fun sourceAlias(value: PeerAlias): Int = value.local()
fun metadataAlias(): Int = makeAliased().selected()
