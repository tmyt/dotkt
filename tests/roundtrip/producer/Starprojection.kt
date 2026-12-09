// A bounded generic star projection has no direct invariant CLR representation. bir2cir emits a non-generic
// existential interface for StarKey<*>, while type metadata must restore the original projection when this DLL is
// consumed as Kotlin. Without the carrier, StarOwner.key and isConcreteStarKey's parameter re-import as Any?.
package starprojection

import kotlin.coroutines.Continuation
import kotlin.clr.ClrField
import kotlin.clr.ClrName

interface StarElement
interface StarKey<E : StarElement>

class ConcreteStarElement : StarElement
object ConcreteStarKey : StarKey<ConcreteStarElement>

interface StarOwner {
    val key: StarKey<*>
}

private class StarOwnerImpl : StarOwner {
    override val key: StarKey<*> get() = ConcreteStarKey
}

fun starOwner(): StarOwner = StarOwnerImpl()
fun isConcreteStarKey(key: StarKey<*>): Boolean = key === ConcreteStarKey

class StoredStarOwner(private val stored: StarKey<*>) {
    val key: StarKey<*> get() = stored
}

// The producer deliberately never star-projects this declaration. A downstream module is nevertheless free to
// consume the exported generic classifier as FirstUseBox<*>, so its existential CLR ABI cannot depend on whether this
// source module happened to use that projection itself.
interface FirstUseBox<T> {
    fun get(): T
}

private class FirstUseStringBox : FirstUseBox<String> {
    override fun get(): String = "first-use"
}

fun firstUseBox(): FirstUseBox<String> = FirstUseStringBox()

interface ReferencedExistentialFlow<T>
interface ReferencedExistentialFusibleFlow<T> : ReferencedExistentialFlow<T> {
    fun fuse(): ReferencedExistentialFlow<T>
}

private class ReferencedExistentialFlowImpl<T> : ReferencedExistentialFusibleFlow<T> {
    override fun fuse(): ReferencedExistentialFlow<T> = this
}

fun <T> referencedExistentialFlow(): ReferencedExistentialFlow<T> = ReferencedExistentialFlowImpl()
fun <T> referencedExistentialFusibleFlow(): ReferencedExistentialFusibleFlow<T> =
    ReferencedExistentialFlowImpl()

interface ProjectedArrayValue<out T> {
    fun value(): T
}

class ReferencedIntProjectedArrayValue(private val number: Int) : ProjectedArrayValue<Int> {
    override fun value(): Int = number
}

class ReferencedStringProjectedArrayValue(private val text: String) : ProjectedArrayValue<String> {
    override fun value(): String = text
}

fun <T> renderProjectedArrayValues(values: Array<out ProjectedArrayValue<T>>): String =
    values[0].value().toString() + ":" + values[1].value().toString()

class ReferencedProjectedArrayHolder(
    var values: Array<ProjectedArrayValue<Any>?>,
)

fun newReferencedProjectedArray(): Array<ProjectedArrayValue<Any>?> =
    arrayOfNulls<ProjectedArrayValue<Any>>(2)

fun writeReferencedProjectedArray(values: Array<ProjectedArrayValue<Any>?>) {
    values[0] = ReferencedIntProjectedArrayValue(17)
    values[1] = ReferencedStringProjectedArrayValue("producer")
}

class ReferencedCovariantArrayClass<out T>(val value: T)

class ReferencedCovariantClassHolder(var value: ReferencedCovariantArrayClass<Any>)

class ReferencedContravariantClass<in T> {
    fun render(value: T): String = value.toString()
}

fun readReferencedCovariantClass(value: ReferencedCovariantArrayClass<Any>): String =
    value.value.toString()

fun newReferencedCovariantClassAsAny(): ReferencedCovariantArrayClass<Any> =
    ReferencedCovariantArrayClass(47)

fun newReferencedCovariantClassArray(): Array<ReferencedCovariantArrayClass<Any>?> =
    arrayOfNulls<ReferencedCovariantArrayClass<Any>>(2)

fun writeReferencedCovariantClassArray(values: Array<ReferencedCovariantArrayClass<Any>?>) {
    values[0] = ReferencedCovariantArrayClass(23)
    values[1] = ReferencedCovariantArrayClass("class-producer")
}

interface ReferencedUnsafeArrayValue<out T> {
    fun roundTrip(value: @UnsafeVariance T): T
}

class ReferencedUnsafeIntArrayValue : ReferencedUnsafeArrayValue<Int> {
    override fun roundTrip(value: Int): Int = value
}

class ReferencedUnsafeStringArrayValue : ReferencedUnsafeArrayValue<String> {
    override fun roundTrip(value: String): String = value
}

fun newReferencedUnsafeArray(): Array<ReferencedUnsafeArrayValue<Any>?> =
    arrayOfNulls<ReferencedUnsafeArrayValue<Any>>(2)

fun writeReferencedUnsafeArray(values: Array<ReferencedUnsafeArrayValue<Any>?>) {
    values[0] = ReferencedUnsafeIntArrayValue()
    values[1] = ReferencedUnsafeStringArrayValue()
}

// Ordinary (non-array) projections must survive producer DLL -> dll2klib -> consumer KLIB exactly. The physical
// carrier is intentionally invisible to the consumer; these signatures cover every exported declaration position.
interface ReferencedUseSiteInvariant<T> {
    fun read(): T
    fun write(value: T)
}

interface ReferencedUseSiteProducer<out T> { fun produce(): T }
interface ReferencedUseSiteConsumer<in T> { fun consume(value: T): String }
private object ReferencedUseSiteStringProducer : ReferencedUseSiteProducer<String> {
    override fun produce(): String = "variant-output"
}
private object ReferencedUseSiteAnyConsumer : ReferencedUseSiteConsumer<Any> {
    override fun consume(value: Any): String = "variant:$value"
}

private class ReferencedUseSiteAnyBox(private var value: Any) : ReferencedUseSiteInvariant<Any> {
    override fun read(): Any = value
    override fun write(value: Any) { this.value = value }
}

private class ReferencedUseSiteStringBox(private var value: String) : ReferencedUseSiteInvariant<String> {
    override fun read(): String = value
    override fun write(value: String) { this.value = value }
}

fun referencedUseSiteInput(): ReferencedUseSiteInvariant<in String> = ReferencedUseSiteAnyBox("initial")
fun referencedUseSiteOutput(): ReferencedUseSiteInvariant<out String> = ReferencedUseSiteStringBox("output")
fun referencedVariantUseSiteOutput(): ReferencedUseSiteProducer<out String> = ReferencedUseSiteStringProducer
fun referencedVariantUseSiteInput(): ReferencedUseSiteConsumer<in String> = ReferencedUseSiteAnyConsumer
fun referencedUseSiteNested(
    values: List<ReferencedUseSiteInvariant<out String>>,
): ReferencedUseSiteInvariant<out String> = values[0]
fun <M : ReferencedUseSiteInvariant<in String>> referencedUseSiteConstraint(value: M): M {
    value.write("constraint")
    return value
}
fun referencedUseSiteCallable(
    value: ReferencedUseSiteInvariant<in String>,
    transform: (ReferencedUseSiteInvariant<in String>) -> ReferencedUseSiteInvariant<out String>,
): String = transform(value).read()

// @ClrTypeAlias owners cannot acquire the nominal existential carrier used by Kotlin-emitted generic TypeDefs.
// Their projected declaration slots use the opaque physical ABI while type metadata preserves these source types.
fun referencedAliasProjectionInsert(
    destination: MutableList<in String>,
    value: String,
): MutableList<in String> {
    destination.add(0, value)
    return destination
}
fun referencedAliasProjectionNested(
    destinations: List<MutableList<in String>>,
    value: String,
): List<MutableList<in String>> {
    destinations[0].add(0, value)
    return destinations
}
fun referencedAliasProjectionCallable(
    destination: MutableList<in String>,
    transform: (MutableList<in String>) -> MutableList<in String>,
): MutableList<in String> = transform(destination)

class ReferencedUseSiteBoundHolder<M : ReferencedUseSiteInvariant<in String>>(private val value: M) {
    fun write(text: String): M {
        value.write(text)
        return value
    }
}

class ReferencedUseSiteProperties(
    val input: ReferencedUseSiteInvariant<in String>,
    val output: ReferencedUseSiteInvariant<out String>,
)

fun referencedUseSiteProperties(): ReferencedUseSiteProperties = ReferencedUseSiteProperties(
    ReferencedUseSiteAnyBox("property-input"),
    ReferencedUseSiteStringBox("property-output"),
)

class ReferencedUseSiteFields(
    @ClrField val input: ReferencedUseSiteInvariant<in String>,
    @ClrField val output: ReferencedUseSiteInvariant<out String>,
)

fun referencedUseSiteFields(): ReferencedUseSiteFields = ReferencedUseSiteFields(
    ReferencedUseSiteAnyBox("field-input"),
    ReferencedUseSiteStringBox("field-output"),
)

class ReferencedUseSiteMixed<A, B>(val first: A, val second: B)
fun <T> referencedUseSiteMixed(value: T): ReferencedUseSiteMixed<ReferencedUseSiteInvariant<out String>, T> =
    ReferencedUseSiteMixed(ReferencedUseSiteStringBox("mixed-result"), value)

// A downstream generated data-class `copy()` call reconstructs each omitted default from the referenced receiver.
// On a star receiver those property values must use this assembly's published existential getter slots rather than
// naming backing fields that the deliberately fieldless existential interface cannot own.
data class ReferencedStarCopy<T>(val value: T, val tag: String)
fun referencedStarCopy(): ReferencedStarCopy<String> = ReferencedStarCopy("referenced", "copy")

class ReferencedStarNested<T>(val value: T) {
    fun again(): ReferencedStarNested<T> = this
}
data class ReferencedStarNestedCopy<T>(val nested: ReferencedStarNested<T>, val tag: String)
fun referencedStarNestedCopy(): ReferencedStarNestedCopy<String> =
    ReferencedStarNestedCopy(ReferencedStarNested("referenced-nested"), "copy")

interface MixedBox<A, B> {
    fun first(): A
    fun second(): B
    fun capturedNested(): ReferencedStarNested<A>
    fun exactNested(): ReferencedStarNested<B>
    fun choose(value: A): String
    fun choose(value: String): String
}

private class MixedValueBox : MixedBox<Int, String> {
    override fun first(): Int = 23
    override fun second(): String = "mixed"
    override fun capturedNested(): ReferencedStarNested<Int> = ReferencedStarNested(29)
    override fun exactNested(): ReferencedStarNested<String> = ReferencedStarNested("exact-nested")
    override fun choose(value: Int): String = "int:$value"
    override fun choose(value: String): String = "string:$value"
}

fun mixedBox(): MixedBox<*, String> = MixedValueBox()

// A selected declaration's allocated physical name may equal a sibling's source name. Existential binding must follow
// the declaration identity back to `chosen`, rather than treating the rewritten `other` spelling as source identity.
interface ExplicitNameStarCollision<T> {
    @Suppress("INAPPLICABLE_JVM_NAME")
    @ClrName("other")
    fun chosen(value: Int): T = other("chosen:$value")
    fun other(value: String): T
}

private class ExplicitNameStarCollisionImpl : ExplicitNameStarCollision<String> {
    override fun other(value: String): String = value
}

fun explicitNameStarCollision(): ExplicitNameStarCollision<String> = ExplicitNameStarCollisionImpl()

interface OverloadedStarSink<T> {
    fun accept(value: Int): T
    fun accept(value: String): T
}

private class OverloadedStarSinkImpl : OverloadedStarSink<String> {
    override fun accept(value: Int): String = "int:$value"
    override fun accept(value: String): String = "string:$value"
}

fun overloadedStarSink(): OverloadedStarSink<*> = OverloadedStarSinkImpl()

interface CollisionHost<T> {
    // Keep source classifiers adjacent to every word in the compiler's preferred physical suffix. Kotlin source
    // cannot spell '$' even in an escaped identifier, so the allocator's exact reserved spelling is unspeakable;
    // association must nevertheless come only from metadata, never a fuzzy name match.
    class dotkt {
        class star
    }

    fun value(): T
}

private class CollisionHostImpl : CollisionHost<String> {
    override fun value(): String = "collision-safe"
}

fun collisionHost(): CollisionHost<*> = CollisionHostImpl()
fun nullableCollisionHost(present: Boolean): CollisionHost<*>? = if (present) collisionHost() else null

// A derived star receiver cannot be cast to one arbitrary invariant ReferencedInnerBase<ReferencedOuter<object>>
// merely to satisfy an inner constructor's hidden outer slot. The producer publishes the existential factory ABI;
// the consumer below sees only this emitted assembly/KLIB and selects the exact overload from trusted metadata.
open class ReferencedInnerBase<T>(private val outer: T) {
    inner class Entry {
        private val value: String
        constructor(value: Int) { this.value = "i$value" }
        constructor(value: String) { this.value = "s$value" }
        fun render(): String = outer.toString() + ":" + value
    }
    inner class GenericEntry<E>(private val value: E) {
        fun render(): String = outer.toString() + ":g" + value.toString()
    }
    inner class DefaultEntry(private val value: String = "default") {
        fun render(): String = outer.toString() + ":" + value
    }
}

class ReferencedOuter<E>(private val label: String) {
    override fun toString(): String = label
}

class ReferencedInnerLeaf<E>(outer: ReferencedOuter<E>) :
    ReferencedInnerBase<ReferencedOuter<E>>(outer)

fun referencedInnerLeaf(label: String): ReferencedInnerLeaf<String> =
    ReferencedInnerLeaf(ReferencedOuter<String>(label))

class ReferencedOwnerPair<A, B>
open class ReferencedConstrainedInnerBase<T>(private val label: String) {
    fun <E : T?> nullableMethodBound(value: E): String =
        label + ":method:" + (value?.toString() ?: "null")

    inner class Token<E : T>(private val value: E?) {
        fun render(): String = label + ":" + (value?.toString() ?: "null")
    }
    inner class PairToken<E, F>(private val first: E?, private val second: F?) where E : T, F : T {
        fun render(): String = label + ":" + (first?.toString() ?: "null") + ":" + (second?.toString() ?: "null")
    }
    inner class MixedToken<E : T, F>(private val first: E?, private val second: F) {
        fun render(): String = label + ":" + (first?.toString() ?: "null") + ":" + second.toString()
    }
    inner class NestedToken<F, E>(private val value: E?) where E : ReferencedOwnerPair<T, F> {
        fun render(): String = label + ":" + (value?.toString() ?: "null")
    }
    inner class NullableToken<E : T?>(private val value: E) {
        fun render(): String = label + ":" + (value?.toString() ?: "null")
    }
    inner class TransitiveToken<E, F>(private val value: E?) where E : T, F : List<E> {
        fun render(): String = label + ":" + (value?.toString() ?: "null")
    }
    inner class TransitiveValueToken<E, F>(private val values: F) where E : T, F : List<E> {
        fun size(): Int = values.size
    }
    inner class DirectMultiToken<E>(private val value: E?) where E : List<T>, E : ReferencedConstraintMarker {
        fun render(): String = label + ":" + (value?.toString() ?: "null")
    }
    inner class TransitiveComparableToken<E, F>(private val value: F)
        where E : T, F : ReferencedConstraintDependent<E>, F : Comparable<F> {
        fun compare(): Int = referencedConstraintCompare(value)
    }
    inner class TransitiveValueTypeToken<E, F>(private val value: F) where E : T, F : Comparable<E> {
        fun get(): F = value
    }
}

interface ReferencedConstraintMarker
interface ReferencedConstraintDependent<E>
class ReferencedComparableDependent<E> :
    ReferencedConstraintDependent<E>, Comparable<ReferencedComparableDependent<E>> {
    override fun compareTo(other: ReferencedComparableDependent<E>): Int = 0
}
fun <C : Comparable<C>> referencedConstraintCompare(value: C): Int = value.compareTo(value)

class ReferencedConstrainedInnerLeaf<T>(label: String) : ReferencedConstrainedInnerBase<T>(label)
fun referencedConstrainedInnerLeaf(label: String): ReferencedConstrainedInnerLeaf<String> =
    ReferencedConstrainedInnerLeaf(label)

fun <T, E : T?> referencedNullableMethodBound(value: E): String =
    value?.toString() ?: "method-null"

suspend fun <T, E : T?> referencedNullableSuspendMethodBound(value: E): Int =
    if (value == null) 1 else 2

open class ReferencedCapturedNullableOuter<T, U : T?> {
    inner class Token<E>(private val value: E) {
        fun render(): String = value.toString()
    }
}

interface ReferencedNullableMethodContract<T> {
    // The covariant implementation return requires a real CLR MethodImpl. Its bridge must not replace the
    // authored override's declaration identity or nullable owner-dependent method bound in KLIB.
    fun <E : T?> inheritedNullableMethodBound(value: E): Any
}

class ReferencedNullableMethodImplementation<T> : ReferencedNullableMethodContract<T> {
    override fun <E : T?> inheritedNullableMethodBound(value: E): String =
        value?.toString() ?: "inherited-method-null"
}

// The inline payload is consumed from the producer DLL. Its star-projected receiver must bind to the exact
// existential slot again after the body is spliced into a downstream module.
inline fun deliverStarContinuationFailure(
    continuation: Continuation<*>,
    failure: Throwable,
    beforeResume: () -> Unit,
) {
    beforeResume()
    continuation.resumeWith(Result.failure(failure))
}

interface ReferencedStarBase<T> {
    fun inherited(): T
}
