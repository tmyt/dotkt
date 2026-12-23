package DotKt.Runtime.CompilerServices

// Called before bir2cir's invariant native-interface test. That test alone is insufficient:
// dictionary entry storage can be ineligible, and CLR arrays have special interface covariance.
// Reuse the real operation selector, without throwing before the operation's arguments are evaluated.
@PublishedApi
internal fun canUseExactMutableView(receiver: Any, sourceView: Any?, family: Int): Boolean {
    if (sourceView == null) return false
    val preferred = sourceView as StarProjectionType
    val cell = projectedViewCell(receiver, preferred, storesTypes = false) ?: return false
    val bit = 1 shl family
    // Publish allowed before the release store to known; a hit's acquire read needs no monitor.
    if ((cell.known and bit) != 0) return (cell.allowed and bit) != 0
    enterProjectedViewCell(cell)
    try {
        if ((cell.known and bit) != 0) return (cell.allowed and bit) != 0
        val element = preferred.getGenericArguments()[0]
        val nativeFamily = if (family == 4 && receiver is KotlinMutableSetClassifier) 5 else family
        val definition = when (nativeFamily) {
            4 -> "System.Collections.Generic.ISet`1"
            5 -> "System.Collections.Generic.ICollection`1"
            6 -> "System.Collections.Generic.IList`1"
            else -> return false
        }
        val selected = findErasedProjectedView(receiver, definition, definition,
            excludeDictionaryStorage = nativeFamily != 4, elementWitness = element, failOnAmbiguity = false)
        val allowed = selected != null && selected.getGenericArguments()[0] == element
        if (allowed) cell.allowed = cell.allowed or bit
        cell.known = cell.known or bit
        return allowed
    } finally { exitProjectedViewCell(cell) }
}
