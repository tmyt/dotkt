package explicitslotprobe

import Probe.*

class MethodChild : ExplicitCollisionCarrier()
class PropertyChild : ExplicitPropertyCollisionCarrier()
class IndexerChild : ExplicitIndexerCollisionCarrier()
class EventChild : ExplicitEventCollisionCarrier()
class SingleChild : ExplicitReimplementationBase()

fun throughInterfaces(m: MethodChild, p: PropertyChild, i: IndexerChild, e: EventChild, s: SingleChild) {
    (m as ILeftExplicitSlot).Pick()
    (p as IRightExplicitPropertySlot).Number = 1
    (i as ILeftExplicitIndexerSlot)[0] = 1
    (i as IRightExplicitIndexerSlot)[0]
    (e as ILeftExplicitEventSlot).Updated
    (s as IReimplementedSlot).M()
}
