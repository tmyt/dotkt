package defaultprobe

import Probe.DefaultCarrier1
import Probe.DefaultCarrier2
import Probe.DefaultPropertyCarrier
import Probe.DefaultIndexerCarrier
import Probe.DefaultEventCarrier
import Probe.ConstructedDefaultCarrier
import Probe.ExternalDefaultCarrier
import Probe.ExplicitDefaultCarrier
import Probe.ExplicitIndexerCarrier
import Probe.ExplicitEventCarrier
import Probe.ExternalExplicitEventCarrier
import Probe.PublicAndExplicitEventCarrier
import Probe.ExplicitShapeCarrier
import Probe.GenericDefaultCarrier
import Probe.OpenGenericDefaultCarrier
import Probe.IPublicDefaultSlot
import Probe.IPublicDefaultProperty
import Probe.IPublicDefaultIndexerSlot
import Probe.IPublicGenericDefaultSlot
import Probe.IPublicNullabilityDefaultSlot
import Probe.IPublicReabstractMethod
import Probe.IPublicReabstractMethodBase
import Probe.IPublicReabstractProperty
import Probe.IPublicReabstractPropertyBase
import Probe.IPublicReabstractEvent
import Probe.IPublicReabstractEventBase
import Probe.IPublicExplicitEventSlot
import Probe.IPublicExplicitShapeSlot
import Probe.InheritedPublicAndExplicitEventCarrier
import Probe.NullabilityDefaultCarrier
import Probe.Contracts.IExternalDefaultSlot
import Probe.Contracts.IExternalExplicitEventSlot
import kotlin.clr.clrEvent

class K1 : DefaultCarrier1()

class K2 : DefaultCarrier2()

class ConstructedK : ConstructedDefaultCarrier()

class GenericK : GenericDefaultCarrier()

class ExternalK : ExternalDefaultCarrier()

class ExplicitK : ExplicitDefaultCarrier()

class PropertyK : DefaultPropertyCarrier()

class NullabilityK : NullabilityDefaultCarrier()

class IndexerK : DefaultIndexerCarrier()

class ExplicitIndexerK : ExplicitIndexerCarrier()

class EventK : DefaultEventCarrier()

class ExplicitEventK : ExplicitEventCarrier()

class ExternalExplicitEventK : ExternalExplicitEventCarrier()

class PublicAndExplicitEventK : PublicAndExplicitEventCarrier()

class InheritedPublicAndExplicitEventK : InheritedPublicAndExplicitEventCarrier()

class ExplicitShapeK : ExplicitShapeCarrier()

class OpenGenericK : OpenGenericDefaultCarrier<String>()

class ReabstractMethodK : IPublicReabstractMethod {
    override fun Required(): Int = 3
}

class ReabstractPropertyK : IPublicReabstractProperty {
    override val RequiredValue: Int get() = 4
}

class ReabstractEventK : IPublicReabstractEvent {
    override val RequiredChanged by clrEvent()
}

fun main() {
    val first: IPublicDefaultSlot = K1()
    val second: IPublicDefaultSlot = K2()
    first.M()
    second.M()
    K1().M()
    K2().M()
    val constructed: IPublicDefaultSlot = ConstructedK()
    constructed.M()
    val generic: IPublicGenericDefaultSlot<String> = GenericK()
    val external: IExternalDefaultSlot = ExternalK()
    val explicit: IExternalDefaultSlot = ExplicitK()
    val property: IPublicDefaultProperty = PropertyK()
    val nullable: String? = (NullabilityK() as IPublicNullabilityDefaultSlot).Normalize("ok")
    val indexer: IPublicDefaultIndexerSlot = IndexerK()
    val explicitIndexer: IPublicDefaultIndexerSlot = ExplicitIndexerK()
    EventK()
    val explicitEvent = ExplicitEventK()
    val externalExplicitEvent = ExternalExplicitEventK()
    val publicAndExplicitEvent = PublicAndExplicitEventK()
    val explicitShape: IPublicExplicitShapeSlot = ExplicitShapeK()
    val openGeneric: IPublicGenericDefaultSlot<String> = OpenGenericK()
    val reabstractMethod: IPublicReabstractMethodBase = ReabstractMethodK()
    val reabstractProperty: IPublicReabstractPropertyBase = ReabstractPropertyK()
    val reabstractEvent = ReabstractEventK()
    var observed = 0
    (explicitEvent as IPublicExplicitEventSlot).Changed.subscribe { observed += it }
    (externalExplicitEvent as IExternalExplicitEventSlot).Changed.subscribe { observed += it }
    (externalExplicitEvent as IExternalExplicitEventSlot).Changed.subscribe { observed += it * 10 }
    publicAndExplicitEvent.Changed.subscribe { observed += it }
    (publicAndExplicitEvent as IPublicExplicitEventSlot).Changed.subscribe { observed += it * 10 }
    (reabstractEvent as IPublicReabstractEventBase).RequiredChanged.subscribe { observed += it }
    explicitEvent.Raise(4)
    externalExplicitEvent.Raise(5)
    check(observed == 59)
    publicAndExplicitEvent.RaisePublic(2)
    check(observed == 61)
    publicAndExplicitEvent.RaiseExplicit(3)
    check(observed == 91)
    val inheritedEvent = InheritedPublicAndExplicitEventK()
    var inheritedTrace = ""
    val publicToken = inheritedEvent.Changed.subscribe { inheritedTrace += "p$it" }
    val explicitToken = (inheritedEvent as IPublicExplicitEventSlot).Changed.subscribe { inheritedTrace += "e$it" }
    inheritedEvent.RaisePublic(2)
    inheritedEvent.RaiseExplicit(3)
    publicToken.close()
    explicitToken.close()
    inheritedEvent.RaisePublic(4)
    inheritedEvent.RaiseExplicit(5)
    check(inheritedTrace == "p2e3")
    reabstractEvent.RequiredChanged.invoke(5)
    val directNullable: String? = explicitShape.Normalize(null)
    val omittedNullable: String? = explicitShape.Normalize()
    val explicitText: String? = explicitShape.Text
    val explicitIndex: String? = explicitShape[null]
    println(generic.Echo("ok").length + openGeneric.Echo("ok").length - 2 +
        external.Value() + explicit.Value() + property.Number +
        (nullable?.length ?: 0) - 2 + indexer[3] + explicitIndexer[3] +
        indexer["ab"] + explicitIndexer["ab"] + observed +
        (directNullable?.length ?: 0) + (omittedNullable?.length ?: 0) +
        (explicitText?.length ?: 0) + (explicitIndex?.length ?: 0) +
        reabstractMethod.Required() + reabstractProperty.RequiredValue)
}
