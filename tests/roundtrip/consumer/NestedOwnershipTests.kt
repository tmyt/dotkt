import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert
import roundtrip.ownership.Owner
import roundtrip.ownership.OwnedRichEnum
import roundtrip.ownership.OwnedRichEnumContract
import roundtrip.ownership.OwnedRichLambdaEnum
import roundtrip.ownership.SparseGenericSuspendOwner
import roundtrip.ownership.SparseCapturedBound
import roundtrip.ownership.sparseGenericSuspend
import roundtrip.ownership.sparseGenericLocalFunction
import roundtrip.ownership.nestedGenericLocalFunction
import roundtrip.ownership.defaultLambdaWithLocalFunction
import roundtrip.ownership.defaultCapturingLambdaWithLocalFunction
import roundtrip.ownership.defaultFromLiftedInlineLocal
import roundtrip.ownership.throughLiftedDefault
import roundtrip.ownership.localFunctionWithLocalClass
import roundtrip.ownership.GenericInnerLocalOwner
import roundtrip.ownership.GenericMemberDefaultOwner
import roundtrip.ownership.PlainNestedEnum
import roundtrip.ownership.ProtectedNestedOwner
import roundtrip.ownership.ReferencedInnerBase
import roundtrip.ownership.invokeTwice
import roundtrip.ownership.inlineOwnedReader
import roundtrip.ownership.localSuspendFunctionReference
import roundtrip.ownership.makeNested
import roundtrip.ownership.makeMultiLevelInner
import roundtrip.ownership.GenericNestedClosureOwner
import roundtrip.ownership.InitLocalFunctionOwner
import roundtrip.ownership.inlineNestedClosure
import roundtrip.ownership.makeShadowedInner
import roundtrip.ownership.shadowedInnerTypeParameters
import roundtrip.ownership.topLevelLocalValue
import roundtrip.ownership.accessorClosureValue
import roundtrip.ownership.defaultInterfaceClosureValue
import mpp.app.passShadowedInner

private class InlineOwnershipConsumer(private val value: String) {
    fun read(): String = inlineOwnedReader { value }.read()
}

private class GenericInlineOwnershipConsumer<A>(private val prefix: A) {
    fun <B> read(value: B): String = inlineOwnedReader { prefix.toString() + ":" + value.toString() }.read()
}

private fun <T> invokeTwiceWithLocalFunction(value: T): Pair<T, T> = invokeTwice {
    fun read(): T = value
    read()
}

private interface InlineOwnedSlot<T> {
    fun read(): T
    fun reader(): () -> T
    fun write(next: T)
}

private fun <T> invokeTwiceWithLiftedObject(first: T, second: T): Pair<InlineOwnedSlot<T>, InlineOwnedSlot<T>> {
    var seed = first
    return invokeTwice {
        var value = seed
        seed = second
        fun current() = value
        fun read(depth: Int): T = if (depth == 0) current() else read(depth - 1)
        object : InlineOwnedSlot<T> {
            override fun read(): T = read(2)
            override fun reader(): () -> T = ::current
            override fun write(next: T) { value = next }
        }
    }
}

private inline fun skipInlineLiteral(block: () -> Unit) = 19
private fun skippedLocalFunction(): Int = skipInlineLiteral {
    fun payload() = 23
    val unused = object { fun value() = payload() }
    error("never executed: ${unused.value()}")
}

private open class ReferencedInnerMiddle<T>(outer: T) : ReferencedInnerBase<T>(outer)
private class ReferencedInnerLeaf<T>(outer: T) : ReferencedInnerMiddle<T>(outer) {
    fun makeInt(value: Int): Entry = Entry(value)
    fun makeString(value: String): Entry = Entry(value)
    fun <E> makeGeneric(value: E): GenericEntry<E> = GenericEntry(value)
    fun makeDefault(): DefaultEntry = DefaultEntry()
}
private class ReferencedNestedOuter<E>(private val label: String) {
    override fun toString(): String = label
}
private class ReferencedNestedLeaf<E>(outer: ReferencedNestedOuter<E>) :
    ReferencedInnerBase<ReferencedNestedOuter<E>>(outer) {
    fun make(value: Int): Entry = Entry(value)
}
private fun makeReferencedFromOutside(value: ReferencedInnerLeaf<String>): String = value.Entry(64).render()

class NestedOwnershipRoundtripTests {
    @TestAttribute
    fun nestedInnerLocalAndAnonymousOwnershipRoundTrip() {
        val owner = Owner(123)
        val nested: Owner.Nested = makeNested(4)
        val inner: Owner<Int>.Inner = owner.Inner(456)

        ClassicAssert.AreEqual(8, nested.doubled())
        val multi: roundtrip.ownership.MultiLevelInnerOwner<Int>.Middle<String>.Leaf<Int> = makeMultiLevelInner()
        ClassicAssert.AreEqual("56:middle:57", multi.render())
        ClassicAssert.AreEqual("56:middle:57", multi.localRender())
        ClassicAssert.AreEqual("123:456", inner.joined())
        ClassicAssert.AreEqual(6, owner.localClassValue(3))
        ClassicAssert.AreEqual("123", owner.anonymousValue().read())
        ClassicAssert.AreEqual("123", owner.closureValue()())
        ClassicAssert.AreEqual("123!", owner.localFunctionValue("!"))
        ClassicAssert.AreEqual("123:7", owner.nestedLocalTypeFrames())
        ClassicAssert.AreEqual(123, runCrossModuleSuspend(owner.localSuspendValue()))
        ClassicAssert.AreEqual(124, runCrossModuleSuspend(Owner("outer").genericLocalSuspendValue(124)))
        ClassicAssert.AreEqual(125, runCrossModuleSuspend(Owner("outer").shadowedGenericLocalSuspend(125)))
        ClassicAssert.AreEqual(10, owner.localFunctionFromClosure(9)())
        ClassicAssert.AreEqual(11, owner.localFunctionFromLocalClass(10))
        ClassicAssert.AreEqual("123", owner.localFunctionFromGenericLocal())
        ClassicAssert.AreEqual("123:7", owner.localFunctionInsideGenericLocal())
        ClassicAssert.AreEqual("123", owner.localGenericOwnArgumentMatchesCapture())
        ClassicAssert.AreEqual("shadow", owner.shadowedGenericClosure("shadow")())
        ClassicAssert.AreEqual(42, runCrossModuleSuspend(SparseGenericSuspendOwner<SparseCapturedBound, Int>(42).make()))
        ClassicAssert.AreEqual(43, runCrossModuleSuspend(sparseGenericSuspend<String, Int>(43)))
        ClassicAssert.AreEqual(44, sparseGenericLocalFunction<String, Int>(44))
        ClassicAssert.AreEqual("nested:47", nestedGenericLocalFunction("nested"))
        ClassicAssert.AreEqual(48, defaultLambdaWithLocalFunction())
        ClassicAssert.AreEqual(48, defaultLambdaWithLocalFunction())
        ClassicAssert.AreEqual(52, defaultCapturingLambdaWithLocalFunction(52))
        ClassicAssert.AreEqual(53, defaultCapturingLambdaWithLocalFunction(53))
        ClassicAssert.AreEqual("49", localFunctionWithLocalClass<Unit, Int>(49))
        ClassicAssert.AreEqual("outer:50", GenericInnerLocalOwner("outer").Entry(50).render())
        ClassicAssert.AreEqual(51, PlainNestedEnum.Helper(51).value)
        val repeatedLocal = invokeTwice {
            fun increment(): Int = 45
            increment()
        }
        ClassicAssert.AreEqual(45, repeatedLocal.first)
        ClassicAssert.AreEqual(45, repeatedLocal.second)
        ClassicAssert.AreEqual(46, runCrossModuleSuspend(localSuspendFunctionReference(46)))
        val genericRepeatedLocal = invokeTwiceWithLocalFunction(55)
        ClassicAssert.AreEqual(55, genericRepeatedLocal.first)
        ClassicAssert.AreEqual(55, genericRepeatedLocal.second)
        val (first, second) = invokeTwiceWithLiftedObject("first", "second")
        val selected = first.reader()
        check(first.read() == "first" && second.read() == "second")
        first.write("changed")
        check(first.read() == "changed" && selected() == "changed" && second.read() == "second")
        check(skippedLocalFunction() == 19)
        check(defaultFromLiftedInlineLocal(1) == 48 && defaultFromLiftedInlineLocal(2) == 49)
        val bridged = invokeTwice { throughLiftedDefault(1) { it } }
        check(bridged.first == 48 && bridged.second == 48)
        check(skipInlineLiteral { throughLiftedDefault(1) { error("never executed") } } == 19)
        val array = Array(2) { i -> throughLiftedDefault(i) { it } }
        check(array[0] == 47 && array[1] == 48)
        ClassicAssert.AreEqual(17, OwnedRichEnum.FIRST.marker())
        val richContract: OwnedRichEnumContract = OwnedRichEnum.FIRST
        ClassicAssert.AreEqual(18, richContract.contractMarker())
        ClassicAssert.AreEqual("FIRST", OwnedRichEnum.FIRST.name)
        ClassicAssert.AreEqual("custom", OwnedRichEnum.FIRST.toString())
        ClassicAssert.AreEqual(0, OwnedRichEnum.FIRST.ordinal)
        ClassicAssert.AreEqual(0, OwnedRichEnum.FIRST.compareTo(OwnedRichEnum.FIRST))
        ClassicAssert.AreSame(OwnedRichEnum.FIRST, OwnedRichEnum.valueOf("FIRST"))
        ClassicAssert.AreSame(OwnedRichEnum.FIRST, enumValueOf<OwnedRichEnum>("FIRST"))
        ClassicAssert.AreEqual(listOf(OwnedRichEnum.FIRST), enumValues<OwnedRichEnum>().toList())
        ClassicAssert.AreEqual(listOf(OwnedRichEnum.FIRST), OwnedRichEnum.entries.toList())
        ClassicAssert.AreEqual(61, OwnedRichLambdaEnum.FIRST.reader()())
        ClassicAssert.AreEqual(60, GenericNestedClosureOwner<String>().factory()(60)())
        ClassicAssert.AreEqual(62, InitLocalFunctionOwner(0).value)
        ClassicAssert.AreEqual(62, InitLocalFunctionOwner("unused").value)
        ClassicAssert.AreEqual("inline!", inlineNestedClosure { it + "!" }())
        ClassicAssert.AreEqual("7:seven", shadowedInnerTypeParameters())
        val shadowed: roundtrip.ownership.ShadowOwner<Int>.Entry<String> = makeShadowedInner()
        ClassicAssert.AreEqual("8:eight", shadowed.joined())
        ClassicAssert.AreSame(shadowed, passShadowedInner(shadowed))
        ClassicAssert.AreEqual(9, topLevelLocalValue(9))
        ClassicAssert.AreEqual("accessor", accessorClosureValue())
        ClassicAssert.AreEqual("default", defaultInterfaceClosureValue())
        ClassicAssert.AreEqual("member-default", GenericMemberDefaultOwner("member-default").render())
        ClassicAssert.AreEqual(19, ProtectedNestedOwner().value())
        ClassicAssert.AreEqual("consumer", InlineOwnershipConsumer("consumer").read())
        ClassicAssert.AreEqual("generic:54", GenericInlineOwnershipConsumer("generic").read(54))
        val referencedInner = ReferencedInnerLeaf("referenced")
        ClassicAssert.AreEqual("referenced:i63", referencedInner.makeInt(63).render())
        ClassicAssert.AreEqual("referenced:svalue", referencedInner.makeString("value").render())
        ClassicAssert.AreEqual("referenced:g66", referencedInner.makeGeneric(66).render())
        ClassicAssert.AreEqual("referenced:default", referencedInner.makeDefault().render())
        ClassicAssert.AreEqual("referenced:i64", makeReferencedFromOutside(referencedInner))
        ClassicAssert.AreEqual("nested:i65", ReferencedNestedLeaf(ReferencedNestedOuter<String>("nested")).make(65).render())
    }
}
