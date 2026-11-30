package kotlin.collections

// In AbstractList.equals the instance is the innermost implicit receiver.
// Bind its ordered comparison to the CLR implementation; calls explicitly
// qualified by AbstractList.Companion still select the upstream helper.
internal expect fun AbstractList<*>.orderedEquals(left: AbstractList<*>, other: List<*>): Boolean
