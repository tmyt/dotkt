package DotKt.Runtime.CompilerServices

// A successful cast alone doesn't prove the selected view: a variant list
// may expose another closure and a dictionary can supply storage faces.
// Only test the exact preference; ambiguity and missing views belong to
// the original operation, which can still dispatch to an authored slot.
@PublishedApi
internal fun canUseExactView(receiver: Any, sourceView: Any?, family: Int): Boolean {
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
        // A nominal Kotlin Set uses the Collection ABI, even when it also
        // implements a foreign Set interface. Do not select that second face.
        if (family == 1 && receiver is KotlinSetClassifier) {
            cell.known = cell.known or bit
            return false
        }
        val nativeFamily = if (family == 4 && receiver is KotlinMutableSetClassifier) 5 else family
        val definition = when (nativeFamily) {
            0 -> (System.Collections.Generic.IReadOnlyCollection::class as StarProjectionType)
            1 -> (System.Collections.Generic.IReadOnlySet::class as StarProjectionType)
            2 -> (System.Collections.Generic.IEnumerable::class as StarProjectionType)
            3 -> (System.Collections.Generic.IReadOnlyList::class as StarProjectionType)
            4 -> (System.Collections.Generic.ISet::class as StarProjectionType)
            5 -> (System.Collections.Generic.ICollection::class as StarProjectionType)
            6 -> (System.Collections.Generic.IList::class as StarProjectionType)
            else -> return false
        }
        val selected = findErasedProjectedView(receiver, definition, definition,
            excludeDictionaryStorage = nativeFamily == 0 || nativeFamily == 2 || nativeFamily == 5 || nativeFamily == 6,
            requiredElement = element, failOnAmbiguity = false)
        val allowed = selected != null && (family >= 4 || selected == preferred)
        if (allowed) cell.allowed = cell.allowed or bit
        cell.known = cell.known or bit
        return allowed
    } finally { exitProjectedViewCell(cell) }
}
