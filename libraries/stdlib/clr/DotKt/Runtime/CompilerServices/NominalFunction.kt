package DotKt.Runtime.CompilerServices

import kotlin.clr.ClrRef
import kotlin.clr.byref
import kotlin.coroutines.clr.internal.BaseContinuationImpl

/** Implemented by bir2cir for nominal classes with a Kotlin function supertype. */
@PublishedApi
internal interface KotlinFunctionSource : KotlinFunctionMarker {
    fun dotktCreateFunctionView(arity: Int): FunctionDelegate?
}

/** Compiler-emitted factory for wide views; does not add a slot to narrow sources. */
@PublishedApi
internal interface KotlinWideFunctionSource : KotlinFunctionMarker {
    fun dotktCreateWideFunctionView(arity: Int): IFunctionN?
}

private const val FIRST_WIDE_ARITY = 23

private class WideFunction(
    override val Arity: Int,
    private val entry: (Array<Any?>) -> Any?,
) : IFunctionN {
    override fun Invoke(arguments: Array<Any?>): Any? {
        if (arguments.size != Arity)
            throw IllegalArgumentException("Expected $Arity arguments, got ${arguments.size}")
        return entry(arguments)
    }
}

/** Wrap the compiler-selected vector entry once; validate before entering user code. */
@PublishedApi
internal fun kotlinWideFunction(arity: Int, entry: (Array<Any?>) -> Any?): IFunctionN = WideFunction(arity, entry)

@kotlin.clr.ClrTypeAlias("System.Runtime.CompilerServices.ConditionalWeakTable")
private class FunctionViewTable<K : Any, V : Any> {
    constructor()
    @kotlin.clr.ClrIntrinsic("GetOrCreateValue") fun cell(key: K): V = error("CLR binding")
    @kotlin.clr.ClrIntrinsic("TryGetValue") fun find(key: K, value: ClrRef<V?>): Boolean = error("CLR binding")
    @kotlin.clr.ClrIntrinsic("Add") fun add(key: K, value: V): Unit = error("CLR binding")
}

// An object has one view per implemented arity, nearly always a single one. Converting a function
// value to Any searches this chain, so it must not allocate.
private class PublishedFunctionView(val arity: Int, val value: Any, val next: PublishedFunctionView?)
private class FunctionViews public constructor() {
    var first: PublishedFunctionView? = null
}
private val functionViews = FunctionViewTable<Any, FunctionViews>()

// A delegate supplies its receiver; IFunctionN intentionally has no such slot.
// Index wide views by identity so crossing to Any does not allocate or invoke
// the factory. Both relations have weak keys, allowing an unreachable pair to die.
private val wideViewSources = FunctionViewTable<IFunctionN, Any>()
private fun wideViewSource(view: IFunctionN): Any? {
    var source: Any? = null
    return if (wideViewSources.find(view, byref(source))) source else null
}

// Unlike an ordinary nominal invoke adapter, a callable reference already has
// an invocation value. Only the producer can associate that value with the
// Kotlin declaration's reflective view.
private class CallableReflectionCell public constructor() { var record: CallableReferenceRecord? = null }
private val callableReflections = FunctionViewTable<Any, CallableReflectionCell>()
@kotlin.concurrent.Volatile
private var hasWideCallableRecords = false
private fun callableRecord(value: Any): CallableReferenceRecord? {
    var cell: CallableReflectionCell? = null
    if (!callableReflections.find(value, byref(cell))) return null
    val entry = cell ?: return null
    enterFunctionViews(entry)
    try { return entry.record } finally { exitFunctionViews(entry) }
}

// Typed storage can retain just the invocation carrier. Adapted references
// also have a selected declaration, but deliberately have no KFunction view.
// Look up wide records by identity, not an interface probe that could run
// foreign code on an unrelated object. Narrow-only programs keep the fast path.
internal fun callableEqualityKey(value: Any?): Any? = when (value) {
    is CallableReflection<*> -> value.identity
    is FunctionDelegate, is BaseContinuationImpl -> callableRecord(value)?.identity
    else -> if (value != null && hasWideCallableRecords) callableRecord(value)?.identity else null
}

// Lexical captures belong to the invocation, not the selected application.
// Only explicit bound operands participate here, by object identity.
private class CallableReferenceIdentity(
    private val selected: Any,
    private val signature: Array<StarProjectionType?>,
    private val positions: IntArray,
    private val bindings: Array<Any?>,
) {
    override fun equals(other: Any?): Boolean {
        if (this === other) return true
        if (other !is CallableReferenceIdentity) return false
        val sameSelection = if (selected is Array<*> && other.selected is Array<*>)
            selected.contentEquals(other.selected) else selected == other.selected
        return sameSelection && signature.contentEquals(other.signature) && positions.contentEquals(other.positions) &&
            bindings.size == other.bindings.size && bindings.indices.all { bindings[it] === other.bindings[it] }
    }

    override fun hashCode(): Int {
        var hash = if (selected is Array<*>) selected.contentHashCode() else selected.hashCode()
        hash = 31 * hash + signature.contentHashCode()
        hash = 31 * hash + positions.contentHashCode()
        for (binding in bindings) hash = 31 * hash + (if (binding === null) 0 else equalityIdentityHash(binding))
        return hash
    }
}

private class CallableReferenceRecord(
    val invocation: Any,
    val view: CallableReflection<*>?,
    val suspending: Boolean,
    val identity: CallableReferenceIdentity?,
    val wideArity: Int?,
) {
    val value: Any get() = if (suspending && view != null) view else invocation
    // Wide references share through the interface rather than the compiler-
    // generated TypeDef at an individual construction site. The selected
    // arity remains part of that compatibility check.
    val valueType: StarProjectionType? get() =
        if (suspending && view == null) null else value.starProjectionRuntimeType()

    val cacheType: StarProjectionType? get() =
        if (wideArity == null) valueType else IFunctionN::class as StarProjectionType

    fun matches(candidate: CallableReferenceRecord): Boolean =
        wideArity == candidate.wideArity && cacheType == candidate.cacheType && identity == candidate.identity
}

@kotlin.clr.ClrTypeAlias("System.WeakReference")
private class WeakCallableReference<T : Any> {
    constructor(value: T)
    @kotlin.clr.ClrIntrinsic("TryGetTarget") fun tryGetTarget(value: ClrRef<T?>): Boolean = error("CLR binding")
}

private class CallableReferenceCache public constructor() {
    val entries = mutableListOf<WeakCallableReference<CallableReferenceRecord>>()
}

// Sharing uses the actual receiver object whenever one is bound. Entries are
// weak even for a long-lived receiver (or a statically bound null): neither an
// arbitrary applied declaration nor another bound operand becomes a GC root.
private val callableReferences = FunctionViewTable<Any, CallableReferenceCache>()
private val unboundSuspendAdapters = Any()

private class CallableReflection<out R>(
    override val name: String,
    val invocation: Any,
    val arity: Int,
    val suspending: Boolean,
    val identity: CallableReferenceIdentity?,
) : kotlin.reflect.KFunction<R>, KotlinFunctionSource, KotlinWideFunctionSource {
    override val annotations: List<Annotation> get() = emptyList()
    override fun dotktCreateFunctionView(arity: Int): FunctionDelegate? =
        if (arity == this.arity) invocation as? FunctionDelegate else null
    override fun dotktCreateWideFunctionView(arity: Int): IFunctionN? =
        if (!suspending && arity == this.arity) invocation as? IFunctionN else null
}

// Suspend function storage is already Object. The reflection object can be
// the value itself; only the cold invocation protocol needs its selected SM.
internal fun kotlinSuspendInvocation(value: Any?): Any? =
    if (value is CallableReflection<*> && value.suspending) value.invocation else value

private fun publishCallableReference(record: CallableReferenceRecord): Any {
    val cell = callableReflections.cell(record.invocation)
    enterFunctionViews(cell)
    try {
        if (cell.record == null) {
            cell.record = record
            if (record.wideArity != null) hasWideCallableRecords = true
        }
        return cell.record!!.value
    } finally { exitFunctionViews(cell) }
}

@PublishedApi
internal fun <R> kotlinCallableReference(
    invocation: Any, name: String?, arity: Int, suspending: Boolean, selected: Any?,
    shareInvocation: Boolean, signature: Array<StarProjectionType?>, positions: IntArray, bindings: Array<Any?>,
): Any {
    val identity = selected?.let { CallableReferenceIdentity(it, signature, positions, bindings) }
    val candidate = CallableReferenceRecord(
        invocation, name?.let { CallableReflection<R>(it, invocation, arity, suspending, identity) }, suspending, identity,
        if (!suspending && arity >= FIRST_WIDE_ARITY && invocation is IFunctionN) arity else null,
    )
    if (!shareInvocation || identity == null) return publishCallableReference(candidate)
    val key = bindings.firstOrNull() ?: candidate.cacheType ?: unboundSuspendAdapters
    val cache = callableReferences.cell(key)
    enterFunctionViews(cache)
    try {
        val entries = cache.entries
        var index = 0
        while (index < entries.size) {
            var record: CallableReferenceRecord? = null
            if (!entries[index].tryGetTarget(byref(record)) || record == null) {
                entries.removeAt(index)
            } else {
                if (record!!.matches(candidate)) return record!!.value
                index++
            }
        }
        val view = publishCallableReference(candidate)
        entries.add(WeakCallableReference(candidate))
        return view
    } finally { exitFunctionViews(cache) }
}

@kotlin.clr.ClrIntrinsic("System.Threading.Monitor.Enter")
private fun enterFunctionViews(cell: Any): Unit = error("CLR binding")
@kotlin.clr.ClrIntrinsic("System.Threading.Monitor.Exit")
private fun exitFunctionViews(cell: Any): Unit = error("CLR binding")

@PublishedApi
internal fun kotlinFunctionView(value: Any?, arity: Int): Any? = selectedFunctionView(value, arity) ?: value

private fun selectedFunctionView(value: Any?, arity: Int): Any? {
    val source = if (value is IFunctionN) {
        if (value.Arity == arity) return value
        wideViewSource(value) ?: value
    } else value
    val wide = arity >= FIRST_WIDE_ARITY
    if (source == null || if (wide) source !is KotlinWideFunctionSource else source !is KotlinFunctionSource) return null
    val cell = functionViews.cell(source)
    enterFunctionViews(cell)
    try {
        var cached = cell.first
        while (cached != null) {
            if (cached.arity == arity) return cached.value
            cached = cached.next
        }
        val view = if (wide) {
            val selected = (source as KotlinWideFunctionSource).dotktCreateWideFunctionView(arity) ?: return null
            if (selected.Arity != arity) return null
            if (selected !== source && callableRecord(selected) == null) wideViewSources.add(selected, source)
            selected
        } else (source as KotlinFunctionSource).dotktCreateFunctionView(arity) ?: return null
        cell.first = PublishedFunctionView(arity, view, cell.first)
        return view
    } finally { exitFunctionViews(cell) }
}

@PublishedApi
internal fun kotlinWideFunctionView(value: Any?, arity: Int, reflective: Boolean): IFunctionN? {
    if (arity < FIRST_WIDE_ARITY) return null
    if (reflective && kotlinFunctionObject(value) !is kotlin.reflect.KFunction<*>) return null
    return selectedFunctionView(value, arity) as? IFunctionN
}

// The public CLR carrier is shared; the Kotlin classifier is one logical
// class per source arity. Use the existing custom KClass slots rather than
// giving each arity a CLR invocation type.
private class WideFunctionClass(private val arity: Int) : kotlin.reflect.KClass<Any> {
    override val simpleName: String get() = "Function$arity"
    override val qualifiedName: String get() = "kotlin.$simpleName"
    override val annotations: List<Annotation> get() = emptyList()
    override val members: Collection<kotlin.reflect.KCallable<*>>
        get() = throw UnsupportedOperationException("CLR reflective member enumeration is not implemented")

    override fun isInstance(value: Any?): Boolean = kotlinWideFunctionView(value, arity, false) != null
    override fun equals(other: Any?): Boolean = other is WideFunctionClass && arity == other.arity
    override fun hashCode(): Int = arity
    override fun toString(): String = "class $qualifiedName"
}

private val wideFunctionClasses = mutableMapOf<Int, WideFunctionClass>()

@PublishedApi
internal fun kotlinWideFunctionClass(arity: Int): kotlin.reflect.KClass<*> {
    enterFunctionViews(wideFunctionClasses)
    try { return wideFunctionClasses.getOrPut(arity) { WideFunctionClass(arity) } }
    finally { exitFunctionViews(wideFunctionClasses) }
}

// Keep the nominal Kotlin value unless the selected physical slot requires
// its callable delegate or its native backing vector.
@PublishedApi
internal fun kotlinGenericSlot(value: Any?, slot: StarProjectionType): Any? {
    if (slot.isSzArray) return nativeArrayStorage(value)
    // A selected wide invocation already carries the semantic arity. The
    // common CLR slot type itself cannot choose a view of a nominal object.
    val source = if (value is IFunctionN && slot != IFunctionN::class as StarProjectionType)
        kotlinFunctionObject(value) else value
    if (source !is KotlinFunctionSource) return source
    return nominalSlot(source, slot)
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
    @kotlin.clr.ClrIntrinsic("dotkt.delegateSingleTarget") abstract fun hasSingleTarget(): Boolean
    @kotlin.clr.ClrIntrinsic("GetInvocationList") abstract fun invocationList(): Array<FunctionDelegate>
}

// Only compiler-published views acquire nominal function identity. A callable
// reference restores its reflection object, never the object it happens to bind.
@PublishedApi
internal fun kotlinFunctionObject(value: Any?): Any? {
    if (value is IFunctionN)
        return callableRecord(value)?.view ?: wideViewSource(value) ?: value
    if (value is FunctionDelegate || value is KotlinFunctionMarker) {
        // The weak relation is by delegate instance, never by Delegate.Equals.
        callableRecord(value)?.view?.let { return it }
    }
    var entry = value as? FunctionDelegate ?: return value
    var receiver = entry.boundTarget()
    while (receiver is KotlinCallbackEntry) {
        if (!entry.hasSingleTarget()) return value
        entry = receiver.dotktKotlinEntry() as? FunctionDelegate ?: return value
        callableRecord(entry)?.view?.let { return it }
        receiver = entry.boundTarget()
    }
    val target = receiver as? KotlinFunctionSource ?: return value
    val cell = functionViews.cell(target)
    enterFunctionViews(cell)
    try {
        var view = cell.first
        while (view != null) {
            if (view.value === value) return target
            view = view.next
        }
        return value
    } finally { exitFunctionViews(cell) }
}
