package explicitslotprobe

import Probe.*

class MethodChild : ExplicitCollisionCarrier()
class PropertyChild : ExplicitPropertyCollisionCarrier()
class EventChild : ExplicitEventCollisionCarrier()
class SingleChild : ExplicitReimplementationBase()

fun throughInterfaces(m: MethodChild, p: PropertyChild, e: EventChild, s: SingleChild) {
    (m as ILeftExplicitSlot).Pick()
    (p as IRightExplicitPropertySlot).Number = 1
    (e as ILeftExplicitEventSlot).Updated
    (s as IReimplementedSlot).M()
}
