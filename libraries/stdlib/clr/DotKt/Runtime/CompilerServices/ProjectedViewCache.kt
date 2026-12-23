package DotKt.Runtime.CompilerServices

@kotlin.clr.ClrTypeAlias("System.Runtime.InteropServices.IDynamicInterfaceCastable", "System.Runtime.InteropServices")
private interface DynamicInterfaces

// Both keys are weak. A cached type/view decision retains neither collection instances
// nor collectible assemblies, and has no dependence on the object's originating Kotlin view.
private class RuntimeTypeViews public constructor() {
    @kotlin.concurrent.Volatile
    private var byStaticView: RuntimeTypeCache<StarProjectionType, ProjectedViewCell>? = null
    private val existential = ProjectedViewCell()
    @kotlin.concurrent.Volatile
    var classified: Boolean = false
    var stableInterfaces: Boolean = false
    var collectible: Boolean = false

    fun cell(staticView: StarProjectionType?): ProjectedViewCell {
        if (staticView == null) return existential
        val table = byStaticView
        if (table != null) return table.get(staticView)
        enterProjectedViewCell(this)
        try {
            val created = byStaticView ?: RuntimeTypeCache<StarProjectionType, ProjectedViewCell>()
            byStaticView = created
            return created.get(staticView)
        } finally { exitProjectedViewCell(this) }
    }
}

/** What the operations of one static view select on one runtime type. */
internal class ProjectedViewCell public constructor() {
    // Families whose exact mutable view is decided, and those where it is allowed (canUseExactMutableView).
    @kotlin.concurrent.Volatile
    var known: Int = 0
    var allowed: Int = 0
    // Complete selections only. An ambiguous one throws before it can be published, on every read.
    @kotlin.concurrent.Volatile
    var selections: ProjectedViewSelection? = null

    fun selection(family: Int): ProjectedViewSelection? {
        var candidate = selections
        while (candidate != null) {
            if (candidate.family == family) return candidate
            candidate = candidate.next
        }
        return null
    }
}

/**
 * The closed CLR view that one operation family reads, or null when the receiver has no generic one.
 * Everything else is resolved on first use. An operation must not require the metadata of another one,
 * nor ask an object with dynamic interfaces for one that it does not use.
 */
internal class ProjectedViewSelection(val family: Int, val view: StarProjectionType?) {
    var next: ProjectedViewSelection? = null
    @kotlin.concurrent.Volatile
    private var rawListStorage: Int = 0
    @kotlin.concurrent.Volatile
    private var countGetter: StarProjectionMethod? = null
    @kotlin.concurrent.Volatile
    private var itemGetter: StarProjectionMethod? = null
    @kotlin.concurrent.Volatile
    private var enumeratorMethod: StarProjectionMethod? = null

    /** Whether the raw IList of the receiver only exposes its dictionary storage. */
    fun rawListIsStorage(receiver: Any): Boolean {
        if (rawListStorage == 0) rawListStorage = if (rawListIsMapStorage(receiver)) 1 else 2
        return rawListStorage == 1
    }

    fun count(): StarProjectionMethod =
        countGetter ?: projectedViewCountGetter(view!!).also { countGetter = it }

    fun item(): StarProjectionMethod =
        itemGetter ?: projectedListItemGetter(view!!).also { itemGetter = it }

    fun enumerator(): StarProjectionMethod =
        enumeratorMethod ?: (if (family == 2) erasedProjectedMethod(view!!, "GetEnumerator", 0)
            else projectedFamilyEnumeratorMethod(view!!)).also { enumeratorMethod = it }
}

private val runtimeTypeViews = RuntimeTypeCache<StarProjectionType, RuntimeTypeViews>()

@kotlin.clr.ClrIntrinsic("System.Threading.Monitor.Enter")
internal fun enterProjectedViewCell(cell: Any): Unit = error("CLR binding")
@kotlin.clr.ClrIntrinsic("System.Threading.Monitor.Exit")
internal fun exitProjectedViewCell(cell: Any): Unit = error("CLR binding")

/** The cell for [staticView] (null for a star view), or null when it cannot hold what the caller stores. */
internal fun projectedViewCell(receiver: Any, staticView: StarProjectionType?, storesTypes: Boolean): ProjectedViewCell? {
    val runtimeType = receiver.starProjectionRuntimeType()
    val views = runtimeTypeViews.get(runtimeType)
    if (!views.classified) {
        // Custom/COM interface casts can execute user code or depend on the instance.
        // Keep those operations on the original path rather than cache an instance-varying decision.
        // Every thread computes the same answer; the release store to classified publishes it.
        views.stableInterfaces = !runtimeType.isComObject && receiver !is DynamicInterfaces
        views.collectible = runtimeType.isCollectible
        views.classified = true
    }
    // An ephemeron lives as long as its own key, even when its table is unreachable. A static view can outlive
    // a collectible runtime type, and a stored selection would then keep that type alive.
    if (!views.stableInterfaces || storesTypes && views.collectible) return null
    return views.cell(staticView)
}

internal fun projectedViewSelection(receiver: Any, staticView: StarProjectionType?, family: Int): ProjectedViewSelection {
    val cell = projectedViewCell(receiver, staticView, storesTypes = true)
        ?: return selectProjectedView(receiver, staticView, family)
    val cached = cell.selection(family)
    if (cached != null) return cached
    // Select outside the monitor: reflection can load assemblies, and an ambiguous view throws.
    val created = selectProjectedView(receiver, staticView, family)
    enterProjectedViewCell(cell)
    try {
        val raced = cell.selection(family)
        if (raced != null) return raced
        created.next = cell.selections
        cell.selections = created
        return created
    } finally { exitProjectedViewCell(cell) }
}
