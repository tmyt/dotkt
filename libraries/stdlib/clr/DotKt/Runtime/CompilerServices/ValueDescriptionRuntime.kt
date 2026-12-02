package DotKt.Runtime.CompilerServices

import kotlin.clr.ClrRetainMethodMetadata
import kotlin.clr.byref
import kotlin.collections.ClrRawCollection
import kotlin.collections.ClrRawDictionary
import kotlin.collections.ClrRawEnumerator
import kotlin.collections.ClrRawEnumerable
import kotlin.collections.ClrNativeMapAccess
import kotlin.collections.ClrNativeMapCursor
import kotlin.collections.nativeMapDescriptionView

// Select the real Object virtual slot, including MethodImpl targets. A hidden
// same-name method is not an override, and inspecting the target invokes no user code.
private val descriptionSlot = (Any::class as System.Type).GetMethod("ToString", 0, System.Type.EmptyTypes)!!
private val descriptionDelegateType = (System.Func1<String> { "" } as System.Object).GetType()
private val valueDescriptionSlot = (System.ValueType::class as System.Type).GetMethod("ToString", 0, System.Type.EmptyTypes)!!
private val exceptionDescriptionSlot = (Throwable::class as System.Type).GetMethod("ToString", 0, System.Type.EmptyTypes)!!

private const val DESCRIPTION_NATIVE = -1
private const val DESCRIPTION_COLLECTION = 0
private const val DESCRIPTION_MAP = 1
private const val DESCRIPTION_EXCEPTION = 2

@kotlin.clr.ClrTypeAlias("System.Object")
private interface NativeValueDescription {
    // Keep the same physical virtual slot and Kotlin String signature as Any.
    // In particular, do not coalesce or interpret a foreign formatter's result.
    @kotlin.clr.ClrIntrinsic("ToString") fun description(): String
}

private class DefaultDescription(val owner: System.Type, val kind: Int)

private fun defaultDescription(declaration: Any, kind: Int): DefaultDescription =
    DefaultDescription(kClassDeclarationType(declaration) as System.Type, kind)

// These are declared stdlib capabilities, not names inferred from a runtime
// object. The classifier→declaration association is compiler-produced metadata.
private val defaultDescriptions = arrayOf(
    defaultDescription(AbstractCollection::class, DESCRIPTION_COLLECTION),
    defaultDescription(AbstractMutableCollection::class, DESCRIPTION_COLLECTION),
    defaultDescription(AbstractMap::class, DESCRIPTION_MAP),
    defaultDescription(HashMap::class, DESCRIPTION_MAP),
    defaultDescription(LinkedHashMap::class, DESCRIPTION_MAP),
)

private fun definition(type: System.Type): System.Type =
    if (type.IsGenericType) type.GetGenericTypeDefinition() else type

private class DescriptionPlan(val kind: Int, val sourceDefault: Boolean = false)
private class DescriptionCell public constructor() {
    @kotlin.concurrent.Volatile var plan: DescriptionPlan? = null
}
private val descriptionCache = RuntimeTypeCache<StarProjectionType, DescriptionCell>()

private fun hasNativeCollectionBase(type: StarProjectionType): Boolean {
    var base = type.baseType
    val kotlinCollection = KotlinIterableClassifier::class as StarProjectionType
    val kotlinMap = KotlinMapDefaultSlots::class as StarProjectionType
    val rawCollection = ClrRawCollection::class as StarProjectionType
    while (base != null) {
        if (!kotlinCollection.isAssignableFrom(base) && !kotlinMap.isAssignableFrom(base)) {
            if (rawCollection.isAssignableFrom(base)) return true
            for (face in base.getInterfaces()) {
                if (face.isGenericType && face.getGenericTypeDefinition().fullName in arrayOf(
                    "System.Collections.Generic.IReadOnlyCollection`1", "System.Collections.Generic.ICollection`1",
                    "System.Collections.Generic.IDictionary`2")) return true
            }
        }
        base = base.baseType
    }
    return false
}

private fun descriptionPlan(value: Any): DescriptionPlan {
    val type = value.starProjectionRuntimeType()
    val cell = descriptionCache.get(type)
    cell.plan?.let { return it }
    // Resolving the target invokes no formatter. NativeAOT may retain a callable
    // override without its MethodInfo; that does not grant a default capability.
    // The native call below remains outside this catch, including when user code
    // itself throws UnsupportedOperationException.
    val selected = try { descriptionSlot.CreateDelegate(descriptionDelegateType, value).Method }
        catch (_: UnsupportedOperationException) {
            val native = DescriptionPlan(DESCRIPTION_NATIVE)
            cell.plan = native
            return native
        }
    val declaring = selected.DeclaringType!!
    var plan = DescriptionPlan(if (selected == exceptionDescriptionSlot) DESCRIPTION_EXCEPTION else DESCRIPTION_NATIVE)
    for (candidate in defaultDescriptions) {
        // Generic constructions share their default body declaration, not an
        // object or formatting result. The actual source body owns iteration.
        if (definition(declaring) == definition(candidate.owner)) {
            plan = DescriptionPlan(candidate.kind, sourceDefault = true)
            break
        }
    }
    if (plan.kind == DESCRIPTION_NATIVE && (selected == descriptionSlot || selected == valueDescriptionSlot)
        && !type.isArray && ((value !is KotlinIterableClassifier && value !is KotlinMapDefaultSlots) || hasNativeCollectionBase(type))) {
        plan = DescriptionPlan(DESCRIPTION_COLLECTION)
    }
    // Immutable type facts may race on first use; no user description is invoked
    // under a lock or cached, and every occurrence still invokes its own callback.
    cell.plan = plan
    return plan
}

@kotlin.clr.ClrTypeAlias("System.IDisposable")
private interface DescriptionDisposable {
    @kotlin.clr.ClrIntrinsic("Dispose") fun dispose()
}

private interface DescriptionElements : AutoCloseable {
    fun moveNext(): Boolean
    fun key(): Any?
    fun value(): Any?
}

private class DescriptionCursor(private val enumerator: ClrRawEnumerator,
    private val current: ProjectedEnumeratorCurrent?, private val map: Boolean,
    private val sourceCurrent: KotlinErasedEnumerator? = null) : DescriptionElements {
    private var element: Any? = null
    override fun moveNext(): Boolean {
        if (!enumerator.MoveNext()) return false
        element = when {
            sourceCurrent != null -> sourceCurrent.dotktCurrentValue()
            current != null -> current.current()
            else -> enumerator.current()
        }
        return true
    }
    override fun key(): Any? {
        val entry = element!!
        return invokeDescription(equalityEntryAccess(entry.starProjectionRuntimeType()).key, entry)
    }
    override fun value(): Any? {
        if (!map) return element
        val entry = element!!
        return invokeDescription(equalityEntryAccess(entry.starProjectionRuntimeType()).value, entry)
    }
    override fun close() { if (enumerator is DescriptionDisposable) enumerator.dispose() }
}

private class NativeMapDescriptionCursor(private val cursor: ClrNativeMapCursor) : DescriptionElements {
    override fun moveNext(): Boolean = cursor.MoveNext()
    override fun key(): Any? = cursor.key()
    override fun value(): Any? = cursor.value()
    override fun close() = cursor.close()
}

private val descriptionNoArguments = emptyArray<Any?>()

private fun invokeDescription(method: StarProjectionMethod, receiver: Any): Any? = try {
    method.invoke(receiver, descriptionNoArguments)
} catch (failure: StarProjectionInvocationException) {
    throw (failure.innerException ?: failure)
}

private fun descriptionCursor(value: Any, view: StarProjectionType?, map: Boolean): DescriptionElements {
    if (view == null || !view.isGenericType)
        return DescriptionCursor((value as ClrRawEnumerable).GetEnumerator(), null, map)
    val get = projectedFamilyEnumeratorMethod(view)
    val cursor = invokeDescription(get, value)!!
    return DescriptionCursor(cursor as ClrRawEnumerator, projectedEnumeratorCurrent(cursor, get), map)
}

// CLR's default formatter also walks the stack and inner exceptions. Kotlin's
// value description is only the runtime type and the nullable message.
private fun defaultExceptionDescription(value: System.Exception): String {
    val type = value.GetType()
    val name = type.FullName ?: type.Name
    val message = value.Message
    return if (message == null) name else "$name: $message"
}

private class DescriptionContext {
    private var active: System.Collections.Generic.Dictionary<Any, Boolean>? = null

    private fun cycle(isMap: Boolean): String = if (isMap) "(this Map)" else "(this Collection)"

    fun renderKotlinCollection(value: Any): String {
        if (active?.ContainsKey(value) == true) return cycle(false)
        return expand(value, false) {
            // The generated enumerable bridge dispatches the authored iterator.
            // Its erased slot retains the Kotlin element rather than extracting
            // a value for a closed CLR consumer.
            val cursor = (value as ClrRawEnumerable).GetEnumerator()
            DescriptionCursor(cursor, null, false, cursor as? KotlinErasedEnumerator)
        }
    }

    fun render(input: Any?, preferredView: Any? = null, family: Int = -1): String {
        val value = invariantTextOperand(input) ?: return "null"
        if (value is String) return value
        var activeMap = false
        if (active?.TryGetValue(value, byref(activeMap)) == true) return cycle(activeMap)
        val plan = descriptionPlan(value)
        if (plan.kind == DESCRIPTION_NATIVE) return (value as NativeValueDescription).description()
        if (plan.kind == DESCRIPTION_EXCEPTION) return defaultExceptionDescription(value as System.Exception)
        // The source declaration owns its default body and iteration. Calling
        // that body once also retains native face reimplementation inside it.
        // Its ordinary child descriptions re-enter this same dynamic extent.
        if (plan.sourceDefault) return inPath(value, plan.kind == DESCRIPTION_MAP) {
            (value as NativeValueDescription).description()
        }
        // Static operation facts are a preference at this one use, not a view
        // remembered by the object. Authored/default source slots still win.
        if (family == 2) {
            val view = nativeMapDescriptionView(value, preferredView)
            if (view != null) return expand(value, true) { descriptionCursor(value, view, true) }
            if (value is ClrRawDictionary)
                return expand(value, true) { NativeMapDescriptionCursor(ClrNativeMapAccess(value, null).GetEnumerator()) }
            return (value as NativeValueDescription).description()
        }
        // Retain the existing erased facade contracts before opening a generic
        // family. A separate generic face must not reinterpret that native view.
        if (family < 0 && value is ClrRawDictionary)
            return expand(value, true) { NativeMapDescriptionCursor(ClrNativeMapAccess(value, null).GetEnumerator()) }
        if (family < 0 && value is ClrRawCollection)
            return expand(value, false) { descriptionCursor(value, null, false) }
        val map = if (family in 0..1) null else nativeMapDescriptionView(value, null)
        val collection = if (family == 1) projectedSetFamily(value, preferredView)
            else if (family == 0) projectedCollectionFamily(value, preferredView as StarProjectionType?)
            else findErasedProjectedView(value,
            "System.Collections.Generic.IReadOnlyCollection`1", "System.Collections.Generic.ICollection`1",
            excludeDictionaryStorage = true, failOnAmbiguity = false)
        if (map != null && collection != null) return (value as NativeValueDescription).description()
        val raw = map == null && collection == null && value is ClrRawCollection
        if (map == null && collection == null && !raw) return (value as NativeValueDescription).description()
        val isMap = map != null
        return expand(value, isMap) { descriptionCursor(value, map ?: collection, isMap) }
    }

    private fun inPath(value: Any, isMap: Boolean, describe: () -> String): String {
        val path = active ?: System.Collections.Generic.Dictionary<Any, Boolean>(System.Collections.Generic.ReferenceEqualityComparer.Instance)
            .also { active = it }
        path.Add(value, isMap)
        try { return describe() }
        finally { path.Remove(value) }
    }

    private fun expand(value: Any, isMap: Boolean, elements: () -> DescriptionElements): String =
        inPath(value, isMap) {
            val text = StringBuilder(if (isMap) "{" else "[")
            elements().use { cursor ->
                var first = true
                while (cursor.moveNext()) {
                    if (!first) text.append(", ")
                    first = false
                    if (isMap) {
                        text.append(render(cursor.key()))
                        text.append("=")
                        text.append(render(cursor.value()))
                    } else text.append(render(cursor.value()))
                }
            }
            text.append(if (isMap) "}" else "]").toString()
        }
}

// Only the synchronous dynamic extent of one rendering owns this reference.
// A nested child shares the path; a later root or another thread cannot see it.
private val descriptionContexts = System.Threading.ThreadLocal<DescriptionContext?>()

private inline fun withDescriptionContext(describe: (DescriptionContext) -> String): String {
    val current = descriptionContexts.Value
    if (current != null) return describe(current)
    val context = DescriptionContext()
    descriptionContexts.Value = context
    try { return describe(context) }
    finally { descriptionContexts.Value = null }
}

// Kotlin-owned collection implementations which do not inherit a skeletal
// implementation can opt into the same default through their authored slot.
internal fun defaultKotlinCollectionDescription(value: Collection<*>): String =
    withDescriptionContext { it.renderKotlinCollection(value) }

/** One ordinary-value operation; no generic construction witness extracts its operand. */
@PublishedApi
@ClrRetainMethodMetadata("ToString()", AbstractCollection::class)
@ClrRetainMethodMetadata("ToString()", AbstractMutableCollection::class)
@ClrRetainMethodMetadata("ToString()", AbstractMap::class)
@ClrRetainMethodMetadata("ToString()", HashMap::class)
@ClrRetainMethodMetadata("ToString()", LinkedHashMap::class)
internal fun kotlinValueDescription(value: Any?, preferredView: Any? = null, family: Int = -1): String =
    withDescriptionContext { it.render(value, preferredView, family) }
