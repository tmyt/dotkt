// Kotlin 2.4 `CompanionBlocksAndExtensions` (#382): `class C { companion { … } }` and top-level
// `companion fun C.f()` / `companion val C.p` as NATIVE Kotlin/CLR static declarations — no `@ClrStatic`.
//
// This battery is the SAME-MODULE half: the declarations compile to static members and behave as statics at run
// time. The cross-module half — DLL -> KLIB -> a second module resolving `C.f(...)` from metadata alone — lives in
// tests/roundtrip (producer/CompanionStatics.kt + consumer/CompanionStaticTests.kt), because that is the only place
// a consumer reads the built assembly instead of the source.
//
// Covered here:
//   - a companion-block fun, including OVERLOADS and a private member reached from a sibling companion member
//   - companion-block `val`/`var`/`const val`: static storage initialized in the TYPE initializer, not a ctor
//   - a companion block on a NESTED class, an INNER class, an INTERFACE and an ENUM class
//   - a generic owner: the statics are ONE logical member, not one per closed generic type
//   - callable references to both a companion-block fun and a companion-block property
//   - a real `companion object` DECLARED ALONGSIDE a companion block stays a distinct singleton
//   - companion EXTENSIONS: fun, computed `val`, backed `val`, `var`
import kotlin.clr.ClrField
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import NUnit.Framework.Legacy.ClassicAssert.IsTrue as assertTrue
import NUnit.Framework.Legacy.ClassicAssert.IsFalse as assertFalse

private const val COMPOSED_SUM: Int = 1 + 2
private const val COMPOSED_FLAG: Int = 1 shl 3
private const val COMPOSED_TEXT: String = "$COMPOSED_SUM-$COMPOSED_FLAG"

object CompanionNamedConstants {
    const val NAME: String = "named-object-const"
    val value = 42
    val snapshot = initialValue()
}

private fun initialValue(value: Int = CompanionNamedConstants.value) = value
private fun companionAtInitialization() = CompanionCounter.Companion

private var companionConstReceiverEvaluations: Int = 0
private fun evaluatedCompanionNamedConstants(): CompanionNamedConstants {
    companionConstReceiverEvaluations += 1
    return CompanionNamedConstants
}

// ---- companion block: functions, overloads, visibility, storage ------------------------------------------------

class CompanionCounter(val n: Int) {
    companion {
        fun twice(x: Int): Int = x * 2
        fun twice(s: String): String = s + s
        val origin: CompanionCounter = CompanionCounter(0)
        var seen: Int = 1
        private val secret: Int = 9
        // Reads a private sibling AND another companion-block member with no qualifier — both are statics of
        // this same type, so neither needs a receiver.
        fun peek(): Int = secret + twice(1)
        const val TAG: String = "counter"
    }

    // A real companion object declared alongside the block: a separate singleton with INSTANCE members.
    companion object {
        val label: String = "real-companion"
        val original = companionAtInitialization()
        const val OBJECT_TAG: String = "real-companion-const"
        fun describe(): String = "obj:" + label
    }

    fun bump(): Int = n + 1
}

// ---- companion block on a generic owner ------------------------------------------------------------------------

class CompanionBox<T>(val v: T) {
    companion object Factory {
        fun <R> capture(value: R): () -> R {
            class Local(val stored: R)
            return { Local(value).stored }
        }
    }

    fun wrapped(): String {
        fun wrap(value: String): String = "[$value]"
        return wrap(make())
    }

    companion {
        fun make(): String = "box"
        fun <R> echoNullable(value: R?): R? {
            val queue = System.Collections.Generic.Queue<R?>()
            queue.Enqueue(value)
            return queue.Dequeue()
        }
        fun lambdaFactory(): () -> Int = { 42 }
        fun capturingLambdaFactory(seed: Int): () -> Int = { seed + 1 }
        // This was the generated name of lambdaFactory before helper identities moved to a Kotlin-unspeakable family.
        // Both declarations must retain their own identity.
        fun __lambda17(): Int = 7
        fun localClassValue(): Int {
            class Local { fun value(): Int = 43 }
            return Local().value()
        }
        var count: Int = 0
        const val CODE: String = "generic-box"
        lateinit var later: String
    }
}

private var companionBoxInitializations: Int = 0
private fun initializeConstrainedBox(): Int {
    companionBoxInitializations += 1
    return 17
}

interface ConstrainedCompanionValue
class FirstConstrainedCompanionValue : ConstrainedCompanionValue
class SecondConstrainedCompanionValue : ConstrainedCompanionValue

class ConstrainedCompanionBox<T : ConstrainedCompanionValue>(val v: T) {
    companion {
        val token: Int = initializeConstrainedBox()
        fun label(): String = "constrained"
    }
}

class FBoundedCompanionBox<T : Comparable<T>> {
    companion {
        private fun hidden(): Int = 19
        fun value(): Int = hidden()
    }
}

// ---- companion block on nested / inner classes -----------------------------------------------------------------

class CompanionOuter {
    class Nested {
        companion { fun hi(): String = "nested" }
    }
    inner class Inner {
        companion { fun yo(): String = "inner" }
    }
}

// ---- companion block on an interface and on enum classes -------------------------------------------------------

interface CompanionShape {
    fun area(): Int
    companion {
        fun unit(): CompanionShape = object : CompanionShape { override fun area(): Int = 1 }
        // An interface may not carry a property INITIALIZER, so this one is computed.
        val kind: String get() = "shape"
    }
}

interface GenericCompanionShape<T> {
    companion {
        fun unitArea(): Int = 2
        val kind: String get() = "generic-shape"
    }
}

enum class CompanionColor {
    RED, GREEN;
    companion {
        fun best(): CompanionColor = GREEN
        val fallback: String = "red"
    }
}

// An enum whose companion block declares ONLY a property: it still needs the plain-class shape, because an
// ECMA-335 enum TypeDef may carry no non-literal static field.
enum class CompanionSimple {
    A, B;
    companion { val first: String = "a" }
}

private enum class CompanionLambdaEnum {
    A;
    companion object Factory {
        val create: () -> CompanionLambdaEnum = { A }
        fun add(n: Int): () -> Int = { n + 1 }
    }
}

// ---- companion-block properties whose storage IS the user-visible member --------------------------------------

class CompanionFieldRouted {
    companion {
        // Neither emits an accessor — the storage is the member — so the access site must address the storage, not
        // a `get_`/`set_` slot that does not exist.
        lateinit var late: String
        @ClrField var plain: Int = 1
    }
}

// A user property whose name collides with the compiler-reserved singleton field of its own `object`. The property's
// storage is renamed to keep the CLR type's members distinguishable; the singleton must keep its name.
object CompanionInstanceNameClash { val INSTANCE = 7 }

// ---- companion extensions ---------------------------------------------------------------------------------------

class CompanionTag(val label: String)
class CompanionOtherTag(val label: String)

companion fun CompanionTag.of(label: String): CompanionTag = CompanionTag(label)
companion fun CompanionTag.of(value: Int): CompanionTag = CompanionTag("n:$value")
companion fun <T> CompanionTag.keep(value: T): T = value
companion val CompanionTag.blank: CompanionTag get() = CompanionTag("")
companion val CompanionTag.marker: String = "m"
companion var CompanionTag.counter: Int = 0
companion lateinit var CompanionTag.later: String
private companion lateinit var CompanionTag.hiddenLater: String
companion inline fun CompanionTag.withValue(block: () -> Int): Int = block()
companion fun CompanionOtherTag.of(label: String): CompanionOtherTag = CompanionOtherTag(label)
companion fun <T> CompanionOtherTag.keep(value: T): T = value
companion val CompanionOtherTag.blank: CompanionOtherTag get() = CompanionOtherTag("other")
companion val CompanionOtherTag.marker: String = "other-m"
companion var CompanionOtherTag.counter: Int = 10

private class CompanionDelegatedTag
private companion var CompanionDelegatedTag.counter: Int by kotlin.properties.Delegates.notNull<Int>()

private fun companionExtensionInlineReturn(): Int {
    CompanionTag.withValue { return 29 }
    return 0
}

@Suppress("DEPRECATION_ERROR")
private class PrivateCompanionLateinitReader {
    fun read(): String = CompanionTag.hiddenLater
}

@Suppress("DEPRECATION_ERROR")
private fun privateCompanionLateinitMessageFromSeparateType(): String {
    return try { PrivateCompanionLateinitReader().read() }
    catch (e: UninitializedPropertyAccessException) { e.message ?: "" }
}

// Same file-facade names as the companion extensions above. These are ordinary top-level declarations, not the
// accessor-shaped case-1 problem; the companion receiver is the semantic discriminator that must survive lowering.
fun of(label: String): String = "top:$label"
val marker: String = "top-m"
private fun passthrough(tag: CompanionTag): CompanionTag = tag
private fun passthroughLabel(label: String): String = label

@Suppress("DEPRECATION_ERROR")
class CompanionStaticTests {
    @TestAttribute
    fun companionBlockFunctionsAreStaticMembersOfTheirClass() {
        assertEquals(42, CompanionCounter.twice(21))
        assertEquals("abab", CompanionCounter.twice("ab"))
        assertEquals(11, CompanionCounter.peek())
        // Instance members of the same class are untouched by the block.
        assertEquals(5, CompanionCounter(4).bump())
    }

    @TestAttribute
    fun companionBlockStorageIsStaticAndTypeInitialized() {
        // `origin` was built by the type initializer, not by any constructor: constructing more instances cannot
        // change it, and it is the same reference every time it is read.
        val first = CompanionCounter.origin
        CompanionCounter(7)
        assertEquals(0, CompanionCounter.origin.n)
        assertTrue(first === CompanionCounter.origin)
        assertEquals("counter", CompanionCounter.TAG)

        CompanionCounter.seen = 7
        assertEquals(7, CompanionCounter.seen)
        CompanionCounter.seen = 1
    }

    @TestAttribute
    fun companionBlockOnAGenericOwnerIsOneLogicalMember() {
        assertEquals("box", CompanionBox.make())
        assertEquals("[box]", CompanionBox(1).wrapped())
        assertEquals("[box]", CompanionBox("value").wrapped())
        assertEquals("echo", CompanionBox.echoNullable("echo"))
        assertEquals(17, CompanionBox.echoNullable(17))
        assertEquals(null, CompanionBox.echoNullable<String>(null))
        val echoNullable: (String?) -> String? = CompanionBox::echoNullable
        assertEquals("reference", echoNullable("reference"))
        assertEquals(null, echoNullable(null))
        assertEquals(42, CompanionBox.lambdaFactory()())
        assertEquals(42, CompanionBox.capturingLambdaFactory(41)())
        assertEquals(7, CompanionBox.__lambda17())
        assertEquals(43, CompanionBox.localClassValue())
        // Kotlin declares ONE `count`, so writing it through one closed instantiation must be visible through
        // every other one — the CLR's per-closed-generic static storage is deliberately collapsed.
        CompanionBox.count = 3
        assertEquals(3, CompanionBox.count)
        assertEquals("x", CompanionBox("x").v)
        assertEquals(1, CompanionBox(1).v)
        assertEquals(3, CompanionBox.count)
        CompanionBox.count = 0

        // Literal and lateinit field nodes use the same generated non-generic CLR carrier as ordinary
        // generic-owner statics, including the lifted field read inside a callable property reference.
        val code = CompanionBox::CODE
        assertEquals("generic-box", code.get())
        val later = CompanionBox::later
        var notInitialized = false
        try { later.get() } catch (e: UninitializedPropertyAccessException) { notInitialized = true }
        assertTrue(notInitialized)
        later.set("ready")
        assertEquals("ready", CompanionBox.later)
        assertEquals("ready", later.get())

        // The carrier is non-generic: a class-constrained owner needs no invented G<Any>, and constructing two
        // different valid instantiations cannot run the logical static initializer twice.
        assertEquals(0, companionBoxInitializations)
        ConstrainedCompanionBox(FirstConstrainedCompanionValue())
        assertEquals(1, companionBoxInitializations)
        ConstrainedCompanionBox(SecondConstrainedCompanionValue())
        assertEquals(1, companionBoxInitializations)
        assertEquals(17, ConstrainedCompanionBox.token)
        assertEquals("constrained", ConstrainedCompanionBox.label())

        // Private-call descriptors carry this owner's F-bounded declaration frame, but the static body itself does
        // not capture T and must still move to the non-generic carrier.
        assertEquals(19, FBoundedCompanionBox.value())

    }

    @TestAttribute
    fun companionBlockOnNestedAndInnerClasses() {
        assertEquals("nested", CompanionOuter.Nested.hi())
        assertEquals("inner", CompanionOuter.Inner.yo())
    }

    @TestAttribute
    fun companionBlockOnAnInterfaceAndOnEnums() {
        assertEquals(1, CompanionShape.unit().area())
        assertEquals("shape", CompanionShape.kind)
        assertEquals(2, GenericCompanionShape.unitArea())
        assertEquals("generic-shape", GenericCompanionShape.kind)
        assertEquals(CompanionColor.GREEN, CompanionColor.best())
        assertEquals("red", CompanionColor.fallback)
        assertEquals("a", CompanionSimple.first)
        // The enum itself still behaves like an enum.
        assertEquals(2, CompanionColor.values().size)
        assertEquals(CompanionColor.RED, CompanionColor.valueOf("RED"))
    }

    @TestAttribute
    fun companionBlockMembersAreReferenceable() {
        val f: (Int) -> Int = CompanionCounter::twice
        assertEquals(10, f(5))
        val g: (String) -> String = CompanionCounter::twice
        assertEquals("zz", g("z"))
        val p = CompanionCounter::seen
        assertEquals(1, p.get())
        p.set(4)
        assertEquals(4, CompanionCounter.seen)
        p.set(1)
        val h: () -> String = CompanionOuter.Nested::hi
        assertEquals("nested", h())
    }

    @TestAttribute
    fun realCompanionObjectStaysDistinctFromACompanionBlock() {
        assertEquals(CompanionLambdaEnum.A, CompanionLambdaEnum.create())
        assertEquals(42, CompanionLambdaEnum.Factory.add(41)())
        assertEquals("generic", CompanionBox.Factory.capture("generic")())
        assertEquals("obj:real-companion", CompanionCounter.describe())
        assertTrue(CompanionCounter.Companion === CompanionCounter.original)
        assertEquals(42, CompanionNamedConstants.snapshot)
        assertEquals("real-companion", CompanionCounter.label)
        // A companion object is a singleton VALUE; the block's members have no instance at all.
        assertTrue(CompanionCounter.Companion === CompanionCounter.Companion)
        assertFalse(CompanionCounter.Companion.label == CompanionCounter.TAG)
    }

    @TestAttribute
    fun objectConstantsUseStaticStorageInCallableReferences() {
        val named = CompanionNamedConstants::NAME
        val companion = CompanionCounter.Companion::OBJECT_TAG
        assertEquals("named-object-const", named.get())
        assertEquals("real-companion-const", companion.get())

        val evaluated = evaluatedCompanionNamedConstants()::NAME
        assertEquals(1, companionConstReceiverEvaluations)
        assertEquals("named-object-const", evaluated.get())
        assertEquals(3, COMPOSED_SUM)
        assertEquals(8, COMPOSED_FLAG)
        assertEquals("3-8", COMPOSED_TEXT)
    }

    @TestAttribute
    fun fieldRoutedCompanionBlockPropertiesAddressTheirStorage() {
        var notInitialized = false
        try { CompanionFieldRouted.late } catch (e: Exception) { notInitialized = true }
        assertTrue(notInitialized)
        CompanionFieldRouted.late = "x"
        assertEquals("x", CompanionFieldRouted.late)
        var n = 3
        CompanionFieldRouted.plain = n++
        assertEquals(3, CompanionFieldRouted.plain)
        assertEquals(4, n)
        CompanionFieldRouted.plain = 1
    }

    @TestAttribute
    fun anObjectSingletonKeepsItsNameBesideASameNamedProperty() {
        assertEquals(7, CompanionInstanceNameClash.INSTANCE)
        assertTrue(CompanionInstanceNameClash === CompanionInstanceNameClash)
        val type = (CompanionInstanceNameClash as System.Object).GetType()
        val flags = System.Reflection.BindingFlags.Public or System.Reflection.BindingFlags.Static
        assertTrue(type.GetField("INSTANCE", flags)?.GetValue(null) === CompanionInstanceNameClash)
    }

    @TestAttribute
    fun companionExtensionsResolveAndRun() {
        // The helper is deliberately in another file at the same source offset as a companion
        // extension declaration here; it must remain an ordinary call without a receiver tag.
        assertEquals(2, crossUse())
        assertEquals("nested", passthrough(CompanionTag.of("nested")).label)
        assertEquals("m", passthroughLabel(CompanionTag.marker))
        assertEquals("top:x", CompanionTag.keep(of("x")))
        assertEquals("top-m", CompanionTag.keep(marker))
        assertEquals("hi", CompanionTag.of("hi").label)
        assertEquals("n:8", CompanionTag.of(8).label)
        assertEquals(7, CompanionTag.keep(7))
        assertEquals("", CompanionTag.blank.label)
        assertEquals("m", CompanionTag.marker)
        CompanionTag.counter = 4
        assertEquals(4, CompanionTag.counter)
        CompanionTag.counter = 0
        CompanionTag.counter += 2
        CompanionTag.counter++
        assertEquals(3, CompanionTag.counter)
        CompanionDelegatedTag.counter = 9
        assertEquals(9, CompanionDelegatedTag.counter)
        assertEquals(3, CompanionTag.counter)
        CompanionTag.counter = 0
        val counterRef = CompanionTag::counter
        counterRef.set(5)
        assertEquals(5, counterRef.get())
        counterRef.set(0)
        var directLateinitFailed = false
        try { CompanionTag.later } catch (e: UninitializedPropertyAccessException) {
            directLateinitFailed = e.message == "lateinit property later has not been initialized"
        }
        assertTrue(directLateinitFailed)
        val laterRef = CompanionTag::later
        var referencedLateinitFailed = false
        try { laterRef.get() } catch (e: UninitializedPropertyAccessException) {
            referencedLateinitFailed = e.message == "lateinit property later has not been initialized"
        }
        assertTrue(referencedLateinitFailed)
        assertEquals(
            "lateinit property hiddenLater has not been initialized",
            privateCompanionLateinitMessageFromSeparateType(),
        )
        laterRef.set("ready")
        assertEquals("ready", CompanionTag.later)
        assertEquals(23, CompanionTag.withValue { 23 })
        assertEquals(29, companionExtensionInlineReturn())
        assertEquals("other-hi", CompanionOtherTag.of("other-hi").label)
        assertEquals("kept", CompanionOtherTag.keep("kept"))
        assertEquals("other", CompanionOtherTag.blank.label)
        assertEquals("other-m", CompanionOtherTag.marker)
        CompanionOtherTag.counter = 14
        assertEquals(14, CompanionOtherTag.counter)
        CompanionOtherTag.counter = 10
        assertEquals("top:x", of("x"))
        assertEquals("top-m", marker)

        val firstFun: (String) -> CompanionTag = CompanionTag::of
        val secondFun: (String) -> CompanionOtherTag = CompanionOtherTag::of
        val firstProperty = CompanionTag::blank
        val secondProperty = CompanionOtherTag::marker
        assertEquals("a", firstFun("a").label)
        assertEquals("b", secondFun("b").label)
        assertEquals("", firstProperty.get().label)
        assertEquals("other-m", secondProperty.get())
    }
}
