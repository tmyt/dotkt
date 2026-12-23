import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals

private open class CovariantBase(val value: Int)
private class CovariantDerived(value: Int) : CovariantBase(value)
private interface CovariantFactory<R> {
    fun <V : Any> make(values: List<V>): R
}
private class StoredResult<V : Any>(val item: V) : CovariantBase(7)
private class CovariantFactoryImpl : CovariantFactory<CovariantBase> {
    override fun <V : Any> make(values: List<V>): StoredResult<V> = StoredResult(values[0])
}
private interface CovariantBox<out T> {
    val item: T
}
private class CovariantBoxImpl<out T>(override val item: T) : CovariantBox<T>
private interface CovariantSlot {
    val boxed: CovariantBox<CovariantBase>
}
private class CovariantSlotImpl : CovariantSlot {
    override val boxed: CovariantBox<CovariantDerived>
        get() = CovariantBoxImpl(CovariantDerived(42))
}

// The exact-return MethodImpl is inherited from this open class. Its forwarding body must still dispatch to a
// further-derived override of the narrow Kotlin member rather than pinning interface calls to this implementation.
private open class OpenCovariantSlotImpl : CovariantSlot {
    override val boxed: CovariantBox<CovariantDerived>
        get() = CovariantBoxImpl(CovariantDerived(44))
}
private class DerivedCovariantSlotImpl : OpenCovariantSlotImpl() {
    override val boxed: CovariantBox<CovariantDerived>
        get() = CovariantBoxImpl(CovariantDerived(45))
}

private interface CovariantGenericConstraint
private class CovariantGenericReceiver<T>(val value: T)
private interface CovariantGenericExtensionSlot {
    val <T : CovariantGenericConstraint> CovariantGenericReceiver<T>.genericBoxed: CovariantBox<CovariantBase>
}
private class CovariantGenericExtensionSlotImpl : CovariantGenericExtensionSlot {
    override val <T : CovariantGenericConstraint> CovariantGenericReceiver<T>.genericBoxed: CovariantBox<CovariantDerived>
        get() = CovariantBoxImpl(CovariantDerived(43))
    fun marker(): Int = 43
}

private interface CovariantGenericDefaultBase {
    fun <T> create(value: T): CovariantBase
}
private interface CovariantGenericDefaultDerived : CovariantGenericDefaultBase {
    override fun <T> create(value: T): CovariantDerived = CovariantDerived(48)
}
private class CovariantGenericDefaultImpl : CovariantGenericDefaultDerived

private open class AppliedResult<T>(val mark: Int)
private class NarrowAppliedResult<T> : AppliedResult<T>(42)
private interface AppliedCovariantSlot<T> { fun read(): AppliedResult<T> }
private class NullableCovariantSlot<T> : AppliedCovariantSlot<T?> {
    override fun read(): NarrowAppliedResult<T?> = NarrowAppliedResult()
}
private class IntCovariantSlot : AppliedCovariantSlot<Int?> {
    override fun read(): NarrowAppliedResult<Int?> = NarrowAppliedResult()
}

private open class AppliedPairResult<A, B>(val mark: Int)
private class NarrowAppliedPairResult<A, B> : AppliedPairResult<A, B>(42)
private interface AppliedPairSlot<A, B> { fun read(): AppliedPairResult<A, B> }
private interface NullablePairSlot<T, B> : AppliedPairSlot<T?, B>
private class TransitiveNullablePairSlot<T> : NullablePairSlot<T, Int?> {
    override fun read(): NarrowAppliedPairResult<T?, Int?> = NarrowAppliedPairResult()
}

private interface CallbackSlot<K, V> {
    fun visit(key: (K) -> Boolean, value: (V) -> Int): CallbackSlot<K, V>
    fun visit(key: (Int) -> Boolean, value: (String) -> Int): CallbackSlot<K, V> = this
}
private interface NarrowCallbackSlot<V, K> : CallbackSlot<K, V> {
    override fun visit(key: (K) -> Boolean, value: (V) -> Int): NarrowCallbackSlot<V, K>
}
private class CallbackEntry<V, K>(val v: V, val k: K, val answer: Int = 0) : NarrowCallbackSlot<V, K> {
    override fun visit(key: (K) -> Boolean, value: (V) -> Int): NarrowCallbackSlot<V, K> =
        CallbackEntry(v, k, if (key(k)) value(v) else -1)
}

private interface LeftCallback<T> { fun read(f: (T) -> Unit): CovariantBase }
private interface RightCallback<T> { fun read(f: (T) -> Unit): CovariantBase }
private class SplitCallback : LeftCallback<(Int) -> Int>, RightCallback<(String) -> Int> {
    override fun read(f: ((Int) -> Int) -> Unit): CovariantDerived { f { it + 1 }; return CovariantDerived(1) }
    override fun read(f: ((String) -> Int) -> Unit): CovariantDerived { f { it.length }; return CovariantDerived(2) }
}

// A covariant override whose return type is `Nothing` (#197). Legal Kotlin — `Nothing` is below every type, so it
// satisfies any slot — and it is the LATE-SYNTHESIZED instance of the Nothing-value defect: the bridge above is
// built by bir2cir out of the target declaration's return type, so it mints a fresh `Nothing`-typed call inside a
// method that did not exist when the per-file termination sweep ran. Its erased `object` then met the slot's exact
// return at the bridge's own `ret` (ilverify: found object, expected CovariantBox<CovariantBase>), which is why the
// termination runs a second time after bridge synthesis. Both member kinds are covered because the bridge is
// synthesized from the interface SLOT, and a property slot and a function slot reach it by different routes.
private interface CovariantMaker {
    fun make(): CovariantBox<CovariantBase>
}
private class CovariantNothingSlot : CovariantSlot {
    override val boxed: Nothing get() = throw IllegalStateException("no box")
}
private class CovariantNothingMaker : CovariantMaker {
    override fun make(): Nothing = throw IllegalStateException("no maker")
}

class CovariantInterfaceReturnTests {
    @TestAttribute
    fun nestedCovariantReturnUsesExactClrSlotBridge() {
        val factory: CovariantFactory<CovariantBase> = CovariantFactoryImpl()
        assertEquals(17, (factory.make(listOf(17)) as StoredResult<*>).item)

        val concrete: CovariantBox<CovariantDerived> = CovariantSlotImpl().boxed
        assertEquals(42, concrete.item.value)

        val value: CovariantSlot = CovariantSlotImpl()
        assertEquals(42, value.boxed.item.value)

        val inheritedBridge: CovariantSlot = DerivedCovariantSlotImpl()
        assertEquals(45, inheritedBridge.boxed.item.value)

        // Constructing the class forces CoreCLR to validate the method-generic MethodImpl row. Invocation of a
        // method-generic member-extension property is a separate call-site type-argument concern, not this slot test.
        val genericExtension = CovariantGenericExtensionSlotImpl()
        assertEquals(43, genericExtension.marker())

        val genericDefault: CovariantGenericDefaultBase = CovariantGenericDefaultImpl()
        // A generic DIM needs the same exact-return MethodImpl as a class implementation; otherwise the eventual
        // concrete class has no implementation of the base interface's broad-returning slot.
        assertEquals(48, genericDefault.create("x").value)

        val nullableSlot: AppliedCovariantSlot<String?> = NullableCovariantSlot<String>()
        val intSlot: AppliedCovariantSlot<Int?> = IntCovariantSlot()
        val pairSlot: AppliedPairSlot<String?, Int?> = TransitiveNullablePairSlot<String>()
        assertEquals(42, nullableSlot.read().mark)
        assertEquals(42, intSlot.read().mark)
        assertEquals(42, pairSlot.read().mark)

        val callbacks: CallbackSlot<String, Int> = CallbackEntry(7, "key")
        val visited = callbacks.visit({ s: String -> s == "key" }, { i: Int -> i * 6 })
        assertEquals(42, (visited as CallbackEntry).answer)
        check(callbacks === callbacks.visit({ i: Int -> i == 3 }, { s: String -> s.length }))

        val split = SplitCallback()
        val left: LeftCallback<(Int) -> Int> = split
        val right: RightCallback<(String) -> Int> = split
        assertEquals(1, left.read { check(it(41) == 42) }.value)
        assertEquals(2, right.read { check(it("abc") == 3) }.value)
    }

    // The formal half (ilverify over this assembly) is what regresses first: the bridge is only ever entered to
    // throw, so these assertions passed while the bridge was ill-typed. Read a green run with a clean ilverify.
    @TestAttribute
    fun covariantOverrideReturningNothing() {
        val slot: CovariantSlot = CovariantNothingSlot()
        // Through the INTERFACE slot — the synthesized bridge — and through the declared member directly.
        assertEquals("no box", try { slot.boxed.item.value.toString() } catch (e: IllegalStateException) { e.message })
        assertEquals("no box", try { CovariantNothingSlot().boxed } catch (e: IllegalStateException) { e.message })
        val maker: CovariantMaker = CovariantNothingMaker()
        assertEquals("no maker", try { maker.make().item.value.toString() } catch (e: IllegalStateException) { e.message })
        assertEquals("no maker", try { CovariantNothingMaker().make() } catch (e: IllegalStateException) { e.message })
    }
}
