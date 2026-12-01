import roundtrip.authoredcollectiondispatch.*

fun importedDirectReset(value: Resettable) = value.clear()
fun importedInheritedReset(value: ResetChild) = value.clear()
fun importedDirectAdd(value: Resettable, element: String) = value.add(element)
fun importedInheritedAdd(value: ResetChild, element: String) = value.add(element)
