import roundtrip.authoredcollectiondispatch.*

fun importedDirectReset(value: Resettable) = value.clear()
fun importedInheritedReset(value: ResetChild) = value.clear()
