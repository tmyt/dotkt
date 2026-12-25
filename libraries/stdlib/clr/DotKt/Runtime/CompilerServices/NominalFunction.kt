package DotKt.Runtime.CompilerServices

/** Implemented by bir2cir for nominal classes with a Kotlin function supertype. */
@PublishedApi
internal interface KotlinFunctionSource : KotlinFunctionMarker {
    fun dotktCreateFunctionView(arity: Int): FunctionDelegate?
}

@kotlin.clr.ClrTypeAlias("System.Runtime.CompilerServices.ConditionalWeakTable")
private class FunctionViewTable<K : Any, V : Any> {
    constructor()
    @kotlin.clr.ClrIntrinsic("GetOrCreateValue") fun cell(key: K): V = error("CLR binding")
}

// An object has one view per implemented arity, nearly always a single one. Converting a function
// value to Any searches this chain, so it must not allocate.
private class PublishedFunctionView(val arity: Int, val delegate: FunctionDelegate, val next: PublishedFunctionView?)
private class FunctionViews public constructor() {
    var first: PublishedFunctionView? = null
}
private val functionViews = FunctionViewTable<KotlinFunctionSource, FunctionViews>()

@kotlin.clr.ClrIntrinsic("System.Threading.Monitor.Enter")
private fun enterFunctionViews(cell: Any): Unit = error("CLR binding")
@kotlin.clr.ClrIntrinsic("System.Threading.Monitor.Exit")
private fun exitFunctionViews(cell: Any): Unit = error("CLR binding")

@PublishedApi
internal fun kotlinFunctionView(value: Any?, arity: Int): Any? {
    if (value !is KotlinFunctionSource) return value
    val cell = functionViews.cell(value)
    enterFunctionViews(cell)
    try {
        var cached = cell.first
        while (cached != null) {
            if (cached.arity == arity) return cached.delegate
            cached = cached.next
        }
        val view = value.dotktCreateFunctionView(arity) ?: return value
        cell.first = PublishedFunctionView(arity, view, cell.first)
        return view
    } finally { exitFunctionViews(cell) }
}

// A generic value slot can close over the original nominal class or over
// its callable delegate. Keep the original unless the exact slot admits a view.
@PublishedApi
internal fun kotlinFunctionSlot(value: Any?, slot: StarProjectionType): Any? {
    if (value !is KotlinFunctionSource) return value
    return nominalSlot(value, slot)
}

private class DelegateArity public constructor() { var arity: Int = -1 }
private val delegateArities = FunctionViewTable<StarProjectionType, DelegateArity>()

private fun nominalSlot(value: KotlinFunctionSource, slot: StarProjectionType): Any? {
    if (slot.isAssignableFrom(value.starProjectionRuntimeType())) return value
    if (!(FunctionDelegate::class as StarProjectionType).isAssignableFrom(slot)) return value
    val entry = delegateArities.cell(slot)
    val arity = if (entry.arity >= 0) entry.arity else {
        val invoke = slot.functionInvoke("Invoke") ?: return value
        invoke.getParameters().size.also { entry.arity = it }
    }
    val view = kotlinFunctionView(value, arity) ?: return value
    return if (slot.isAssignableFrom(view.starProjectionRuntimeType())) view else value
}

@kotlin.clr.ClrTypeAlias("System.Delegate")
@PublishedApi
internal abstract class FunctionDelegate {
    @kotlin.clr.ClrIntrinsic("get_Target") abstract fun boundTarget(): Any?
    @kotlin.clr.ClrIntrinsic("get_Method") abstract fun dispatchMethod(): StarProjectionMethod
    @kotlin.clr.ClrIntrinsic("get_HasSingleTarget") abstract fun hasSingleTarget(): Boolean
    @kotlin.clr.ClrIntrinsic("GetInvocationList") abstract fun invocationList(): Array<FunctionDelegate>
}

// Only compiler-published views represent their receiver. A user-created bound
// callable reference, even to the very same receiver, remains a distinct value.
@PublishedApi
internal fun kotlinFunctionObject(value: Any?): Any? {
    var entry = value as? FunctionDelegate ?: return value
    var receiver = entry.boundTarget()
    while (receiver is KotlinCallbackEntry) {
        if (!entry.hasSingleTarget()) return value
        entry = receiver.dotktKotlinEntry() as? FunctionDelegate ?: return value
        receiver = entry.boundTarget()
    }
    val target = receiver as? KotlinFunctionSource ?: return value
    val cell = functionViews.cell(target)
    enterFunctionViews(cell)
    try {
        var view = cell.first
        while (view != null) {
            if (view.delegate === value) return target
            view = view.next
        }
        return value
    } finally { exitFunctionViews(cell) }
}
