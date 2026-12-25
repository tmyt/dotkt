import NominalFunctionSlots.CallbackHost
import NominalFunctionSlots.CallbackBox
import NominalFunctionSlots.Callbacks
import kotlin.ForeignFunctionFactory

private inline fun <reified T> rootShape(value: Any): Boolean = value is T && value as? T != null
private inline fun <reified T> selectedRootShape(exemplar: T, value: Any): Boolean = rootShape<T>(value)

private class InheritedNativeInvoke : NominalFunctionSlots.NativeInvokeBase(), (Int) -> Int

private class NominalFunctionHost : CallbackHost() {
    override fun Apply(callback: System.Func2<Int, Int>, value: Int): Int = callback(value)
}

class NominalFunctionDelegateTests {
    @NUnit.Framework.TestAttribute
    fun functionViewUsesInheritedNativeOverload() {
        val callback: (Int) -> Int = InheritedNativeInvoke()
        check(callback(41) == 42)
    }

    private fun <T> callTyped(value: T) = Callbacks.ApplyTyped<T>(Callbacks.BoxedInput(), value)

    @NUnit.Framework.TestAttribute
    fun nativeDelegateVarianceAcrossBoxedInputs() {
        check(Callbacks.Apply(Callbacks.BoxedInput(), 2) == 3)
        check(Callbacks.ApplyFactory(Callbacks.Factory()) == 42)
        Callbacks.FactoryField = Callbacks.Factory()
        check(Callbacks.ApplyFactory(Callbacks.FactoryField) == 42)
        check(Callbacks.ApplyConsumer(Callbacks.Consumer()) == 9)
        check(callTyped(41) == 42)
        check(Callbacks.ApplySink(Callbacks.NativeSink()) == 6)
        check(Callbacks.WritesOriginal(Callbacks.Writer()))
        check(Callbacks.WriteThroughResult(Callbacks.AddressOf()) == 42)
        check(Callbacks.ReadSteps(Callbacks.Steps()) == 42)
        check(Callbacks.ReadChain(Callbacks.ChainSource()) == 42)
        check(Callbacks.SameReference(Callbacks.BoxedInput()))
        val boxed = Callbacks.BoxedRoot()
        check(boxed is Function1<*, *> && (boxed as? Function<*>) === boxed)
        check(Callbacks.ByRefLikeRoot() is Function<*>)
        check(Callbacks.NativeValueRoot() !is Function<*>)
        check(Callbacks.NativeActionRoot() !is Function<*>)
        check(Callbacks.NominalDelegateRoot() !is Function<*>)
        check(rootShape<Array<out Function<*>>>(Callbacks.BoxedRootVector()))
        check(!rootShape<Array<out Function<*>>>(Callbacks.NativeActionRootVector()))
        val foreign = ForeignFunctionFactory.Erased()
        // Inference selects the CLR TypeDef from the native method's return type.
        check(selectedRootShape(ForeignFunctionFactory.Typed(), foreign) && foreign !is Function<*>)
    }

    @NUnit.Framework.TestAttribute
    fun nativeSlotsKeepExactSignaturesAndAdaptFunctionValues() {
        check(Callbacks.Apply({ it + 1 }, 5) == 6)
        val stored: (Int) -> Int = { it + 3 }
        check(Callbacks.Apply(stored, 7) == 10)
        val native = System.Func2<Int, Int>(stored)
        check(native(10) == 13)
        check(Callbacks.Identity(native) === native)
        check(Callbacks.Dispatch(NominalFunctionHost()) == 42)
        var calls = 0
        Callbacks.Run { calls++ }
        check(calls == 1)
        var total = 0
        val result = Callbacks.UseSpan({ span -> total = Callbacks.SpanTotal(span); Unit }, intArrayOf(1, 2, 3))
        check(result === Unit)
        check(total == 6)
        val storedSpan: (kotlin.clr.Span<Int>) -> Unit = { span -> total = Callbacks.SpanTotal(span) }
        val storedResult = Callbacks.UseSpan(storedSpan, intArrayOf(2, 3, 4))
        check(storedResult === Unit)
        check(total == 9)
        val spanIdentity: (kotlin.clr.Span<Int>) -> kotlin.clr.Span<Int> = { it }
        check(Callbacks.TransformSpan(spanIdentity, intArrayOf(3, 4, 5)) == 12)
        val backing = intArrayOf(3, 4, 5)
        val spanFactory: () -> kotlin.clr.Span<Int> = { Callbacks.ArraySpan(backing) }
        check(Callbacks.ProducedSpanTotal(spanFactory) == 12)
        check(Callbacks.SpanTotal(heapView(backing)) == 12)
        check(backing.set(0, 9) != null && backing[0] == 9)
    }

    fun heapView(values: IntArray) = Callbacks.ArraySpan(values)

    @NUnit.Framework.TestAttribute
    fun foreignOwnerFunctionArgumentsUseCallableViews() {
        val box = CallbackBox<(Int) -> Int>(Add(1))
        check(box.Accepts { it + 2 })
        check(box.Accepts(Add(3)))
        check(box.HoldsValue() && box.Value(41) == 42)
        box.Value = Add(4)
        check(box.HoldsValue() && box.Value(38) == 42)
    }

    @NUnit.Framework.TestAttribute
    fun foreignFieldsUseTheSameStorageArgumentsAsTheirReceiver() {
        val box = CallbackBox<(Int) -> Int> { it + 1 }
        check(box.Label == "box")
        check(box.Field(41) == 42)
        box.Field = Add(5)
        check(box.Field(37) == 42)

        val item = object : Comparable<Int?> {
            override fun compareTo(other: Int?) = other ?: 42
        }
        val inner = CallbackBox<Comparable<Int?>>(item)
        val outer = CallbackBox(inner)
        check(inner.Label == "box" && outer.Label == "box")
        outer.Field = inner
        check(outer.Field.Field.compareTo(null) == 42)
    }
}

private class Add(private val delta: Int) : (Int) -> Int {
    override fun invoke(p1: Int) = p1 + delta
}
