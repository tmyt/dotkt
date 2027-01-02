import NUnit.Framework.TestAttribute

private class LocalMemberDefaultOuter<T>(val seed: T) {
    inner class Middle<U>(val middle: U) {
        inner class Leaf {
            fun outerValue(value: T = seed): T = value
            fun middleValue(value: U = middle): U = value
            inline fun withQueue(value: Any = System.Collections.Generic.Queue<T>(), block: (Any) -> Any): Any = block(value)
            fun queueFromThis(): Any = withQueue { it }
        }
    }
}

class LocalInnerMemberDefaultTests {
    @TestAttribute fun localDefaultsUseTheirOwnEnclosingInstances() {
        val first = LocalMemberDefaultOuter("first").Middle(42).Leaf()
        val second = LocalMemberDefaultOuter(17).Middle("second").Leaf()
        check(first.outerValue() == "first" && first.middleValue() == 42)
        check(second.outerValue() == 17 && second.middleValue() == "second")
    }

    @TestAttribute fun localInlineDefaultsUseTheDeclaringOwnerOrder() {
        fun physical(value: Any) = (value as System.Object).GetType()
        val leaf = LocalMemberDefaultOuter("outer").Middle(42).Leaf()
        val expected = physical(System.Collections.Generic.Queue<String>())
        check(physical(leaf.withQueue { it }) == expected)
        check(physical(leaf.queueFromThis()) == expected)
    }
}
