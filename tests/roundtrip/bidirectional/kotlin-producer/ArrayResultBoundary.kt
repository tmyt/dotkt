package arrayresultboundary

import NativeReturnContract.ICallbackResult
import NativeReturnContract.IGenericResult
import NativeReturnContract.IResult
import NativeReturnContract.ResultBase

class ResultBox<T>(val value: T)

@Suppress("UNCHECKED_CAST")
fun poison(array: Any) {
    (array as Array<ResultBox<Int>>)[0] = ResultBox(42)
}

private fun newArray(compatible: Boolean): Array<ResultBox<String>> {
    val array = arrayOf(ResultBox("original"))
    if (!compatible) poison(array)
    return array
}

fun makeArray(compatible: Boolean): Any = newArray(compatible)

private class AuthoredGetter<V>(private val backing: Map<String, V>) : AbstractMap<String, V>() {
    override val entries: Set<Map.Entry<String, V>> get() = backing.entries
    override fun get(key: String): V? = backing[key]
}

private fun sampledMap(kind: String, value: Any): Map<String, Any> = when (kind) {
    "hash" -> hashMapOf("key" to value)
    "linked" -> linkedMapOf("key" to value)
    "authored" -> AuthoredGetter(linkedMapOf("key" to value))
    else -> error("unknown map: $kind")
}

fun makeMap(kind: String, value: Any): Any = sampledMap(kind, value)

@Suppress("UNCHECKED_CAST")
fun kotlinRead(kind: String) {
    val alias = makeArray(false)
    val result = sampledMap(kind, alias)["key"]
    check(result === alias && (result as Array<ResultBox<Int>>)[0].value == 42)
}

open class KotlinClassSlot(private val payload: Any) : ResultBase() {
    override fun Fetch(): Any = payload
}

class DerivedKotlinClassSlot(private val payload: Any) : KotlinClassSlot("inherited") {
    override fun Fetch(): Any = payload
}

open class KotlinInterfaceSlot(private val payload: Any) : IResult {
    override fun Fetch(): Any = payload
}

class KotlinExplicitSlot(private val payload: Any) : KotlinInterfaceSlot("inherited"), IResult {
    override fun Fetch(): Any = payload
}

class KotlinCallbackSlot(private val payload: Any) : ICallbackResult {
    override fun Callback(): System.Func1<Any> = System.Func1 { payload }
}

class KotlinFunctionSlot(private val payload: Any) : IGenericResult<() -> Any> {
    override fun Read(): () -> Any = { payload }
}

open class KotlinListSlot(private val payload: Any) : List<Any> by listOf(payload) {
    override fun get(index: Int): Any = payload
}

class DerivedKotlinListSlot(private val payload: Any) : KotlinListSlot("inherited") {
    override fun get(index: Int): Any = payload
}

class NarrowedKotlinInterfaceSlot(private val payload: Array<ResultBox<String>>) : KotlinInterfaceSlot("inherited") {
    override fun Fetch(): Array<ResultBox<String>> = payload
}

fun makeNarrowedSlot(compatible: Boolean): IResult = NarrowedKotlinInterfaceSlot(newArray(compatible))

open class KotlinSourceResult {
    open fun Fetch(): Any = "source"
}

open class InheritedNativeResult : KotlinSourceResult(), IResult

class DerivedInheritedNativeResult(private val payload: Any) : InheritedNativeResult() {
    override fun Fetch(): Any = payload
}

fun checkKotlinInheritedNativeResult() {
    val invalid = newArray(false)
    val source: KotlinSourceResult = DerivedInheritedNativeResult(invalid)
    check(source.Fetch() === invalid)
}

open class NarrowResult(private val payload: Array<ResultBox<String>>) : IResult {
    override fun Fetch(): Array<ResultBox<String>> = payload
}

class DerivedNarrowResult(private val payload: Array<ResultBox<String>>) : NarrowResult(payload) {
    override fun Fetch(): Array<ResultBox<String>> = payload
}

private fun narrow(value: Array<ResultBox<String>>, derived: Boolean): NarrowResult =
    if (derived) DerivedNarrowResult(value) else NarrowResult(value)

fun checkKotlinNarrow(derived: Boolean) {
    val array = newArray(false)
    check(narrow(array, derived).Fetch() === array)
}

fun makeNarrow(derived: Boolean, compatible: Boolean): NarrowResult = narrow(newArray(compatible), derived)
