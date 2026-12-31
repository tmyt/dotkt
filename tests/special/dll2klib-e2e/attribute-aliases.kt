package explicitslotprobe

import PropertySlots.ModifiedConstructor
import PropertySlots.ModifiedConstructorAttribute
import PropertySlots.Occupied
import PropertySlots.OccupiedAttribute

@ModifiedConstructorAttribute(42)
class ModifiedAnnotationSite

@ModifiedConstructor(42)
class AliasedAnnotationSite

annotation class AuthoredAttribute

fun expand(value: ModifiedConstructor): ModifiedConstructorAttribute = value
fun abbreviate(value: ModifiedConstructorAttribute): ModifiedConstructor = value

// The real class wins, and the full annotation name remains usable.
@OccupiedAttribute
class CollisionAnnotationSite

fun realDeclaration(): Occupied = Occupied()
