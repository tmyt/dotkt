package scoped.constructor

import System.IO.MemoryStream
import kotlin.clr.ClrEvent
import kotlin.clr.clrEvent
import scoped.contract.ImportedTag

open class Base : MemoryStream()
interface Tag
class Marked<T> : Base(), Tag, ImportedTag<Int>

// A nullable field exported to the CLR needs its own physical slot. Keep
// the two source arguments distinct from the three in the operator signature.
class ComparisonOperand<A, B>(@kotlin.clr.ClrField val first: A?, val second: B)

interface FrameItem { val id: Int }

class MethodFacet {
    fun <T> select(first: T, fallback: T): T where T : Base, T : FrameItem =
        if (first.id != 0) first else fallback
}

open class FrameOwner<A>(val outer: A?) {
    open inner class Frame<B : FrameItem>(val value: B?) {
        open fun <R : B> identify(input: R?, fallback: R): R = input ?: fallback
        open fun outerValue(): A? = outer
    }

    fun outerArray(values: Array<A>, index: Int): A = values[index]
}

annotation class SelectedLabel(val value: String = constructorLabel)

class Holder<A : Base, B> where B : Base, B : Tag, B : ImportedTag<Int> {
    private val chosen: String
    constructor() { chosen = "default" }
    constructor(marker: Int) { chosen = "$marker" }
    override fun toString(): String = chosen
}

interface SuspendParent<T> {
    suspend fun <R : Any> pick(value: T, extra: Iterable<R>): Any
    suspend fun <R : Any> pick(value: T, extra: Sequence<R>): Any
}

interface SuspendChild<T> : SuspendParent<T>

open class SuspendBase<T> {
    open suspend fun <R : Any> pick(value: T, extra: Iterable<R>): Any = extra.first()
    open suspend fun <R : Any> pick(value: T, extra: Sequence<R>): Any = extra.first()
}

open class SuspendDerived<T> : SuspendBase<T>()

interface SuspendDefaultContract { suspend fun answer(): Int }

open class SuspendResult(val value: String)

interface CovariantSuspendContract {
    suspend fun compute(extra: Iterable<Int>): SuspendResult
    suspend fun compute(extra: Sequence<Int>): SuspendResult
}

open class EventBase<A, B> {
    open val Changed: ClrEvent<System.Action1<B>> by clrEvent()
    fun fireFromBase(value: B) { Changed(value) }
}

open class EventMiddle<T> : EventBase<Int, T>()
