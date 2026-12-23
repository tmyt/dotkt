import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import System.Threading.ThreadStart
import System.Threading.SendOrPostCallback
import Delegobj.ArityCb1
import Cbk.Transform
import Cbk.GenericResult
import CbkUnit.NullaryResult
import RawDictionaryStores.DerivedKeys
import RawDictionaryStores.DerivedSplit
import RawDictionaryStores.SplitLookup
import RawDictionaryStores.SplitValues
import StoredCallbacks.Legacy
import System.Collections.Specialized.Callbacks
import System.Collections.Specialized.ObjectTable
import System.Collections.Specialized.SplitKeys
import System.Collections.Specialized.Swapped
import kotlin.coroutines.*

private fun storedThreadStart(callback: () -> Unit): ThreadStart = ThreadStart(callback)
private fun <F : () -> Unit> boundedThreadStart(callback: F): ThreadStart = ThreadStart(callback)
private val storedPropertyValue: Int get() = 27
private fun <T> storedGenericCallback(callback: (T) -> Unit): ArityCb1<T> = ArityCb1<T>(callback)
private fun <T> storedGenericResult(callback: (T) -> Any?): GenericResult<T> = GenericResult<T>(callback)
private inline fun inlineStoredCallback(noinline callback: () -> Unit) = ThreadStart(callback)
private fun consumeStoredCallback(prefix: Int, callback: ThreadStart) { check(prefix == 1); callback() }

private class SuspendedCallbackSource {
    var reads = 0
    var pending: Continuation<() -> Unit>? = null
    suspend fun next(): () -> Unit = suspendCoroutine { continuation ->
        reads++
        pending = continuation
    }
}

private class StoredCallbackSource(val callback: () -> Unit) {
    var reads = 0
    fun next(): () -> Unit {
        reads++
        return callback
    }
}

class StoredDelegateConversionTests {
    @TestAttribute
    fun inlineAndTryOperandsKeepTheirConversion() {
        var calls = 0
        val callback: () -> Unit = { calls++ }
        ThreadStart(run { callback })()
        inlineStoredCallback(callback)()
        var order = ""
        fun leading(): Int { order += "first"; return 1 }
        consumeStoredCallback(leading(), ThreadStart(try {
            order += ":second"
            callback
        } catch (_: Exception) { callback }))
        assertEquals("first:second", order)
        assertEquals(3, calls)
    }

    @TestAttribute
    fun conversionWaitsForSuspendedOperandAndDoesNotInvokeIt() {
        val source = SuspendedCallbackSource()
        var completed = false
        var failure: Throwable? = null
        var converted: ThreadStart? = null
        val block: suspend () -> Unit = {
            converted = ThreadStart(source.next())
            completed = true
        }
        block.startCoroutine(object : Continuation<Unit> {
            override val context = EmptyCoroutineContext
            override fun resumeWith(result: Result<Unit>) { failure = result.exceptionOrNull() }
        })
        assertEquals(1, source.reads)
        assertEquals(false, completed)
        var calls = 0
        source.pending!!.resume { calls++ }
        failure?.let { throw it }
        assertEquals(true, completed)
        assertEquals(0, calls)
        converted!!()
        assertEquals(1, calls)
        assertEquals(1, source.reads)
    }

    @TestAttribute
    fun storedFunctionReturnValuesKeepTheirRepresentation() {
        val format: (Int) -> String = { "value=$it" }
        assertEquals("value=11", Transform(format)(11))
        val box: (Int) -> Any? = { it + 1 }
        assertEquals(12, storedGenericResult(box)(11))
        val identity: (String) -> Any? = { it }
        assertEquals("text", storedGenericResult(identity)("text"))
        val property = ::storedPropertyValue
        assertEquals(27, NullaryResult(property)())
    }

    @TestAttribute
    fun storedFunctionCreatesNominalDelegateWithoutInvokingIt() {
        var calls = 0
        val callback: () -> Unit = { calls++ }
        val converted = storedThreadStart(callback)
        assertEquals(0, calls)
        converted()
        converted()
        assertEquals(2, calls)
        boundedThreadStart(callback)()
        assertEquals(3, calls)
    }

    @TestAttribute
    fun conversionEvaluatesOperandOnceAndForwardsArguments() {
        var calls = 0
        val source = StoredCallbackSource { calls++ }
        val converted = ThreadStart(source.next())
        assertEquals(1, source.reads)
        assertEquals(0, calls)
        converted()
        ThreadStart(source.callback)()
        assertEquals(2, calls)
        assertEquals(1, source.reads)
        var seen: Any? = "before"
        val callback: (Any?) -> Unit = { seen = it }
        val post = SendOrPostCallback(callback)
        post(19)
        assertEquals(19, seen)
        post(null)
        assertEquals(null, seen)
        Legacy.Calls = 0
        val legacy = ThreadStart(Legacy.GetAction()::invoke)
        assertEquals(0, Legacy.Calls)
        legacy()
        assertEquals(1, Legacy.Calls)
    }

    @TestAttribute
    fun genericStoredFunctionsPreserveValueAndReferenceArguments() {
        var number = 0
        val increment: (Int) -> Unit = { number += it }
        storedGenericCallback(increment)(7)
        assertEquals(7, number)
        ArityCb1<Int>(increment)(5)
        assertEquals(12, number)
        var text = ""
        val append: (String) -> Unit = { text += it }
        storedGenericCallback(append)("value")
        assertEquals("value", text)
        ArityCb1<String>(append)("!")
        assertEquals("value!", text)
    }

    private class Successor : (Int) -> Int { override fun invoke(p1: Int): Int = p1 + 1 }
    private fun <T> append(list: MutableList<T>, value: T) { list.add(value) }
    private fun <K, V> put(map: MutableMap<K, V>, key: K, value: V) { map[key] = value }

    @TestAttribute
    fun nativeCollectionsAcceptFunctionObjectsThroughKotlinInterfaces() {
        val successor = Successor()
        val function: (Int) -> Int = successor
        val lambda: (Int) -> Int = { it + 2 }
        val list = System.Collections.Generic.List<(Int) -> Int>()
        list.Add(function)
        list.Add(lambda)
        append(list as MutableList<(Int) -> Int>, successor)
        check(list[0](1) == 2 && list[1](1) == 3 && list[2](1) == 2)
        check((list[0] as Any) === successor && list[1] === lambda)
        val kotlin = list as MutableList<(Int) -> Int>
        kotlin[1] = successor
        check(list[1](1) == 2 && kotlin.remove(successor) && list.Count == 2)
        val values = System.Collections.Generic.Dictionary<String, (Int) -> Int>()
        put(values as MutableMap<String, (Int) -> Int>, "a", successor)
        check(values["a"](1) == 2)
        val keys = System.Collections.Generic.Dictionary<(Int) -> Int, Int>()
        val map = keys as MutableMap<(Int) -> Int, Int>
        map[successor] = 1
        map[function] = 2
        check(map.size == 1 && map[successor] == 2 && map.containsKey(function))
        check(map.remove(successor) == 2 && map.isEmpty())
    }

    // The raw members of this dictionary have object slots, so they get the object and not its delegate view.
    @TestAttribute
    @Suppress("UNCHECKED_CAST")
    fun rawDictionaryStoresKeepTheIdentityOfFunctionObjects() {
        val successor = Successor()
        checkRawKeys(SplitKeys(), successor)
        checkRawKeys(DerivedSplit(), successor)

        val values = SplitValues<(Int) -> Int>()
        val functions = values as MutableMap<Int, (Int) -> Int>
        functions[1] = successor
        check(values.Raw(1) === successor && functions.containsValue(successor) && functions[1]!!(1) == 2)
    }

    @Suppress("UNCHECKED_CAST")
    private fun checkRawKeys(keys: SplitKeys<(Int) -> Int>, successor: Successor) {
        keys.Seed(successor as Any)
        val erased = (keys as Any) as MutableMap<*, *>
        check(erased.containsKey(successor as Any) && successor as Any in (erased as Map<Any?, *>).keys)
        check((erased as Map<Any?, *>)[successor as Any] == 12 && erased.entries.single().value == 12)
        val map = keys as MutableMap<(Int) -> Int, Int>
        map[successor] = 7
        check(map.size == 1 && map[successor] == 7 && keys.Has(successor as Any))
        for (entry in map.entries) entry.setValue(8)
        check(map.size == 1 && map[successor] == 8)
        map.putAll(mapOf<(Int) -> Int, Int>(successor to 9))
        check(map.size == 1 && map.remove(successor) == 9 && map.isEmpty() && !keys.Has(successor as Any))
    }

    @TestAttribute
    @Suppress("UNCHECKED_CAST")
    fun aDictionarySubclassDoesNotDefineTheInheritedSlots() {
        val successor = Successor()
        val callbacks = Callbacks<(Int) -> Int>() as MutableMap<Int, (Int) -> Int>
        callbacks[1] = successor
        check(callbacks[1]!!(1) == 2)
        val table = ObjectTable<(Int) -> Int>()
        (table as MutableMap<Int, (Int) -> Int>)[1] = successor
        check(table[1] === successor)
    }

    @TestAttribute
    @Suppress("UNCHECKED_CAST")
    fun eachRawDictionaryOperationUsesItsOwnSlots() {
        val successor = Successor()
        val lookup = SplitLookup<(Int) -> Int>()
        (lookup as MutableMap<(Int) -> Int, Int>)[successor] = 1
        check(lookup.Count == 1 && !(lookup as Map<(Int) -> Int, Int>).containsKey(successor))
        check(lookup.Asked[lookup.Asked.Count - 1] === successor)
        for (native in listOf(DerivedKeys<(Int) -> Int>(), Swapped<Int, (Int) -> Int>(),
            System.Collections.Concurrent.ConcurrentDictionary<(Int) -> Int, Int>())) {
            val map = native as MutableMap<(Int) -> Int, Int>
            map[successor] = 1
            check(map.size == 1 && map[successor] == 1 && map.containsKey(successor))
            check(map.remove(successor) == 1 && map.isEmpty())
        }
    }

    private fun <T> copy(source: Collection<T>): MutableList<T> = ArrayList(source)

    // These .NET classes have no ICollection<T>, so a copy reads them element by element.
    @TestAttribute
    fun nativeCollectionsCopyFunctionObjectsIntoTypedSlots() {
        val successor = Successor()
        val function: (Int) -> Int = successor
        val queue = System.Collections.Generic.Queue<(Int) -> Int>()
        val stack = System.Collections.Generic.Stack<(Int) -> Int>()
        val concurrent = System.Collections.Concurrent.ConcurrentQueue<(Int) -> Int>()
        queue.Enqueue(function)
        stack.Push(function)
        concurrent.Enqueue(function)
        for (source in listOf(queue as Collection<(Int) -> Int>, stack as Collection<(Int) -> Int>, concurrent as Collection<(Int) -> Int>)) {
            check(ArrayList(source)[0](1) == 2 && copy(source)[0](1) == 2)
            check(source.toMutableList()[0](1) == 2 && source.shuffled()[0](1) == 2)
            check(HashSet(source).contains(function) && LinkedHashSet(source).single()(1) == 2)
            check(source.toTypedArray()[0](1) == 2)
        }
        val lambda: (Int) -> Int = { it + 2 }
        val mixed = System.Collections.Generic.Queue<((Int) -> Int)?>()
        mixed.Enqueue(null)
        mixed.Enqueue(lambda)
        mixed.Enqueue(function)
        val copied = ArrayList(mixed as Collection<((Int) -> Int)?>)
        check(copied[0] == null && copied[1] === lambda && copied[2]!!(1) == 2)
        // Delegates of a nominal type, or of System.Delegate itself, stay what they are.
        val nominal = System.Collections.Generic.Queue<System.Delegate>(
            System.Linq.Enumerable.Cast<System.Delegate>((queue as Any) as System.Collections.IEnumerable))
        check(ArrayList(nominal as Collection<System.Delegate>)[0] === nominal.Peek())
        for (element in nominal as Collection<System.Delegate>) check(element === nominal.Peek())
        val objects = System.Collections.Generic.Queue<Successor>()
        objects.Enqueue(successor)
        check(ArrayList<(Int) -> Int>(objects as Collection<Successor>)[0](1) == 2)
    }

    @TestAttribute
    fun explicitDelegateCastDoesNotConvertAFunctionObject() {
        val value: Any = Successor()
        val failed = try { value as System.Func2<Int, Int>; false } catch (_: ClassCastException) { true }
        check(failed)
    }
}
