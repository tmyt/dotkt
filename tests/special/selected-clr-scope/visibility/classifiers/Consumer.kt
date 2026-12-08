package scope.classifiers.consumer

import scope.classifiers.Peer
import scope.classifiers.PeerAlias
import scope.classifiers.makeNested
import scope.classifiers.makePeer

fun fromMetadata(): Int = makePeer().selected() + makeNested().selected()
fun fromImport(): Int = Peer().selected() + Peer.Nested().selected()
fun fromAlias(peer: PeerAlias): Int = peer.selected()
