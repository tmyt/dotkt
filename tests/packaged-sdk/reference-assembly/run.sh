#!/usr/bin/env bash
# One packaged producer, consumed through real SDK ProjectReferences from Kotlin and C#.
set -euo pipefail
fixture="$(cd "$(dirname "$0")" && pwd)"
feed="$(realpath "$1")"; version="$2"
mkdir "$3"
ws="$(realpath "$3")"; lib="$ws/Kotlin library"
mkdir "$lib" "$ws/kotlin" "$ws/csharp"
cat > "$ws/nuget.config" <<EOF
<configuration>
  <config><add key="globalPackagesFolder" value="$ws/packages" /></config>
  <fallbackPackageFolders><clear /></fallbackPackageFolders>
  <packageSources><clear /><add key="local" value="$feed" /></packageSources>
</configuration>
EOF
cat > "$lib/Producer.ktproj" <<EOF
<Project Sdk="DotKt.Sdk/$version">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <ProduceReferenceAssembly>true</ProduceReferenceAssembly>
    <AssemblyVersion>2.3.4.5</AssemblyVersion>
  </PropertyGroup>
</Project>
EOF
cat > "$lib/Api.kt" <<'EOF'
package refprobe
import kotlin.reflect.typeOf

// A Kotlin main in a library is an ordinary method, not a PE startup method.
fun main() = Unit

fun <T> echo(value: T): T {
    val queue = System.Collections.Generic.Queue<T?>()
    queue.Enqueue(null)
    queue.Enqueue(value)
    check(queue.Dequeue() == null && queue.Dequeue() == value)
    return value
}
fun passAction(callback: (String?) -> Unit): (String?) -> Unit = callback
fun passOptional(callback: ((String?) -> Unit)?): ((String?) -> Unit)? = callback
fun passNumber(callback: (Int) -> Int): (Int) -> Int = callback
fun acceptAction(callback: (String?) -> Unit) = callback(null)
fun visit(items: Array<String>, callback: (String?) -> Unit): Array<String> {
    callback(items[0])
    return items
}
fun makeAction(prefix: String): (String?) -> Unit = { value ->
    if (value != null) throw System.InvalidOperationException(prefix + value)
}
typealias Wide23 = (
    Int, Int, Int, Int, Int, Int, Int, Int, Int, Int,
    Int, Int, Int, Int, Int, Int, Int, Int, Int, Int,
    Int, Int, Int,
) -> Int
typealias Wide40 = (
    Int, Int, Int, Int, Int, Int, Int, Int, Int, Int,
    Int, Int, Int, Int, Int, Int, Int, Int, Int, Int,
    Int, Int, Int, Int, Int, Int, Int, Int, Int, Int,
    Int, Int, Int, Int, Int, Int, Int, Int, Int, Int,
) -> Int
typealias WideUnit23 = (
    String?, Int, Int, Int, Int, Int, Int, Int, Int, Int,
    Int, Int, Int, Int, Int, Int, Int, Int, Int, Int,
    Int, Int, Int,
) -> Unit
fun applyWide(callback: Wide23): Int =
    callback(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23)
fun applyWide(callback: Wide40): Int =
    callback(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20,
        21, 22, 23, 24, 25, 26, 27, 28, 29, 30, 31, 32, 33, 34, 35, 36, 37, 38, 39, 40)
fun makeWide(seed: Int): Wide23 {
    val wideBias = seed + 7
    return { first, _, _, _, _, _, _, _, _, _,
        _, _, _, _, _, _, _, _, _, _, _, _, last -> 100 * first + last + wideBias }
}
fun passOptionalWide(callback: WideUnit23?): WideUnit23? {
    callback?.invoke("kotlin", 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23)
    return callback
}
fun passSuspend(block: suspend () -> Int): suspend () -> Int = block
fun passOptionalUnit(block: (suspend (Int) -> Unit)?): (suspend (Int) -> Unit)? = block
suspend fun useSuspend(block: suspend () -> Int): Int = block()
fun optionalResult(block: suspend (CharSequence) -> Unit?): suspend (CharSequence) -> Unit? = block
class CallbackOwner {
    enum class Phase { READY }
    fun roundtrip(block: (Phase?) -> Unit): (Phase?) -> Unit = block
}
class GenericCallbackOwner<T> {
    inline fun call(block: (Int) -> Int): Int = block(0)
    fun sibling(block: (Int) -> Int): Int = block(1)
    fun update(item: T, notify: (Int) -> Unit): T { notify(2); return item }
    fun roundtrip(block: suspend () -> Int): suspend () -> Int = block
}
class ExtensionHost<R>
companion inline fun <reified T> ExtensionHost.countValues(vararg values: T): Int = values.size

inline fun <reified T> matches(value: Any?): Boolean = value is T
inline fun <reified T : System.IO.Stream> matchesStream(value: Any?): Boolean = value is T
inline fun <reified T : System.IO.Stream> deferredStreamTest(value: Any?): () -> Boolean = { matchesStream<T>(value) }
inline fun <reified T : Number> numeric(value: T): T = value
inline fun <reified E : Enum<E>> parse(name: String): E = enumValueOf<E>(name)
class ReifiedHost {
    inline fun <reified T> matchesUnsignedNullableList(): Boolean {
        val actual = typeOf<T>()
        val expected = typeOf<System.Collections.Generic.List<UInt?>>()
        return actual == expected && actual.hashCode() == expected.hashCode()
    }
}

@System.Diagnostics.ConditionalAttribute("DOTKT_TRACE_TEST")
fun <T> trace(value: T) { error("The C# compiler should have omitted this call.") }
fun <T> withDefault(value: T, count: Int = 3): T {
    check(count == 3)
    return value
}
open class Bound(val number: Int) {
    fun <A, B> second(first: A, second: B): B = second
}
class Box<T : Bound>(val value: T) {
    fun echo(other: T = value): T = other
    companion object Named { fun named(): Int = 19 }
    companion { fun marker(): Int = 23 }
}
private fun <E> throughHelper(value: E): E = value
interface MemberRead {
    operator fun get(key: String): Int
}

open class MemberIndex : MemberRead {
    private val entries = IntArray(2)
    @kotlin.clr.ClrName("ReadAt")
    open operator fun get(index: Int): Int = entries[index]
    operator fun set(index: Int, value: Int) { entries[index] = value }
    override fun get(key: String): Int = key.length
    operator fun get(keys: Iterable<String>): Int = keys.count()
    operator fun set(key: String, value: String) { check(key == value) }
    fun get(flag: Boolean): Int = if (flag) 42 else -1
    @kotlin.clr.ClrName("get_Item")
    fun extra(index: Int): Int = index + 70
}

class MixedIndex : System.Collections.ObjectModel.Collection<Int>() {
    val Item: Int get() = 19
    operator fun get(key: String): Int = this[0] + key.length
}

class ExtensionIndex {
    private var bias = 0
    val String.Item: Int get() = 71
    @kotlin.clr.ClrName("ReadKey")
    operator fun get(key: String): Int = key.length + bias
    operator fun set(key: String, replacement: Int) { bias = replacement - key.length }
    @kotlin.clr.ClrName("ReadNumber")
    operator fun get(index: Int): Int = index
}

class MemberSlot<T>(private var value: T) {
    operator fun get(key: T): T = value
    operator fun set(key: T, replacement: T) { value = replacement }
}

class NullableIndex(private var value: String?) {
    operator fun get(key: String?): String? = value
    operator fun set(key: String?, replacement: String?) { value = replacement }
}

private const val INDEXER_NAME = "Ce" + "ll"
@System.Reflection.DefaultMemberAttribute(INDEXER_NAME)
class CallbackIndex {
    private var callback: (String) -> Unit = { }
    operator fun get(key: String): (String) -> Unit = callback
    operator fun set(key: String, value: (String) -> Unit) { callback = value }
}

interface LeftIndex { operator fun get(index: Int): Int }
interface RightIndex { operator fun get(index: Int): Int }
interface JoinedIndex : LeftIndex, RightIndex { override fun get(index: Int): Int }
class JoinedIndexBody : JoinedIndex { override fun get(index: Int): Int = index + 41 }

@kotlin.clr.ClrName("displaced") fun reserveDisplaced(): Int = -1
fun displaced(@IntroducedAt("2") value: Int = 42): Int = value

class IntroducedProjection<T>(val initial: T) {
    var mark: Int = 0
        private set
    fun ordinary(text: String, @IntroducedAt("2") step: Int = 10): Int = text.length + step
    @kotlin.clr.ClrName("DedicatedEntry") fun dedicated(text: String, @IntroducedAt("2") step: Int = 20): T {
        mark = text.length + step
        return initial
    }
    fun Int.retainedRole(): Long = toLong()
    inner class Entry(seed: Int, @IntroducedAt("2") step: Int = 30) {
        val code = seed + step
        fun enclosing(): T = initial
    }
}

open class StarBase {
    fun <R : Comparable<String>> label(value: R): String = "text"
    fun <R : Comparable<Int>> label(value: R): String = "number"
}
class InvariantBox<T>(initial: T) : StarBase() {
    private inner class Initialized<U>(n: Int) {
        private val cell = Cell<U?>(System.Threading.Interlocked.Increment(kotlin.clr.byref(n)))
        private val queue = System.Collections.Generic.Queue<T?>()
        private val observed = n
        fun verify() {
            check(cell.n == 42 && observed == 42)
            queue.Enqueue(null)
            check(queue.Dequeue() == null)
        }
    }
    private val privateList = ArrayList<T & Any>()
    private var storageInitializations = 0
    private val unfilled: Array<T?>? = if (++storageInitializations == 1) null else null
    private val retained = if (++storageInitializations == 2) System.Collections.Generic.Queue<T?>() else error("initialization order")
    private inline fun inspect(item: Any? = unfilled, checkItem: (Any?) -> Boolean) = checkItem(item)
    init {
        val scratch = ArrayList<T?>()
        if (initial != null) scratch.add(null)
        check(scratch.size == if (initial == null) 0 else 1)
        check(++storageInitializations == 3)
    }
    private fun readPrivate(): T {
        check(privateList.isEmpty())
        check(storageInitializations == 3 && inspect { it == null })
        Initialized<String>(41).verify()
        retained.Enqueue(null)
        check(retained.Dequeue() == null)
        return value
    }
    fun readPeer(other: InvariantBox<*>): Any? = other::readPrivate.invoke()
    fun scale(x: Iterable<String>, @IntroducedAt("2") y: Int = 1): Int = x.count() + y
    fun scale(x: MutableIterable<String>, @IntroducedAt("3") y: Int = 0): Int = x.count() + y
    inner class Entry {
        val code: Int
        constructor(value: Int) { code = value }
        constructor(value: String) { code = value.length }
    }
    @kotlin.clr.ClrName("ReadCurrent") fun current(): T = value
    fun echo(item: T, count: Int?): T = item
    fun <U> choose(first: T, other: U): T = first
    fun <U> second(first: T, other: U): U = other
    fun <U : Material> count(): Int = 42
    var accesses = 0
        private set
    inline fun inspectAccesses(visit: (Any) -> Int): Int = visit(InlineSource(accesses).read {})
    var value: T = initial
        get() {
            accesses++
            val scratch = System.Collections.Generic.Queue<T?>()
            fun read(q: System.Collections.Generic.Queue<T?>): T? = q.Dequeue()
            scratch.Enqueue(null)
            check(read(scratch) == null)
            return throughHelper<T>(field)
        }
        set(next) { accesses++; field = next }
}
open class InlineSource<X>(val item: X) {
    inline fun read(block: () -> Unit): X {
        check(ArrayList<X>().isEmpty())
        block()
        return item
    }
}
class InlineChild<U>(item: U) : InlineSource<U>(item)
open class DispatchCollision<T> {
    fun existing(): Int = 42
    fun added(): Int = 43
    open fun <U> f(x: U): Int = 1
    @kotlin.clr.ClrName("f") fun <U> other(x: U): T = error("wrong target")
}
// These overloads have distinct Kotlin identities but the same projected CLR parameter types.
class Colliding<T> {
    val code: Int
    constructor(value: T, items: List<Int?>) { code = 1 }
    constructor(value: T, items: List<Long?>) { code = 2 }
}
fun makeBox(value: String): InvariantBox<String> = InvariantBox(value)
fun passBox(box: InvariantBox<String>): InvariantBox<String> = box
fun swapBoxValue(box: InvariantBox<Int>, value: Int): Int {
    val old = box.value
    box.value = value
    return old
}
interface AbstractApi { fun action(): Int }
interface Echo { fun <T> echo(value: T): T }
interface ParallelEcho { fun <T> echo(value: T): T }
interface JoinedEcho : Echo, ParallelEcho
fun invokeJoined(receiver: JoinedEcho, value: String): String = receiver.echo(value)

interface DefaultEcho : Echo {
    override fun <T> echo(value: T): T = value
}
class DefaultChild : DefaultEcho
interface AnotherEcho { @kotlin.clr.ClrName("echo") fun <T> second(value: T): T }
class Distinct : Echo, AnotherEcho {
    override fun <T> echo(value: T): T = value
    override fun <T> second(value: T): T = error("second")
}
abstract class AbstractEcho : Echo {
    abstract override fun <T> echo(value: T): T
}
open class OpenEcho : AbstractEcho() {
    var baseCalls = 0
        private set

    override fun <T> echo(value: T): T {
        baseCalls++
        return value
    }
}
fun invokeInterface(receiver: Echo, value: String): String = receiver.echo(value)
fun invokeAbstract(receiver: AbstractEcho, value: String): String = receiver.echo(value)
fun invokeOpen(receiver: OpenEcho, value: String): String = receiver.echo(value)

@Suppress("UNCHECKED_CAST")
private fun <T> erasedArrayEcho(receiver: Echo, values: Any): Any? =
    receiver.echo(values as T)

fun preservesErasedArray(receiver: Echo): Boolean {
    val values = arrayOf<Any?>("retained")
    // Instantiate T itself as String[]. An open Array<E> uses System.Array.
    return erasedArrayEcho<Array<String>>(receiver, values) === values
}

interface Source<out T> {
    fun collect(comparer: System.Collections.Generic.IComparer<T>? = null): Boolean = comparer == null
}
interface Sink<in T> {
    fun put(value: System.Collections.Generic.IEnumerable<T>,
            fallback: System.Collections.Generic.IEnumerable<T> = value): Boolean = value === fallback
}
interface Left
interface Right
interface ExtraRight
class OnlyLeft : Left
fun <T : Left, U> chooseErased(value: T, other: U): Int = 42
fun <T : Right, U> chooseErased(value: T, other: U): Int = 21
interface CallbackParent {
    fun <T : Left> applyTo(value: T, callback: () -> Int): Int
}
interface CallbackChild : CallbackParent {
    override fun <T : Left> applyTo(value: T, callback: () -> Int): Int = callback()
}

fun readErasedRows(keys: Iterable<String>): Int = keys.count()
class ErasedRows {
    val code: Int
    constructor(keys: Iterable<String>) { code = 10 + keys.count() }
}

interface MaterialMarker
open class Material : MaterialMarker
interface MaterialCounter {
    fun <T : Material> count(): Int
    fun <T : Material> handle(value: T)
    fun <T : Material> mix(value: T, increment: Int): T
}
fun applyCounter(counter: MaterialCounter) = counter.count<Material>()
fun applyMaterialSlots(counter: MaterialCounter, value: Material): Boolean {
    counter.handle(value)
    return counter.mix(value, 3) === value
}
abstract class AbstractCounter { abstract fun <T : Material> count(): Int }
open class OpenCounter : MaterialCounter {
    var visits = 0
        private set
    override fun <T : Material> count(): Int = 41
    override fun <T : Material> handle(value: T) { visits++ }
    override fun <T : Material> mix(value: T, increment: Int): T {
        visits += increment
        return value
    }
}
fun <T : Material> nativeQueue(values: System.Collections.Generic.Queue<T>): System.Collections.Generic.Queue<T> = values
inline fun <reified T : Material> reifiedNativeQueue(values: System.Collections.Generic.Queue<T>): System.Collections.Generic.Queue<T> {
    check(T::class == values.Peek()::class)
    return values
}
class Widget<V> : Material()
interface Builder<K : Material> { fun <T : K> build(): Any }
class FixedBuilder : Builder<Material> {
    override fun <T : Material> build(): Any = System.Collections.Generic.Queue<T>()
}
interface InterfaceMaterial
interface InterfaceCounter {
    fun <T : InterfaceMaterial> count(): Int
    fun <T : InterfaceMaterial> echo(value: T): T
}
fun applyInterfaceCounter(counter: InterfaceCounter) = counter.count<InterfaceMaterial>()
fun applyInterfaceEcho(counter: InterfaceCounter, value: InterfaceMaterial): InterfaceMaterial = counter.echo(value)
open class InterfaceBase : InterfaceMaterial
class InterfaceWidget<V> : InterfaceBase()
interface InterfaceBuilder<K : InterfaceMaterial> { fun <T : K> build(): Any }
class FixedInterfaceBuilder : InterfaceBuilder<InterfaceMaterial> {
    override fun <T : InterfaceMaterial> build(): Any = System.Collections.Generic.Queue<T>()
}
interface Factory<K> where K : Bound, K : Left, K : Right { fun <A : K> make(): Any }
class Cell<R>(var n: Int)
fun replaceCell(cell: kotlin.clr.ClrRef<Cell<*>>, replacement: Cell<*>): Cell<*> {
    cell.value = replacement
    return cell.value
}
interface Slot<T> { var <R> Cell<R>.item: T }
interface IntSlot : Slot<Int> { abstract override var <R> Cell<R>.item: Int }
interface Tagged : IntSlot
// A nested Kotlin application carries an element argument inside a
// native generic. Its CLR wrapper still declares a single method binder.
class CopyBox<E> { fun copy(a: Array<E>) { a[0] = a[1] } }
inline fun <reified T> passQueue(q: System.Collections.Generic.Queue<CopyBox<T>>) = q
fun <T> keepQualified(value: T & Any): Any {
    val list = ArrayList<T & Any>()
    list.add(value)
    return list[0]
}
inline fun <reified T> qualified(value: T & Any) = arrayOf(value)
inline fun <reified T> initialized(size: Int, element: (Int) -> T) = Array<T>(size) { element(it) }
fun <T> readQualified(values: Array<T & Any>): Any? = values[0]
fun <T> readPlain(values: Array<T>): Any? = values[0]
open class RowHost {
    open fun <T> countRows(rows: Array<Array<T>>): Int = rows.size
}
fun useRowHost(host: RowHost): Int = host.countRows(arrayOf(arrayOf(41)))

interface VectorCounter {
    fun <T> count(values: Array<T>): Int
    fun <T> count(rows: Array<Array<T>>): Int
}
private fun countCaptured(counter: VectorCounter, values: Array<*>): Int {
    fun <T> forward(input: Array<T>) = counter.count(input)
    return forward(values)
}
fun countVectors(counter: VectorCounter, row: Array<Int>): Int {
    check(countCaptured(counter, arrayOf("s")) == 1)
    check(countCaptured(counter, row) == 1 && row[0] == 41)
    check(counter.count<Int>(arrayOf(row)) == 1 && row[0] == 42)
    return row[0]
}

interface RowReader {
    fun <T> readRows(rows: Array<Array<T & Any>>): Int
}
fun useRows(reader: RowReader): Int {
    val row = arrayOf(40)
    return reader.readRows<Int?>(arrayOf(row)) + row[0]
}
fun <T> nestedArray(values: Array<Array<T>>, value: T): Array<Array<T>> {
    values[0][0] = value
    return values
}
// The nullable result must not hide a missing element check behind a return guard.
inline fun <reified T> readAfterEdit(value: T & Any, iterate: Boolean, noinline edit: (Any) -> Unit): Any? {
    val values = arrayOf(value)
    var reads = 0
    check(values[reads++] == value && reads == 1)
    edit(values)
    if (!iterate) return values[0]
    for (element in values) return element
    return null
}
fun readUnknown(values: Array<*>): Any? = values[0]
inline fun <reified T, U : T> widenVector(values: Array<U>): Array<out T> = values
private inline fun <reified T> emptyAfter(block: () -> Unit): Any { block(); return emptyArray<T>() }
@OptIn(ExperimentalUnsignedTypes::class)
fun privateUnsignedVector(): Any {
    var calls = 0
    val callback: () -> Unit = { calls++ }
    val values = emptyAfter<UIntArray>(callback)
    check(calls == 1)
    return values
}
inline fun <reified T> typed(noinline callback: ((Int) -> String)?): ((Int) -> String)? = callback
inline fun supplied(get: () -> Int): Int = get() + 1
inline fun forward(get: () -> Int): Int = supplied(get)
inline fun via(block: () -> Unit): String {
    block()
    return describe<List<String?>?, Int?>()
}
@kotlin.clr.ClrField val readOnlyField: Int = 42
EOF
cat > "$lib/WhitespaceOwner.kt" <<'EOF'
// Both readers must accept this declaration's link even when the consumer
// references only other types from the same DLL.
class ` Host` {
    companion object { fun value(): Int = 42 }
}
EOF
for consumer in kotlin csharp; do
    case "$consumer" in
        kotlin) sdk="DotKt.Sdk/$version"; project=KotlinConsumer.ktproj; kotlin_ref= ;;
        csharp) sdk=Microsoft.NET.Sdk; project=Consumer.csproj
                kotlin_ref='<ProjectReference Include="../kotlin/KotlinConsumer.ktproj" />' ;;
    esac
    cat > "$ws/$consumer/$project" <<EOF
<Project Sdk="$sdk">
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework><OutputType>Exe</OutputType>
    <ProduceReferenceAssembly>true</ProduceReferenceAssembly>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="../Kotlin library/Producer.ktproj" />
    $kotlin_ref
  </ItemGroup>
</Project>
EOF
done
cat > "$ws/kotlin/RecordCompileReferences.targets" <<'EOF'
<Project>
  <Target Name="RecordCompileReferences" BeforeTargets="DotKtPrepareBackend" DependsOnTargets="DotKtResolveReferenceSets">
    <WriteLinesToFile File="$(IntermediateOutputPath)backend-compile-refs.txt"
                      Lines="@(_DotKtCompileReference->'%(FullPath)')" Overwrite="true" />
  </Target>
  <Target Name="RecordFrontendReferences" BeforeTargets="KotlinCompile" DependsOnTargets="DotKtResolveFrontendClasspath">
    <WriteLinesToFile File="$(IntermediateOutputPath)frontend-references-$(RecordInvocation).txt"
                      Lines="@(DotKtResolvedFrontendClasspath->'%(Identity)|%(SourceAssembly)')" Overwrite="true" />
  </Target>
</Project>
EOF
cat > "$ws/kotlin/Program.kt" <<'EOF'
import refprobe.Bound
import refprobe.Box
import refprobe.Cell
import refprobe.Echo
import refprobe.ExtensionHost
import refprobe.inspectArgument
import refprobe.InvariantBox
import refprobe.MemberIndex
import refprobe.OpenEcho
import refprobe.Tagged
import refprobe.replaceCell
import refprobe.supplied
import refprobe.via

private data class PeerValue<T>(private val payload: T)
private class DerivedView : refprobe.DispatchCollision<String>()

fun result(): Int {
    val value = Bound(41)
    check(refprobe.echo(value) === value && refprobe.echo(42) == 42 && refprobe.echo<Int?>(null) == null)
    val box = Box(value)
    // Without the inline carrier on the reference image, this return is illegal.
    supplied { return box.echo().number + 1 }
    return 0
}

private class Direct : Tagged {
    override var <R> Cell<R>.item: Int
        get() = n
        set(v) { n = v }
}

private class Joint : Bound(42), refprobe.Left, refprobe.Right
private class FixedFactory : refprobe.Factory<Joint> {
    override fun <A : Joint> make(): Any = "fixed"
}

open class KotlinEcho : OpenEcho() {
    var overrideCalls = 0
        private set

    override fun <T> echo(value: T): T {
        overrideCalls++
        return super.echo(value)
    }
}

private class InheritedEcho : KotlinEcho()

class OverriddenIndex : MemberIndex() {
    override fun get(index: Int): Int = super.get(index) + 1
}

class KotlinDirectEcho<X> : Echo {
    var calls = 0
        private set

    override fun <T> echo(value: T): T {
        calls++
        return value
    }
}

class KotlinAbstractCounter<X> : refprobe.AbstractCounter() {
    override fun <T : refprobe.Material> count(): Int = 47
}

class KotlinOpenCounter<X> : refprobe.OpenCounter() {
    override fun <T : refprobe.Material> count(): Int = 48
    override fun <T : refprobe.Material> mix(value: T, increment: Int): T = super.mix(value, increment + 5)
}

class KotlinVectorCounter : refprobe.VectorCounter {
    override fun <T> count(values: Array<T>) = 1
    override fun <T> count(rows: Array<Array<T>>) = 2
}

class KotlinInterfaceCounter : refprobe.InterfaceCounter {
    override fun <T : refprobe.InterfaceMaterial> count(): Int = 49
    override fun <T : refprobe.InterfaceMaterial> echo(value: T): T = value
}

@Suppress("UNCHECKED_CAST")
private fun <E> checkErasedBox(values: Array<Any?>) {
    // E=String does not turn the original Object[] into a String[].
    val box = InvariantBox(values as Array<E>)
    val star: InvariantBox<*> = box
    check(star === box && star.value === values && star.accesses == 1)
    check(star.current() === values && star.accesses == 2)
    check(star.label("text") == "text" && star.label(42) == "number")
    check(star.Entry(17).code == 17 && star.Entry("ab").code == 2)
    check(box.echo(values, null) === values && box.choose(values, 42) === values && box.second(values, 42) == 42)
}

private fun checkCallbacks() {
    var calls = 0
    val action: (String?) -> Unit = refprobe.passAction { value -> check(value == null); calls++ }
    refprobe.acceptAction(action)
    check(calls == 1 && refprobe.passOptional(null) == null)
    check(refprobe.passNumber { it + 1 }(41) == 42)
    val generic = refprobe.GenericCallbackOwner<String>()
    val escaped = run {
        generic.call { return@run it + 42 }
        error("generic owner callback lost its non-local return")
    }
    val projected: refprobe.GenericCallbackOwner<*> = generic
    check(escaped == 42 && projected.sibling { it + 41 } == 42)
    val deferred: suspend () -> Int = { 42 }
    check(generic.roundtrip(deferred) === deferred)
    check(refprobe.passSuspend(deferred) === deferred)
}

// Must expand the selected payload, not a relay inside the producer.
private fun leaveInline(): Int {
    refprobe.collectMaybe(42) { return 42 }
    error("non-local return lost")
}

private fun leaveForwarded(): Int {
    return refprobe.forward { return 42 }
}

private fun leaveReceiver(): Int {
    var evaluations = 0
    fun receiver() = InvariantBox<Int?>(++evaluations)
    receiver().inspectAccesses { return (it as Int) + evaluations }
    error("inline receiver did not return from the caller")
}

private fun introducedProjection(): String {
    val owner: refprobe.IntroducedProjection<*> = refprobe.IntroducedProjection("retained")
    val ordinary = owner.ordinary("abc")
    check(owner.dedicated("abc") == "retained")
    check(with(owner) { 8.retainedRole() } == 8L)
    val entry = owner.Entry(3)
    check(entry.enclosing() == "retained")
    return "$ordinary/${owner.mark}/${entry.code}/${refprobe.displaced()}"
}

fun main() {
    val view: refprobe.DispatchCollision<*> = DerivedView()
    check(view.existing() == 42)
    check(leaveInline() == 42)
    check(leaveForwarded() == 42 && refprobe.forward { 41 } == 42)
    println("introduced:" + introducedProjection())
    val callback: () -> Unit = {}
    val live = refprobe.collectMaybe(42, callback)
    println("live:" + if (live is Array<*>) live[0] else live)
    check(refprobe.deferredStreamTest<System.IO.MemoryStream>(System.IO.MemoryStream())())
    check(!refprobe.deferredStreamTest<System.IO.MemoryStream>("not a stream")())
    check((refprobe.qualified<Int?>(42) as System.Object).GetType() == (arrayOf(42) as System.Object).GetType())
    val expanded = refprobe.collectMaybe(42) {} as Array<*>
    check(expanded[0] == 42 && expanded[1] == null)
    var nextIndex = 0
    val initialized = refprobe.initialized(2) { i -> check(i == nextIndex++); i + 1 }
    check(nextIndex == 2 && initialized[0] == 1 && initialized[1] == 2)
    val row = arrayOf(41)
    val nested = arrayOf(row)
    check(refprobe.RowHost().countRows(nested) == 1)
    // The same int[][] reaches different slots. Only the selected declaration
    // distinguishes a vector of rows from a jagged array of cells.
    val counts: refprobe.VectorCounter = KotlinVectorCounter()
    check(counts.count<Array<Int>>(nested) == 1 && counts.count<Int>(nested) == 2)
    check(refprobe.nestedArray(nested, 42) === nested && row[0] == 42)
    // All three omitted arguments must still reach their own declaration
    // slots after replacing just the implementation DLL.
    refprobe.checkDefaults(3, 27)
    check(refprobe.MemberSlot(42)[0] == 42 && refprobe.ExtensionIndex()[42] == 42)
    check(InvariantBox("different T").readPeer(InvariantBox(42)) == 42)
    check(leaveReceiver() == 1)
    val projectedSource: refprobe.InlineChild<*> = refprobe.InlineChild<Int?>(42)
    check(projectedSource.read {} == 42)
    // Generated equality reads a private getter through a projected peer.
    val peer: Any = PeerValue("same")
    check(peer == PeerValue("same") && peer == PeerValue<Any>("same") && peer != PeerValue(42))
    check(refprobe.keepQualified<Int?>(42) == 42)
    check(refprobe.previous(42) == 42)
    check(refprobe.Colliding("a", listOf<Int?>(null)).code == 1)
    check(refprobe.Colliding("a", listOf<Long?>(null)).code == 2)
    val erasedKeys: Iterable<String> = listOf("one", "two")
    check(refprobe.readErasedRows(erasedKeys) == 2 && refprobe.ErasedRows(erasedKeys).code == 12)
    check(refprobe.chooseErased(refprobe.OnlyLeft(), 1) == 42)
    check((object : refprobe.Source<String> {}).collect())
    check((object : refprobe.Sink<String> {}).put(System.Collections.Generic.List<String>()))
    check(Box.Named.named() + Box.marker() == 42)
    val factory: refprobe.Factory<Joint> = FixedFactory()
    check(factory.make<Joint>() == "fixed")
    // A relay with no value operand keeps its exact invariant material type
    // when the implementation changes from forwarding to construction.
    val fixedBuilder = refprobe.FixedBuilder()
    val builder: refprobe.Builder<refprobe.Material> = fixedBuilder
    val direct = builder.build<refprobe.Widget<*>>() as System.Object
    check((fixedBuilder.build<refprobe.Widget<*>>() as System.Object).GetType() == direct.GetType())
    val through = refprobe.relay<refprobe.Widget<*>>(builder) as System.Object
    check(through.GetType() == direct.GetType())
    val interfaceBuilder: refprobe.InterfaceBuilder<refprobe.InterfaceMaterial> = refprobe.FixedInterfaceBuilder()
    val interfaceDirect = interfaceBuilder.build<refprobe.InterfaceWidget<*>>() as System.Object
    val interfaceThrough = refprobe.relayInterface<refprobe.InterfaceWidget<*>>(interfaceBuilder) as System.Object
    val expected = System.Collections.Generic.Queue<refprobe.InterfaceWidget<*>>() as System.Object
    check(interfaceThrough.GetType() == interfaceDirect.GetType() && interfaceDirect.GetType() == expected.GetType())
    val abstractCounter: refprobe.AbstractCounter = KotlinAbstractCounter<String>()
    val openCounter: refprobe.OpenCounter = KotlinOpenCounter<String>()
    check(abstractCounter.count<refprobe.Material>() == 47 && openCounter.count<refprobe.Material>() == 48)
    check(refprobe.applyMaterialSlots(openCounter, refprobe.Material()) && openCounter.visits == 9)
    check(refprobe.applyInterfaceCounter(KotlinInterfaceCounter()) == 49)
    check(result() == 42)
    val tagged: Tagged = Direct()
    val cell = Cell<String>(7)
    with(tagged) { cell.item = 42; check(cell.item == 42) }
    var slot: Cell<*> = cell
    check(slot === cell)
    var calls = 0
    fun next(): Cell<Int> { calls++; return Cell(17) }
    val written = replaceCell(replacement = next(), cell = kotlin.clr.byref(slot))
    check(calls == 1 && slot === written && slot.n == 17)
    checkErasedBox<String>(arrayOf<Any?>("retained"))
    checkCallbacks()
    val inherited = InheritedEcho()
    // Kotlin dispatch, including super, must not cast the original Object[] to String[].
    check(refprobe.preservesErasedArray(inherited) && inherited.overrideCalls == 1 && inherited.baseCalls == 1)
    val indexed: MemberIndex = OverriddenIndex()
    indexed[1] = 41
    indexed["callable"] = "callable"
    check(indexed[1] == 42 && indexed.get(1) == 42 && indexed["read"] == 4 && indexed.get(true) == 42)
    println("witness:" + via {})
    println("extension:" + ExtensionHost.inspectArgument<Int?>(null))
}
EOF
cat > "$ws/csharp/Program.cs" <<'EOF'
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Threading.Tasks;
using refprobe;
using Phase = refprobe.CallbackOwner.Phase;

var erasedKeys = new List<string> { "one", "two" };
if (ApiKt.readErasedRows(erasedKeys) != 2 || new ErasedRows(erasedKeys).code != 12 ||
    ApiKt.chooseErased<OnlyLeft, int>(new OnlyLeft(), 1) != 42)
    throw new Exception("An added overload changed the selected CLR binary entry");

var derivedIndex = new OverriddenIndex();
derivedIndex[1] = 41;
MemberIndex baseIndex = derivedIndex;
MemberRead interfaceIndex = derivedIndex;
if (baseIndex[1] != 42 || derivedIndex[1] != 42 || baseIndex.ReadAt(1) != 42 || baseIndex[new[] { "x" }] != 1 ||
    baseIndex.get((object)new List<string> { "x", "y" }) != 2 ||
    baseIndex["read"] != 4 || interfaceIndex["read"] != 4 || baseIndex.get(true) != 42 || baseIndex.get_Item(1) != 71)
    throw new Exception("Member bracket projection changed the selected methods or virtual dispatch");
var memberIndexes = typeof(MemberIndex).GetDefaultMembers().OfType<System.Reflection.PropertyInfo>().ToArray();
if (memberIndexes.Length != 3 || !memberIndexes.Single(p => p.GetIndexParameters()[0].ParameterType == typeof(int)).CanWrite ||
    memberIndexes.Single(p => p.GetIndexParameters()[0].ParameterType == typeof(string)).CanWrite)
    throw new Exception("Incompatible setters and non-operator functions must not become indexer accessors");
var mixedIndex = new MixedIndex();
mixedIndex.Add(0);
mixedIndex[0] = 41;
if (mixedIndex["x"] != 42 || mixedIndex[0] != 41 || mixedIndex.Item != 19)
    throw new Exception("The new overload did not preserve the existing CLR default indexer or normal Item property");
var extensionIndex = new ExtensionIndex();
if (extensionIndex["abc"] != 3 || extensionIndex[42] != 42)
    throw new Exception("A historical or unrelated indexed property displaced a bracket call");
extensionIndex["abc"] = 7;
if (extensionIndex["abc"] != 7)
    throw new Exception("A competing historical getter displaced the paired setter");
if (args.Length == 0) {
    // The frozen binary also checks the new signatures; it cannot reference them directly.
    var indexes = typeof(ExtensionIndex).GetDefaultMembers().OfType<System.Reflection.PropertyInfo>()
        .Where(p => p.GetIndexParameters().Length == 2).ToArray();
    if ((int)indexes.Single(p => p.GetIndexParameters()[0].ParameterType == typeof(string))
            .GetValue(extensionIndex, new object[] { "abc", 5 })! != 108 ||
        (int)indexes.Single(p => p.GetIndexParameters()[0].ParameterType == typeof(int))
            .GetValue(extensionIndex, new object[] { 42, 5 })! != 47)
        throw new Exception("Retaining an earlier indexer removed the current overload");
    var currentSlot = (MemberSlot<string>)typeof(MemberSlot<string>).GetConstructor(new[] { typeof(string), typeof(int) })!
        .Invoke(new object[] { "current", 1 });
    if (currentSlot["key"] != "current")
        throw new Exception("Retaining the old constructor removed the current typed constructor");
}

var memberSlot = new MemberSlot<string>("first");
string original = memberSlot["key"];
memberSlot["key"] = "second";
if (original != "first" || memberSlot["key"] != "second")
    throw new Exception("The indexer must share the typed CLR facade of its generic owner methods");

var nullableIndex = new NullableIndex("initial");
nullableIndex[null] = null;
var nullableProperty = typeof(NullableIndex).GetDefaultMembers().OfType<System.Reflection.PropertyInfo>().Single();
if (nullableIndex[null] is not null || new System.Reflection.NullabilityInfoContext().Create(nullableProperty).ReadState
    != System.Reflection.NullabilityState.Nullable)
    throw new Exception("The indexer must publish its nullable CLR contract");

string callbackResult = "";
var callbackIndex = new CallbackIndex();
callbackIndex["key"] = s => callbackResult = s.ToUpperInvariant();
Action<string> callback = callbackIndex["key"];
callback("value");
var defaultAttribute = (System.Reflection.DefaultMemberAttribute)typeof(CallbackIndex)
    .GetCustomAttributes(typeof(System.Reflection.DefaultMemberAttribute), false).Single();
if (callbackResult != "VALUE" || defaultAttribute.MemberName != "Cell")
    throw new Exception("The indexer must forward through the typed callback facade and keep the authored default name");

JoinedIndex joinedIndex = new JoinedIndexBody();
if (joinedIndex[1] != 42)
    throw new Exception("An explicit operator redeclaration must join the competing inherited indexers");

// CLR type arguments are the only evidence a C# caller supplies.
if (ApiKt.typed<int>(i => i.ToString())?.Invoke(42) != "42" || ApiKt.typed<int>(null) != null)
    throw new Exception("Unexpected callback result.");
var invocations = 0;
var collected = DefaultsKt.collectMaybe<int>(42, () => invocations++);
if (invocations != 1 || (args.Length == 0
        ? collected is not string replacementValue || replacementValue != "changed"
        : collected is not object[] { Length: 2 } array || !Equals(array[0], 42) || array[1] != null))
    throw new Exception("Unexpected callable inline result.");
var description = DefaultsKt.describe<string, int?>();
if (description != (args.Length == 0 ? "clr" : "unused"))
    throw new Exception("Unexpected reified result.");
if (ExtensionHost<string>.countValues(1, 2) != 2 ||
    ExtensionHost<string>.inspectArgument(42) != (args.Length == 0 ? "int" : "unused") ||
    ExtensionHost<string>.inspectArgument<string, int?>(null) != (args.Length == 0 ? "nullable" : "unused"))
    throw new Exception("Static extension mixed the receiver and method type arguments.");
var ints = new List<int> { 42 };
if (!ApiKt.matches<int?>(null) || !ApiKt.matches<int?>((object)42) ||
    ApiKt.matches<int>(null) || ApiKt.matches<string>(null) ||
    !ApiKt.matches<List<int>>(ints) || ApiKt.matches<List<string>>(ints))
    throw new Exception("CLR reified runtime tests lost nullability or closed type identity.");
if (ApiKt.qualified<int>(42) is not int[] { Length: 1 } qualified || qualified[0] != 42)
    throw new Exception("A non-null value did not reach the Kotlin body.");
if (!Equals(ApiKt.keepQualified<int?>(42), 42))
    throw new Exception("A non-reified entry lost the caller's qualified argument.");
try {
    ApiKt.keepQualified<int?>(null!);
    throw new Exception("The non-reified entry admitted a null value.");
} catch (ArgumentNullException e) when (e.ParamName == "value") { }
int?[] nullableValues = ApiKt.qualified<int?>(42);
if (nullableValues.Length != 1 || !Equals(ApiKt.readQualified(nullableValues), 42))
    throw new Exception("The CLR entry changed the caller's chosen type argument.");
nullableValues[0] = null;
if (ApiKt.readUnknown(nullableValues) != null || ApiKt.readPlain(nullableValues) != null)
    throw new Exception("A nullable element read lost a legitimate null.");
try {
    ApiKt.readQualified(nullableValues);
    throw new Exception("A null written after publication escaped through a T & Any read.");
} catch (NullReferenceException) { }
foreach (bool iterate in new[] { false, true }) {
    if (!Equals(ApiKt.readAfterEdit<int?>(42, iterate, xs => ((int?[])xs)[0] = 43), 43))
        throw new Exception("A Kotlin read did not observe the CLR alias write.");
    try {
        ApiKt.readAfterEdit<int?>(42, iterate, xs => ((int?[])xs)[0] = null);
        throw new Exception("A null written by a CLR alias escaped through a T & Any read.");
    } catch (NullReferenceException) { }
}
try {
    ApiKt.qualified<string>(null!);
    throw new Exception("The CLR entry accepted null in a T & Any parameter.");
} catch (ArgumentNullException e) when (e.ParamName == "value") { }
var nativeInts = new[] { 42 };
if (!ReferenceEquals(ApiKt.widenVector<object, int>(nativeInts), nativeInts))
    throw new Exception("Widening a Kotlin array view changed its CLR vector.");
int[] originalNestedRow = [41];
int[][] jaggedInput = [originalNestedRow];
if (new RowHost().countRows<int>(jaggedInput) != 1 || ApiKt.useRowHost(new ClrRowHost()) != 42 ||
    ApiKt.useRows(new ClrRowReader()) != 42)
    throw new Exception("A nested vector lost its virtual dispatch slot or original row.");
VectorCounter counter = new ClrVectorCounter();
int[] sharedVector = [38];
if (counter.count<int>(sharedVector) != 1 || sharedVector[0] != 39 ||
    counter.count<int>([sharedVector]) != 1 || sharedVector[0] != 40)
    throw new Exception("The CLR caller did not reach both typed virtual overloads with the original storage.");
if (ApiKt.countVectors(counter, sharedVector) != 42 || sharedVector[0] != 42)
    throw new Exception("Kotlin virtual dispatch did not preserve the captured binder and original storage.");
var nestedResult = ApiKt.nestedArray(jaggedInput, 42);
Func<int[][], int, Array> nestedEntry = ApiKt.nestedArray;
if (nestedEntry.Method.ReturnType != typeof(Array) ||
    !nestedEntry.Method.GetParameters().Select(p => p.ParameterType).SequenceEqual(new[] { typeof(int[][]), typeof(int) }) ||
    !ReferenceEquals(nestedResult, jaggedInput) || originalNestedRow[0] != 42)
    throw new Exception("A nested vector input must retain its ordinary binder and mutate the original row without narrowing the result.");
if (ApiKt.privateUnsignedVector() is not uint[][] { Length: 0 })
    throw new Exception("A private inline callback lost the nested unsigned array type.");
if (ApiKt.parse<DayOfWeek>("Monday") != DayOfWeek.Monday || ApiKt.numeric(42) != 42)
    throw new Exception("A valid bounded argument did not reach the Kotlin body.");
try {
    ApiKt.numeric("not a number");
    throw new Exception("An erased Kotlin bound was ignored.");
} catch (ArgumentException) { }
var host = new ReifiedHost();
if (!host.matchesUnsignedNullableList<List<uint?>>() || host.matchesUnsignedNullableList<List<uint>>())
    throw new Exception("CLR and Kotlin reflected closed types disagree.");

// Evaluator results must not cancel the variance of the declared inputs.
if (!typeof(Source<object>).IsAssignableFrom(typeof(Source<string>)) ||
    !typeof(Sink<string>).IsAssignableFrom(typeof(Sink<object>)))
    throw new Exception("A default evaluator invalidated interface variance.");
var value = new Bound(42);
ApiKt.trace(42);
if (DefaultsKt.previous(42) != 42 || ApiKt.withDefault(42) != 42 ||
    ApiKt.echo(42) != 42 || ApiKt.echo<int?>(null) != null || ApiKt.echo<int?>(42) != 42 ||
    !ReferenceEquals(ApiKt.echo(value), value) || value.second("first", 42) != 42)
    throw new Exception("The CLR generic entry did not preserve its source argument.");
if (!ReferenceEquals(new Box<Bound>(value).echo(value), value))
    throw new Exception("The implementation assembly did not execute.");

Func<Builder<Material>, object> relay = DefaultsKt.relay<NativeMaterial>;
Func<InterfaceBuilder<InterfaceMaterial>, object> relayInterface = DefaultsKt.relayInterface<NativeMaterial>;
Func<int> countMaterial = DefaultsKt.countMaterial<NativeMaterial>;
if (relay(new FixedBuilder()).GetType() != typeof(Queue<NativeMaterial>) ||
    relayInterface(new FixedInterfaceBuilder()).GetType() != typeof(Queue<NativeMaterial>) ||
    countMaterial() != 42 || ApiKt.applyCounter(new ExternalCounter()) != 43)
    throw new Exception("An ordinary CLR generic call lost its type argument or exact nominal input.");
CheckOrdinaryEntry(relay, typeof(Material), typeof(Builder<Material>));
CheckOrdinaryEntry(relayInterface, typeof(InterfaceMaterial), typeof(InterfaceBuilder<InterfaceMaterial>));
CheckOrdinaryEntry(countMaterial, typeof(Material));
var externalInterfaceCounter = new ExternalInterfaceCounter();
InterfaceCounter kotlinInterfaceCounter = new KotlinInterfaceCounter();
if (ApiKt.applyInterfaceCounter(externalInterfaceCounter) != 44 || ((InterfaceCounter)externalInterfaceCounter).count<ValueMaterial>() != 45 ||
    ApiKt.applyInterfaceCounter(kotlinInterfaceCounter) != 49 || kotlinInterfaceCounter.count<ValueMaterial>() != 49)
    throw new Exception("An interface-bound virtual method must accept an ordinary CLR implementation and dispatch both ways.");
var valueMaterial = new ValueMaterial(42);
if (((InterfaceCounter)externalInterfaceCounter).echo(valueMaterial) != valueMaterial ||
    !Equals(ApiKt.applyInterfaceEcho(externalInterfaceCounter, valueMaterial), valueMaterial) || externalInterfaceCounter.Echoes != 3 ||
    kotlinInterfaceCounter.echo(valueMaterial) != valueMaterial)
    throw new Exception("An interface-bound ordinary override must receive and return the CLR value argument.");
AbstractCounter abstractCounter = new KotlinAbstractCounter<string>();
OpenCounter openCounter = new KotlinOpenCounter<string>();
if (abstractCounter.count<Material>() != 47 || openCounter.count<Material>() != 48)
    throw new Exception("A generic owner must implement inherited ordinary CLR virtual slots.");
var externalCounter = new ExternalCounter();
var material = new Material();
MaterialCounter viaInterface = openCounter;
viaInterface.handle(material);
if (!ReferenceEquals(openCounter.mix(material, 2), material) || openCounter.visits != 8 ||
    !ApiKt.applyMaterialSlots(externalCounter, material) || externalCounter.Visits != 4)
    throw new Exception("The material virtual must preserve void and mixed scalar signatures across CLR and Kotlin slots.");

var nativeQueue = new Queue<NativeMaterial>();
nativeQueue.Enqueue(new NativeMaterial());
CheckNativeQueue(ApiKt.nativeQueue, nativeQueue);
CheckNativeQueue(ApiKt.reifiedNativeQueue, nativeQueue);

static void CheckNativeQueue(Func<Queue<NativeMaterial>, Queue<NativeMaterial>> entry, Queue<NativeMaterial> values)
{
    var definition = entry.Method.GetGenericMethodDefinition();
    var queue = typeof(Queue<>).MakeGenericType(definition.GetGenericArguments().Single());
    CheckOrdinaryEntry(entry, typeof(Material), queue);
    if (definition.ReturnType != queue || !ReferenceEquals(entry(values), values))
        throw new Exception("The CLR facade changed the selected native construction.");
}

static void CheckOrdinaryEntry(Delegate entry, Type bound, params Type[] parameters)
{
    var definition = entry.Method.GetGenericMethodDefinition();
    var rows = definition.GetGenericArguments();
    if (!definition.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(parameters) ||
        rows.Length != 1 || !rows[0].GetGenericParameterConstraints().SequenceEqual(new[] { bound }) ||
        (rows[0].GenericParameterAttributes & System.Reflection.GenericParameterAttributes.SpecialConstraintMask) != 0)
        throw new Exception($"Incorrect CLR declaration for {definition.Name}.");
}

var constructed = new InvariantBox<string>("constructed");
if (constructed.inspectAccesses(x => (int)x + 42) != 42) throw new Exception("Wrong inline receiver");
Func<int> instanceCount = constructed.count<NativeMaterial>;
CheckOrdinaryEntry(instanceCount, typeof(Material));
if (instanceCount() != 42) throw new Exception("Lost the method bound on a generic owner.");
if (typeof(InvariantBox<string>).GetMethod("set_value", new[] { typeof(object) }) is not null)
    throw new Exception("An erased Kotlin setter must not bypass the typed property.");
string text = constructed.value;
// !0 and !!0 must not be interchanged or leak the erased Kotlin body.
string currentText = constructed.ReadCurrent();
string echoed = constructed.echo("typed", null);
if (new DispatchCollision<string>().f(42) != 1) throw new Exception("Lost virtual projection.");
string first = constructed.choose(echoed, 42);
int second = constructed.second(first, 42);
if (currentText != text || first != "typed" || second != 42) throw new Exception("Incorrect owner or method argument.");
InvariantBox<string> made = ApiKt.makeBox("made");
Func<InvariantBox<string>, InvariantBox<string>> pass = ApiKt.passBox;
Func<InvariantBox<int>, int, int> swap = ApiKt.swapBoxValue;
if (pass.Method.GetParameters()[0].ParameterType != typeof(InvariantBox<string>) ||
    swap.Method.GetParameters()[0].ParameterType != typeof(InvariantBox<int>))
    throw new Exception("Nominal CLR parameters were replaced with erased carriers.");
if (text != "constructed" || made.value != "made" || made.GetType() != typeof(InvariantBox<string>) ||
    !ReferenceEquals(ApiKt.passBox(made), made) || !ReferenceEquals(ApiKt.passBox(constructed), constructed))
    throw new Exception("CLR construction and Kotlin factories must share the same nominal owner and identity.");
var boxed = new object();
if (!ReferenceEquals(new InvariantBox<object>(boxed).value, boxed))
    throw new Exception("Closing the ordinary constructor over object changed the stored reference.");
var mutable = new InvariantBox<int>(0);
mutable.value = 42;
if (mutable.accesses != 1 || ApiKt.swapBoxValue(mutable, 7) != 42 || mutable.accesses != 3)
    throw new Exception("CLR and Kotlin writes and reads must reach the same accessors once.");
int current = mutable.value;
if (current != 7 || mutable.accesses != 4)
    throw new Exception("The typed CLR getter must observe the Kotlin write through the same body.");

CheckVirtualEcho();
CheckCallbacks();
CheckWideCallbacks(args.Length == 0 ? 7 : 0);
await CheckSuspendCallbacks();
CheckProjectedSlot("dedicated", typeof(string));
CheckProjectedSlot("retainedRole", typeof(int));
if (args.Length == 0) return; // Same client, replacement implementation only.
using var stream = File.OpenRead(args[0]);
using var pe = new PEReader(stream);
var md = pe.GetMetadataReader();
var assembly = md.GetAssemblyDefinition();
if (assembly.Version != new Version(2, 3, 4, 5) ||
    !assembly.GetCustomAttributes().Select(md.GetCustomAttribute).Any(a =>
        a.Constructor.Kind == HandleKind.MemberReference &&
        md.GetMemberReference((MemberReferenceHandle)a.Constructor).Parent is var type &&
        type.Kind == HandleKind.TypeReference &&
        md.GetString(md.GetTypeReference((TypeReferenceHandle)type).Name) == "ReferenceAssemblyAttribute"))
    throw new Exception("Incorrect reference assembly identity or marker.");

var box = md.TypeDefinitions.Select(md.GetTypeDefinition).Single(t => md.GetString(t.Name) == "Box`1");
var bound = md.TypeDefinitions.Single(h => md.GetString(md.GetTypeDefinition(h).Name) == "Bound"
    && md.GetString(md.GetTypeDefinition(h).Namespace) == "refprobe");
var parameters = box.GetGenericParameters().Select(md.GetGenericParameter).OrderBy(p => p.Index).ToArray();
if (parameters.Length != 1 ||
    !parameters[0].GetConstraints().Select(h => md.GetGenericParameterConstraint(h).Type)
        .SequenceEqual(new EntityHandle[] { bound }))
    throw new Exception("Expected one ordinary type parameter with the authored Bound constraint.");
foreach (var handle in md.MethodDefinitions)
{
    var method = md.GetMethodDefinition(handle);
    var name = md.GetString(method.Name);
    var owner = md.GetString(md.GetTypeDefinition(method.GetDeclaringType()).Name);
    var rva = method.RelativeVirtualAddress;
    if (rva != 0 && !pe.GetMethodBody(rva).GetILBytes().SequenceEqual(new byte[] { 0x14, 0x7a }))
        throw new Exception($"Non-stub reference body: {md.GetString(method.Name)}.");
    if ((owner == "AbstractApi" && name == "action" && rva != 0) ||
        (owner == "Box`1" && name == "echo" && rva == 0))
        throw new Exception($"Wrong reference body presence for {name}.");
}

using var implementation = File.OpenRead(args[1]);
using var implementationPe = new PEReader(implementation);
using var executable = File.OpenRead(args[2]);
using var executablePe = new PEReader(executable);
using var executableReference = File.OpenRead(args[3]);
using var executableReferencePe = new PEReader(executableReference);
CheckImageKind(pe, args[0], executable: false);
CheckImageKind(implementationPe, args[1], executable: false);
CheckImageKind(executablePe, args[2], executable: true);
CheckImageKind(executableReferencePe, args[3], executable: false);
CheckDotKtAbiProfile(md, args[0]);
CheckDotKtAbiProfile(implementationPe.GetMetadataReader(), args[1]);
CheckDotKtAbiProfile(executablePe.GetMetadataReader(), args[2]);
CheckDotKtAbiProfile(executableReferencePe.GetMetadataReader(), args[3]);
CheckBoxConstructors(md, args[0]);
CheckBoxConstructors(implementationPe.GetMetadataReader(), args[1]);
if (SourceMetadata(pe) != SourceMetadata(implementationPe))
    throw new Exception("Kotlin source metadata changed across reference stripping.");
var refPlacement = Placement(md);
var implPlacement = Placement(implementationPe.GetMetadataReader());
if (implPlacement.Count(row => row.Attribute == "KotlinCompanionInstanceAttribute") != 2 ||
    !implPlacement.Any(row => row.Attribute == "KotlinDotKtAbiAttribute") ||
    !refPlacement.SequenceEqual(implPlacement))
    throw new Exception("TypeDef and companion-link metadata changed across reference stripping.");

#nullable enable
static void CheckWideCallbacks(int replacementBias)
{
    if (ApiKt.applyWide((first, _, _, _, _, _, _, _, _, _,
            _, _, _, _, _, _, _, _, _, _, _, _, last) => 100 * first + last) != 123 ||
        ApiKt.applyWide((first, _, _, _, _, _, _, _, _, _,
            _, _, _, _, _, _, _, _, _, _,
            _, _, _, _, _, _, _, _, _, _,
            _, _, _, _, _, _, _, _, _, last) => 100 * first + last) != 140)
        throw new Exception("C# could not select and invoke the ordinary wide overload by lambda arity.");

    var returned = ApiKt.makeWide(5);
    var expected = 128 + replacementBias;
    if (returned(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23) != expected ||
        ApiKt.applyWide(returned) != expected)
        throw new Exception("The returned wide delegate could not be invoked or passed back to Kotlin.");

    var calls = new List<(string?, int)>();
    var action = ApiKt.passOptionalWide((first, _, _, _, _, _, _, _, _, _,
        _, _, _, _, _, _, _, _, _, _, _, _, last) => calls.Add((first, last)));
    action?.Invoke(null, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 42);
    if (!calls.SequenceEqual(new (string?, int)[] { ("kotlin", 23), (null, 42) }) ||
        ApiKt.passOptionalWide(null) is not null)
        throw new Exception("The nullable wide Unit callback did not preserve arguments, invocation, or null.");
}

static async Task CheckSuspendCallbacks()
{
    int calls = 0;
    var pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
    Func<Task<int>> operation = ApiKt.passSuspend(() => { calls++; return pending.Task; });
    Func<Task<int>> fromGeneric = new GenericCallbackOwner<string>().roundtrip(() => Task.FromResult(42));
    if (await fromGeneric() != 42) throw new Exception("Lost a closed suspend callback on a generic class.");
    if (calls != 0) throw new Exception("Storing a suspend value started it.");
    var result = operation();
    if (result.IsCompleted) throw new Exception("The callback did not await its input.");
    pending.SetResult(42);
    if (await result.WaitAsync(TimeSpan.FromSeconds(10)) != 42 ||
        await ApiKt.useSuspend(operation).WaitAsync(TimeSpan.FromSeconds(10)) != 42 || calls != 2)
        throw new Exception("A callback invocation must start one fresh operation.");
    Func<int, Task>? action = ApiKt.passOptionalUnit(n => { calls += n; return Task.CompletedTask; });
    await action!(3);
    if (calls != 5 || ApiKt.passOptionalUnit(null) != null)
        throw new Exception("Nullable callback and Unit result must be independent.");
    var nullableResult = ApiKt.optionalResult(text =>
        Task.FromResult<kotlin.Unit?>(text is string s && s == "text" ? null : throw new Exception("Lost text identity")));
    if (await nullableResult("text") != null)
        throw new Exception("A nullable Unit result must not be discarded.");
    var failure = new InvalidOperationException("failed operation");
    try {
        await ApiKt.useSuspend(() => Task.FromException<int>(failure));
        throw new Exception("Lost callback failure.");
    } catch (InvalidOperationException ex) when (ReferenceEquals(ex, failure)) { }
}

static void CheckCallbacks()
{
    var inputs = new List<string?>();
    Action<string?> action = ApiKt.passAction((string? item) => inputs.Add(item));
    action(null);
    Action<string?>? optional = ApiKt.passOptional(action);
    optional?.Invoke("optional");
    ApiKt.acceptAction(action);
    if (ApiKt.passOptional(null) is not null || !inputs.SequenceEqual(new string?[] { null, "optional", null }))
        throw new Exception("Action callbacks must preserve nullability, arguments, and call counts.");

    string[] items = ["sibling"];
    if (!ReferenceEquals(ApiKt.visit(items, action), items) || inputs.Last() != "sibling")
        throw new Exception("An unchanged array slot must not change the callback or copy the array.");

    var phases = new List<Phase?>();
    Action<Phase?> phaseAction = new CallbackOwner().roundtrip(phases.Add);
    phaseAction(null);
    phaseAction(Phase.READY);
    if (!phases.SequenceEqual(new Phase?[] { null, Phase.READY }))
        throw new Exception("The instance callback must preserve nullable enum arguments.");

    int calls = 0;
    Func<int, int> increment = ApiKt.passNumber(item => { calls++; return item + 1; });
    if (increment(41) != 42 || calls != 1)
        throw new Exception("The typed integer callback must run once.");

    Func<int, int> add = item => { calls++; return item + 41; };
    if (new GenericCallbackOwner<string>().call(add) != 41 ||
        new GenericCallbackOwner<int>().sibling(add) != 42 || calls != 3)
        throw new Exception("Concrete callback slots must stay typed on a generic owner.");
    Action<int> notify = amount => calls += amount;
    int item = new GenericCallbackOwner<int>().update(42, notify);
    if (item != 42 || calls != 5)
        throw new Exception("A callback must not erase its sibling's declared class binder.");

    var failure = new InvalidOperationException("C# callback");
    try {
        ApiKt.acceptAction(_ => throw failure);
        throw new Exception("The callback exception did not propagate.");
    } catch (InvalidOperationException actual) when (ReferenceEquals(actual, failure)) { }

    Action<string?> fromKotlin = ApiKt.makeAction("Kotlin callback: ");
    fromKotlin(null);
    try {
        fromKotlin("failed");
        throw new Exception("The Kotlin-created action did not execute.");
    } catch (InvalidOperationException actual) when (actual.Message == "Kotlin callback: failed") { }
}
#nullable restore

static void CheckVirtualEcho()
{
    var value = new string('x', 2);
    var direct = new ClrEcho();
    if (!ReferenceEquals(((Echo)direct).echo(value), value) ||
        !ReferenceEquals(ApiKt.invokeInterface(direct, value), value) || direct.Calls != 2)
        throw new Exception("Kotlin and CLR interface calls must reach the C# implementation once.");

    var joined = new ClrJoined();
    if (!ReferenceEquals(ApiKt.invokeJoined(joined, value), value) ||
        !ReferenceEquals(((ParallelEcho)joined).echo(value), value) ||
        !ReferenceEquals(ApiKt.invokeInterface(joined, value), value) || joined.Calls != 3)
        throw new Exception("The merged obligation must require just one ordinary C# implementation.");

    var child = new DefaultChild();
    if (!ReferenceEquals(((Echo)child).echo(value), value) ||
        !ReferenceEquals(ApiKt.invokeInterface(child, value), value))
        throw new Exception("The inherited default implementation must fill both interface slots.");

    var reimplemented = new ClrReimplementation();
    if (!ReferenceEquals(ApiKt.invokeInterface(reimplemented, value), value) ||
        !ReferenceEquals(ApiKt.invokeOpen(reimplemented, value), value) ||
        reimplemented.Calls != 1 || reimplemented.baseCalls != 1)
        throw new Exception("Reimplementing an interface must not replace the class slot.");

    var abstractEcho = new ClrAbstractEcho();
    if (!ReferenceEquals(((AbstractEcho)abstractEcho).echo(value), value) ||
        !ReferenceEquals(ApiKt.invokeAbstract(abstractEcho, value), value) ||
        !ReferenceEquals(ApiKt.invokeInterface(abstractEcho, value), value) || abstractEcho.Calls != 3)
        throw new Exception("The C# abstract-slot override must also implement the interface slot.");

    var open = new ClrOpenEcho();
    if (!ReferenceEquals(((OpenEcho)open).echo(value), value) ||
        !ReferenceEquals(ApiKt.invokeOpen(open, value), value) ||
        !ReferenceEquals(ApiKt.invokeInterface(open, value), value) || open.Calls != 3 || open.baseCalls != 3)
        throw new Exception("Kotlin and CLR calls must each reach the C# override and its base once.");
    try {
        ApiKt.preservesErasedArray(open);
        throw new Exception("A real CLR override must enforce its closed String[] parameter type.");
    } catch (InvalidCastException) { }
    if (open.Calls != 3 || open.baseCalls != 3)
        throw new Exception("The invalid CLR argument must be rejected before entering the override.");

    var kotlin = new KotlinEcho();
    if (!ReferenceEquals(kotlin.echo(value), value) ||
        !ReferenceEquals(((Echo)kotlin).echo(value), value) ||
        !ReferenceEquals(ApiKt.invokeOpen(kotlin, value), value) || kotlin.overrideCalls != 3 || kotlin.baseCalls != 3)
        throw new Exception("The Kotlin override across DLLs and its super body must each run once per call.");

    var distinct = new Distinct();
    if (!ReferenceEquals(((Echo)distinct).echo(value), value)) throw new Exception("Wrong echo slot");
    try {
        ((AnotherEcho)distinct).echo(value);
        throw new Exception("Two distinct interface slots shared one implementation.");
    } catch (InvalidOperationException ex) when (ex.Message == "second") { }

    var kotlinDirect = new KotlinDirectEcho<string>();
    if (!ReferenceEquals(kotlinDirect.echo(value), value) ||
        !ReferenceEquals(((Echo)kotlinDirect).echo(value), value) ||
        !ReferenceEquals(ApiKt.invokeInterface(kotlinDirect, value), value) || kotlinDirect.calls != 3)
        throw new Exception("The Kotlin interface implementation across DLLs must be callable by both languages.");
}

static void CheckProjectedSlot(string sourceName, Type input)
{
    if (typeof(IntroducedProjection<string>).GetInterfaces().SelectMany(type => type.GetMethods()).Count(method =>
        method.Name.StartsWith("$star$" + sourceName + "$", StringComparison.Ordinal) &&
        method.GetParameters().Select(parameter => parameter.ParameterType).SequenceEqual(new[] { input })) != 1)
        throw new Exception($"The short projected {sourceName} entry must have discriminated linkage.");
}

static void CheckBoxConstructors(MetadataReader reader, string path)
{
    var box = reader.TypeDefinitions.Select(reader.GetTypeDefinition).Single(t =>
        reader.StringComparer.Equals(t.Namespace, "refprobe") && reader.StringComparer.Equals(t.Name, "InvariantBox`1"));
    // Both images must declare second<U>(!0, !!0): !!0, not object inputs.
    var second = box.GetMethods().Select(reader.GetMethodDefinition).Single(m => reader.StringComparer.Equals(m.Name, "second"));
    var sig = reader.GetBlobReader(second.Signature);
    if (!sig.ReadSignatureHeader().IsGeneric || sig.ReadCompressedInteger() != 1 || sig.ReadCompressedInteger() != 2 ||
        sig.ReadSignatureTypeCode() != SignatureTypeCode.GenericMethodParameter || sig.ReadCompressedInteger() != 0 ||
        sig.ReadSignatureTypeCode() != SignatureTypeCode.GenericTypeParameter || sig.ReadCompressedInteger() != 0 ||
        sig.ReadSignatureTypeCode() != SignatureTypeCode.GenericMethodParameter || sig.ReadCompressedInteger() != 0)
        throw new Exception($"Unexpected mixed owner/method signature in {path}.");

    bool typed = false, erased = false;
    foreach (var ctor in box.GetMethods().Select(reader.GetMethodDefinition))
    {
        if (!reader.StringComparer.Equals(ctor.Name, ".ctor")) continue;
        var signature = reader.GetBlobReader(ctor.Signature);
        if (signature.ReadSignatureHeader().IsGeneric || signature.ReadCompressedInteger() != 1 ||
            signature.ReadSignatureTypeCode() != SignatureTypeCode.Void) continue;
        var type = signature.ReadSignatureTypeCode();
        bool requiredModifier = false;
        while (type is SignatureTypeCode.RequiredModifier or SignatureTypeCode.OptionalModifier)
        {
            requiredModifier |= type == SignatureTypeCode.RequiredModifier;
            _ = signature.ReadTypeHandle();
            type = signature.ReadSignatureTypeCode();
        }

        bool isPublic = (ctor.Attributes & System.Reflection.MethodAttributes.MemberAccessMask) ==
            System.Reflection.MethodAttributes.Public;
        typed |= isPublic && !requiredModifier && type == SignatureTypeCode.GenericTypeParameter &&
            signature.ReadCompressedInteger() == 0;
        if (type != SignatureTypeCode.Object) continue;
        // An ordinary object parameter would let C# construct InvariantBox<string> from any object.
        if (isPublic && !requiredModifier)
            throw new Exception($"Erased InvariantBox<T> constructor is visible to C# in {path}.");
        erased |= requiredModifier;
    }
    if (!typed || !erased)
        throw new Exception($"Expected the typed and modreq-protected InvariantBox<T> constructors in {path}.");
}

static void CheckImageKind(PEReader image, string path, bool executable)
{
    var characteristics = image.PEHeaders.CoffHeader.Characteristics;
    var startup = image.PEHeaders.CorHeader!.EntryPointTokenOrRelativeVirtualAddress;
    if ((characteristics & Characteristics.ExecutableImage) == 0 ||
        ((characteristics & Characteristics.Dll) == 0) != executable || (startup != 0) != executable)
        throw new Exception($"Unexpected PE image kind for {path}: {characteristics}, CLR entry point 0x{startup:x8}.");
}

#nullable enable
static void CheckDotKtAbiProfile(MetadataReader reader, string path)
{
    var values = new List<string?>();
    foreach (var handle in reader.GetAssemblyDefinition().GetCustomAttributes())
    {
        var attribute = reader.GetCustomAttribute(handle);
        if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
        var ctor = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
        if (ctor.Parent.Kind != HandleKind.TypeReference) continue;
        var type = reader.GetTypeReference((TypeReferenceHandle)ctor.Parent);
        if (!reader.StringComparer.Equals(type.Namespace, "System.Reflection") ||
            !reader.StringComparer.Equals(type.Name, "AssemblyMetadataAttribute")) continue;
        var blob = reader.GetBlobReader(attribute.Value);
        if (blob.ReadUInt16() == 1 && blob.ReadSerializedString() == "DotKt.Abi")
            values.Add(blob.ReadSerializedString());
    }
    if (values is not ["1"])
        throw new Exception($"Expected exactly one DotKt.Abi=1 descriptor in {path}.");
}
#nullable restore

static string SourceMetadata(PEReader image)
{
    var reader = image.GetMetadataReader();
    var field = reader.FieldDefinitions.Select(reader.GetFieldDefinition)
        .Single(row => reader.GetString(row.Name) == "readOnlyField");
    if ((field.Attributes & (System.Reflection.FieldAttributes.InitOnly | System.Reflection.FieldAttributes.Literal)) != 0)
        throw new Exception("The field lost its CLR addressable storage.");
    var row = reader.ManifestResources.Select(reader.GetManifestResource)
        .Single(r => reader.StringComparer.Equals(r.Name, "DotKt.KotlinMetadata"));
    var directory = image.PEHeaders.CorHeader!.ResourcesDirectory;
    var data = image.GetSectionData(directory.RelativeVirtualAddress + (int)row.Offset).GetReader();
    return Convert.ToHexString(data.ReadBytes(data.ReadInt32()));
}

static (string Type, string Attribute, string Blob)[] Placement(MetadataReader reader)
{
    string Identity(TypeDefinitionHandle handle)
    {
        var type = reader.GetTypeDefinition(handle);
        var parent = type.GetDeclaringType();
        return parent.IsNil ? reader.GetString(type.Namespace) + "." + reader.GetString(type.Name)
            : Identity(parent) + "+" + reader.GetString(type.Name);
    }

    return (from type in reader.TypeDefinitions
            from handle in reader.GetTypeDefinition(type).GetCustomAttributes()
            let row = reader.GetCustomAttribute(handle)
            where row.Constructor.Kind == HandleKind.MethodDefinition
            let ctor = reader.GetMethodDefinition((MethodDefinitionHandle)row.Constructor)
            let attribute = reader.GetTypeDefinition(ctor.GetDeclaringType())
            where reader.GetString(attribute.Namespace) == "DotKt.Runtime.CompilerServices"
            let name = reader.GetString(attribute.Name)
            where name is "KotlinCompanionInstanceAttribute" or "KotlinDotKtAbiAttribute"
            select (Type: Identity(type), Attribute: name, Blob: Convert.ToHexString(reader.GetBlobBytes(row.Value))))
        .OrderBy(row => row.Type, StringComparer.Ordinal)
        .ThenBy(row => row.Attribute, StringComparer.Ordinal)
        .ToArray();
}

sealed class NativeMaterial : Material, InterfaceMaterial { }
#nullable enable
sealed class ExternalCounter : MaterialCounter
{
    public int count<T>() where T : Material => typeof(T) == typeof(Material) ? 43 : 0;
    public int Visits { get; private set; }
    public void handleCore<T>(T value, Action<T>? implementation) where T : class => Visits++;
    public T mixCore<T>(T value, int increment, Func<T, int, T>? implementation) where T : class
    {
        Visits += increment;
        return value;
    }
}

readonly record struct ValueMaterial(int Value) : InterfaceMaterial;
sealed class ExternalInterfaceCounter : InterfaceCounter
{
    public int count<T>() where T : InterfaceMaterial => typeof(T) == typeof(ValueMaterial) ? 45 : 44;
    public int Echoes { get; private set; }
    public T echo<T>(T value) where T : InterfaceMaterial
    {
        Echoes += typeof(T).IsValueType ? 2 : 1;
        return value;
    }
}
#nullable restore

sealed class ClrRowReader : RowReader {
    public int readRows<T>(Array rows) {
        ((int[])rows.GetValue(0)!)[0]++;
        return rows.Length;
    }
}

sealed class ClrRowHost : RowHost {
    public override int countRows<T>(T[][] rows) => base.countRows<T>(rows) + 41;
}

sealed class ClrVectorCounter : VectorCounter {
    public int count<T>(T[] values) {
        if (typeof(T) == typeof(string) && (Array)values is string[] text) return text.Length;
        if (typeof(T) != typeof(int) || (Array)values is not int[] cells)
            throw new Exception("The flat virtual overload received the wrong element binder or array.");
        cells[0]++;
        return cells.Length;
    }

    public int count<T>(T[][] rows) {
        if (typeof(T) != typeof(int) || (Array)rows is not int[][] cells)
            throw new Exception("The jagged virtual overload received the wrong element binder or array.");
        cells[0][0]++;
        return cells.Length;
    }
}

sealed class ClrEcho : Echo {
    public int Calls { get; private set; }
    public T echo<T>(T value) { Calls++; return value; }
}

sealed class ClrJoined : JoinedEcho {
    public int Calls { get; private set; }
    public T echo<T>(T value) { Calls++; return value; }
}

sealed class ClrReimplementation : OpenEcho, Echo {
    public int Calls { get; private set; }
    T Echo.echo<T>(T value) { Calls++; return value; }
}

sealed class ClrAbstractEcho : AbstractEcho {
    public int Calls { get; private set; }
    public override T echo<T>(T value) { Calls++; return value; }
}

sealed class ClrOpenEcho : OpenEcho {
    public int Calls { get; private set; }
    public override T echo<T>(T value) { Calls++; return base.echo<T>(value); }
}
EOF
build() {
    local stage="$1" project="$2"; shift 2
    if ! dotnet build "$project" -v:n --nologo "$@" > "$ws/$stage.log" 2>&1; then
        tail -60 "$ws/$stage.log" >&2
        return 1
    fi
}

obj="$lib/obj/Debug/net10.0"
impl="$lib/bin/Debug/net10.0/Producer.dll"
ref="$obj/ref/Producer.dll"; refint="$obj/refint/Producer.dll"
# Reuse the opt-out build as a replacement implementation. Keep the original
# declaration but reverse first reads, drop inputs and fold to a CLR constant.
# The replacement also inspects reified evidence ignored by the original body.
cat > "$lib/Defaults.kt" <<'EOF'
package refprobe
import kotlin.reflect.typeOf

inline fun <reified T> collectMaybe(t: T, run: () -> Unit): Any { run(); return "changed" }
companion inline fun <reified T> ExtensionHost.inspectArgument(x: T): String = when {
    typeOf<T>() == typeOf<Int?>() && x == null -> "nullable"
    typeOf<T>() == typeOf<Int>() && x == 42 -> "int"
    else -> "bad"
}
inline fun <reified T, reified U> describe(): String =
    when {
        typeOf<T>() == typeOf<List<String?>?>() && typeOf<U>() == typeOf<Int?>() -> "complete"
        typeOf<T>() == typeOf<String>() && typeOf<U>() == typeOf<Int?>() -> "clr"
        else -> "bad"
    }

fun <T> previous(first: T, @IntroducedAt("1") second: T = first): T = second
fun <T : Material> relay(factory: Builder<Material>): Any = System.Collections.Generic.Queue<T>()
fun <T : InterfaceMaterial> relayInterface(factory: InterfaceBuilder<InterfaceMaterial>): Any = System.Collections.Generic.Queue<T>()
fun <T : Material> countMaterial(): Int = 42
private fun combine(y: Int, x: Int) = x * 100 + y
fun checkDefaults(a: Int, b: Int, c: Int = combine(b, a), d: Int = c, e: Int = 329) {
    check(c == 327 && d == 327 && e == 329)
}
EOF
# These declarations are not used by the frozen clients. Their CLR keys stay
# fixed, but the replacement changes operand roles, removes field storage,
# and declares an independent virtual slot with the original CLR spelling.
cat > "$lib/RoleControls.kt" <<'EOF'
package roleprobe

const val storage: Int = 23
@kotlin.clr.ClrField var added: Int = 23
abstract class Constructible
interface Required<T> { fun value(): T; fun added(): Int }
open class Parent { open fun call() = 1 }
open class Derived : Parent() { @kotlin.clr.ClrName("call") open fun independent() = 2 }

fun String.changeReceiver(): Int = length
fun changeCallback(block: String.() -> Int): String.() -> Int = block
fun stable(value: Int): Int = value + 2
EOF
# The old C# bracket calls must remain linked when the replacement adds
# ordinary private members named Item and get_Item with an indexer's signature.
sed -i '/^open class MemberIndex : MemberRead {$/a\    private val Item = 1\n    private fun get_Item(key: String): Int = key.length * Item\n    private fun get(keys: MutableIterable<String>): Int = keys.count() + 70' "$lib/Api.kt"
sed -i 's/override fun get(key: String): Int = key.length$/override fun get(key: String): Int = get_Item(key)/' "$lib/Api.kt"
# Evolving an ordinary constructor or operator still publishes the earlier
# erased owner frame and CLR indexer. The new short Int getter competes
# with the old one, while for String it is the long getter that is new.
sed -i 's/^class MemberSlot<T>(private var value: T) {$/class MemberSlot<T>(private var value: T, @IntroducedAt("2") extra: Int = 0) {/;
        /^class ExtensionIndex {$/,/^}$/ {
            /^    operator fun get(index: Int): Int = index$/c\    operator fun get(index: Int, @IntroducedAt("2") offset: Int = 0): Int = index + offset\n    @kotlin.clr.ClrName("ReadNewNumber") operator fun get(index: Int): Int = index + 200\n    @kotlin.clr.ClrName("ReadOffsetKey") operator fun get(key: String, @IntroducedAt("2") offset: Int = 0): Int = key.length + offset + 100
        }' "$lib/Api.kt"
grep -Fq 'operator fun get(key: String, @IntroducedAt("2") offset:' "$lib/Api.kt"
# The added public overloads can collide under CLR erasure. Only the
# already-compiled callers are expected to retain their original selection.
# A different number of bounds must not remove the original CLR facade.
sed -i '/^fun readErasedRows(keys: Iterable<String>)/i\fun readErasedRows(keys: MutableIterable<String>): Int = 70 + keys.count()
        /^    constructor(keys: Iterable<String>) { code = 10 + /i\    constructor(keys: MutableIterable<String>) { code = 80 + keys.count() }
        /^fun <T : Left, U> chooseErased(/i\fun <T : ExtraRight, U : Right> chooseErased(value: T, other: U): Int = 84' "$lib/Api.kt"
# A private declaration occupies the wide DNN surface's key, not the Kotlin core's key.
sed -i '/^interface RowReader {$/a\    private fun <U> readRows(rows: System.Array): Int = 0\n    @kotlin.clr.ClrName("readRows") private fun <T> otherRows(rows: System.Array): String = ""' "$lib/Api.kt"
# A private sibling with a different signature must not rename the projected
# virtual entry selected by the old Kotlin client's FixedBuilder call.
sed -i '/^class FixedBuilder : Builder<Material> {$/a\    private fun <A, B, C> buildProjected(): Any = 73' "$lib/Api.kt"
build opt-out "$lib/Producer.ktproj" -p:ProduceReferenceAssembly=false
[[ -f "$impl" && ! -e "$ref" && ! -e "$refint" ]]
cp "$impl" "$ws/replacement.dll"
# Compile the clients with a receiver-dependent inline expansion. The replacement
# has no such demand, but must retain the same TypeDef and callable method.
sed -i 's/InlineSource(accesses)/InlineSource(accesses + ArrayList<T>().size + ArrayList<T \& Any>().size)/' "$lib/Api.kt"
# Only the replacement publishes this new slot. An old subclass inherits
# its implementation and keeps calling the original slot through C<*>.
sed -i '/^    fun added(): Int = 43$/d' "$lib/Api.kt"
# Prepublish the longer signatures and their defaults. Only the short
# projected entries change from authored declarations to version forwarders.
sed -i '/^fun displaced(@IntroducedAt("2")/i\fun displaced(): Int = 3
s/^fun displaced(@IntroducedAt("2") /fun displaced(/
/^class IntroducedProjection</,/^}$/ {
    s/@IntroducedAt("2") //g
    /^    fun ordinary(text:/i\    fun ordinary(text: String): Int = text.length
    /^    @kotlin.clr.ClrName("DedicatedEntry") fun dedicated(text:/i\    @kotlin.clr.ClrName("DedicatedEntry") fun dedicated(text: String): T { mark = text.length; return initial }
    /^    inner class Entry(seed:/a\        constructor(seed: Int) : this(seed, 0)
}' "$lib/Api.kt"
# Compile clients against a direct getter. Changing only the replacement's
# getter to use a nullable constructed type and call an erased helper
# must not change the public owner frame or add a second obligation.
sed -i '/^            val scratch = /,/^            check(read(scratch)/d;
        s/return throughHelper<T>(field)/return field/' "$lib/Api.kt"
# The replacement reads new private storage through its private access path on
# a peer with a different T. The inline default reads the nullable array;
# the invariant values are actually constructed. All initializers must
# run in order, including the post-delegation block, without changing
# the owner frame or changing the value observed at construction.
sed -i '/^    private var storageInitializations = 0$/,/^    fun readPeer(/{ /^    fun readPeer(/!d; };
        s/other::readPrivate.invoke()/other.value/' "$lib/Api.kt"
# The same old client also calls both overloads on the projected receiver.
# Reverse the two inner constructor rows in the original relative to the replacement.
sed -i '/^        constructor(value: Int) { code = value }$/{h;d;};
        /^        constructor(value: String) { code = value.length }$/G' "$lib/Api.kt"
# Reverse the selected base declarations as well as the nested factories.
sed -i '/Comparable<String>> label/{h;d;}; /Comparable<Int>> label/G' "$lib/Api.kt"
# Neither the private initializer nor the new list operation can add a
# component binder to the previously published owner or method.
sed -i '/^    private val privateList = /d;
        /^        check(privateList.isEmpty())$/d;
        /^fun <T> keepQualified(value: T \& Any): Any {$/,/^}$/c\fun <T> keepQualified(value: T \& Any): Any = value' "$lib/Api.kt"
# Only the replacement echo body needs a nullable CLR generic argument.
sed -i '/^fun <T> echo(value: T): T {$/,/^}$/c\fun <T> echo(value: T): T = value' "$lib/Api.kt"
sed -i '/^    private val Item = 1$/d; /^    private fun get_Item(key: String): Int = key.length \* Item$/d; /^    private fun get(keys: MutableIterable<String>): Int = keys.count() + 70$/d; s/override fun get(key: String): Int = get_Item(key)$/override fun get(key: String): Int = key.length/' "$lib/Api.kt"
sed -i 's/^class MemberSlot<T>(private var value: T, @IntroducedAt("2") extra: Int = 0) {$/class MemberSlot<T>(private var value: T) {/;
        /^class ExtensionIndex {$/,/^}$/ {
            s/^    operator fun get(index: Int, @IntroducedAt("2") offset: Int = 0): Int = index + offset$/    operator fun get(index: Int): Int = index/
            /^    @kotlin.clr.ClrName("ReadOffsetKey") operator fun get(key: String,/d
            /^    @kotlin.clr.ClrName("ReadNewNumber") operator fun get(index: Int)/d
        }' "$lib/Api.kt"
if grep -Fq 'operator fun get(key: String, @IntroducedAt("2") offset:' "$lib/Api.kt"; then
    echo 'The original producer still has the competing overload.' >&2
    exit 1
fi
# Compile both callers against the original reference, before the overloads exist.
sed -i '/^fun readErasedRows(keys: MutableIterable<String>)/d;
        /^    constructor(keys: MutableIterable<String>) { code = 80 + /d;
        /^fun <T : ExtraRight, U : Right> chooseErased(/d' "$lib/Api.kt"
sed -i '/^    private fun <U> readRows(rows: System.Array): Int = 0$/d;
        /^    @kotlin.clr.ClrName("readRows") private fun <T> otherRows(/d' "$lib/Api.kt"
sed -i '/^    private fun <A, B, C> buildProjected(): Any = 73$/d' "$lib/Api.kt"
# Let the same C# client distinguish the two wide callback bodies after the swap.
sed -i 's/^    val wideBias = seed + 7$/    val wideBias = seed/' "$lib/Api.kt"
cat > "$lib/Defaults.kt" <<'EOF'
package refprobe

inline fun <reified T> collectMaybe(t: T, run: () -> Unit): Any { run(); return arrayOf<T?>(t, null) }
inline fun <reified T, reified U> describe(): String = "unused"
companion inline fun <reified T> ExtensionHost.inspectArgument(x: T): String = "unused"

fun <T> previous(first: T): T = first
fun <T : Material> relay(factory: Builder<Material>): Any = factory.build<T>()
fun <T : InterfaceMaterial> relayInterface(factory: InterfaceBuilder<InterfaceMaterial>): Any = factory.build<T>()
fun <T : Material> countMaterial(): Int = 42
private fun combine(x: Int, y: Int) = x * 100 + y
fun checkDefaults(a: Int, b: Int, c: Int = combine(a, b), d: Int = a, e: Int = combine(a, b) + 1) {
    check(c == 327 && d == 3 && e == 328)
}
EOF
cat > "$lib/RoleControls.kt" <<'EOF'
package roleprobe

@kotlin.clr.ClrField var storage: Int = 23
const val added: Int = 23
open class Constructible
interface Required<T> { fun value(): T }
open class Parent { open fun call() = 1 }
open class Derived : Parent() { override fun call() = 2 }

fun stable(value: Int): Int = value + 1
fun changeReceiver(value: String): Int = value.length
fun changeCallback(block: (String) -> Int): (String) -> Int = block
EOF
build kotlin "$ws/kotlin/KotlinConsumer.ktproj" \
    -p:CscToolExe=dotkt-csc-must-not-run -p:UseSharedCompilation=false \
    "-p:CustomAfterMicrosoftCommonTargets=$ws/kotlin/RecordCompileReferences.targets" -p:RecordInvocation=compiler
cmp "$ref" "$refint"
if cmp -s "$ref" "$impl"; then
    echo 'The reference and implementation images are identical.' >&2
    exit 1
fi
# The inspector is a build-time tool, not a consumer of the isolated SDK feed.
inspector="${METADATA_INSPECTOR_DLL:-}"
if [[ -z "$inspector" ]]; then
    build metadata-inspector "$fixture/../../roundtrip/metadata-inspector/CompanionMetadataInspector.csproj" \
        --artifacts-path "$ws/inspector-build" -o "$ws/inspector-bin" "-p:RestorePackagesPath=$ws/inspector-packages"
    inspector="$ws/inspector-bin/CompanionMetadataInspector.dll"
fi
inspector="$(realpath "$inspector")"
dotnet msbuild "$fixture/CheckCompatibility.proj" -nologo -t:CheckCompatibility \
    "-p:ProducerReferencesFile=$obj/backend-compile-refs.txt" \
    "-p:ProducerReferenceAssembly=$ref" "-p:ProducerImplementationAssembly=$impl" \
    "-p:ProducerReplacementAssembly=$ws/replacement.dll" \
    "-p:ProducerDifferencesFile=$ws/replacement.xml" 2>&1 | tee "$ws/api-compat.log"
# The same replacement adds a concrete class member and an unimplemented
# interface member. Only the interface and its own projection must fail.
if dotnet "$inspector" --check-api-differences "$ws/replacement.xml" "$impl" "$ws/replacement.dll" \
    >"$ws/differences.log" 2>&1; then
    echo 'The replacement imposed a new obligation on existing interface implementations.' >&2
    exit 1
elif [[ $? != 1 ]]; then
    cat "$ws/differences.log" >&2
    exit 1
fi
grep -Fxq 'Class projection gained a callable entry: M:refprobe.DispatchCollision$star.added' "$ws/differences.log"
diff -u <(printf '%s\n' 'Incompatible API: CP0006 M:roleprobe.Required$star.added' \
    'Incompatible API: CP0006 M:roleprobe.Required`1.added') \
    <(sed -nE '/^Incompatible API:/s/ \[.*$//p' "$ws/differences.log" | LC_ALL=C sort)
dotnet "$inspector" --compare-invocation-plans "$impl" "$ws/replacement.dll" 2>&1 | tee "$ws/invocation-plans.log"

# Independent writers may reorder MethodDefs and change method bodies. Keep a
# positive control in the same comparison: stable moved but has no mismatch.
original_stable="$(dotnet "$inspector" --fixture-method "$impl" roleprobe.RoleControlsKt stable)"
replacement_stable="$(dotnet "$inspector" --fixture-method "$ws/replacement.dll" roleprobe.RoleControlsKt stable)"
if [[ "${original_stable%%:*}" == "${replacement_stable%%:*}" ||
      "${original_stable##*:}" == "${replacement_stable##*:}" ]]; then
    echo 'The independent role control did not move stable to another MethodDef row.' >&2
    exit 1
fi
roles_log="$ws/published-roles.log"
if dotnet "$inspector" --compare-published-roles "$impl" "$ws/replacement.dll" >"$roles_log" 2>&1; then
    echo 'Published role comparison accepted incompatible declarations.' >&2
    exit 1
elif [[ $? != 1 ]]; then
    cat "$roles_log" >&2
    exit 1
fi
# Require only the deliberate contract changes and the existing CLR shim's lack
# of source binder evidence. The unchanged frozen replay proves that shim.
diff -u <(printf '%s\n' 'refprobe.DefaultsKt.dotkt$kotlin$previous' \
    roleprobe.Constructible..ctor roleprobe.Derived.call \
    roleprobe.RoleControlsKt.changeReceiver \
    'roleprobe.RoleControlsKt.dotkt$kotlin$changeCallback' roleprobe.RoleControlsKt.storage) \
    <(sed -E '1d; s/^\[[^]]+\] ([^:]+): .*/\1/' "$roles_log" | LC_ALL=C sort)
if ! grep -Fq 'refprobe.DefaultsKt.dotkt$kotlin$previous: retained CLR entry lacks source binder evidence' "$roles_log" ||
   ! grep -Fq 'roleprobe.Constructible..ctor: lost published rights [Construct]' "$roles_log" ||
   ! grep -Fq 'roleprobe.Derived.call: class slot reuse changed (Reuse -> Independent)' "$roles_log" ||
   ! grep -Fq 'roleprobe.RoleControlsKt.storage: lost published rights [AddressableField, WritableField]' "$roles_log" ||
   ! grep -Eq 'roleprobe\.RoleControlsKt\.changeReceiver: .*slots=Ordinary;.* -> .*slots=ExtensionReceiver;' "$roles_log" ||
   ! grep -Eq 'roleprobe\.RoleControlsKt\.dotkt\$kotlin\$changeCallback: .* -> .*callbacks=.*0:receiver=True,contexts=0,suspend=False.*1:receiver=True,contexts=0,suspend=False' "$roles_log"; then
    cat "$roles_log" >&2
    exit 1
fi

grep -Fxq "$ref" "$ws/kotlin/obj/Debug/net10.0/dotkt-reference-klibs.rsp"
grep -Fxq "$ref" "$ws/kotlin/obj/Debug/net10.0/backend-compile-refs.txt"
consumer_obj="$ws/kotlin/obj/Debug/net10.0"
klib="$consumer_obj/klib/Producer.klib"
before_projection="$(sha256sum "$klib")"
dotnet msbuild "$ws/kotlin/KotlinConsumer.ktproj" -t:RecordFrontendReferences -p:RecordInvocation=editor \
    -p:DesignTimeBuild=true -p:BuildProjectReferences=false \
    "-p:CustomAfterMicrosoftCommonTargets=$ws/kotlin/RecordCompileReferences.targets" >"$ws/editor-classpath.log" 2>&1
cmp "$consumer_obj/frontend-references-compiler.txt" "$consumer_obj/frontend-references-editor.txt"
grep -Fxq "$klib|$ref" "$consumer_obj/frontend-references-editor.txt"
[[ "$(sha256sum "$klib")" == "$before_projection" ]]
exe="$ws/kotlin/bin/Debug/net10.0/KotlinConsumer.dll"
exe_ref="$consumer_obj/ref/KotlinConsumer.dll"
dotnet "$exe" | tee "$ws/kotlin-original.log"
grep -Fxq 'live:42' "$ws/kotlin-original.log"
grep -Fxq 'introduced:3/3/3/3' "$ws/kotlin-original.log"
grep -Fxq 'witness:unused' "$ws/kotlin-original.log"
grep -Fxq 'extension:unused' "$ws/kotlin-original.log"

# Compile against both reference images, without rebuilding the already validated Kotlin projects.
build csharp "$ws/csharp/Consumer.csproj" -p:UseSharedCompilation=false -p:BuildProjectReferences=false -p:WarningsAsErrors=nullable
grep -F '/reference:' "$ws/csharp.log" | grep -F "$ref" >/dev/null
grep -F '/reference:' "$ws/csharp.log" | grep -F "$exe_ref" >/dev/null
cmp "$exe" "$ws/csharp/bin/Debug/net10.0/KotlinConsumer.dll"
dotnet "$ws/csharp/bin/Debug/net10.0/Consumer.dll" "$ref" "$impl" "$exe" "$exe_ref"
for consumer in kotlin csharp; do cmp "$impl" "$ws/$consumer/bin/Debug/net10.0/Producer.dll"; done

state() { stat -c '%y' "$impl" "$ref" "$refint" "$obj/dotkt-backend.stamp"; }
before="$(state)"
build no-op "$lib/Producer.ktproj"
[[ "$before" == "$(state)" ]]
mv "$refint" "$ws/deleted-refint.dll"
build recover "$lib/Producer.ktproj"
cmp "$ref" "$refint"
mv "$refint" "$ws/replaced-refint.dll"
cp "$impl" "$refint"
build replaced-reference "$lib/Producer.ktproj"
cmp "$ref" "$refint"
dotnet "$ws/csharp/bin/Debug/net10.0/Consumer.dll" "$ref" "$impl" "$exe" "$exe_ref"
# Keep the consumer compiled against the reference image byte-for-byte.
cp "$ws/replacement.dll" "$ws/kotlin/bin/Debug/net10.0/Producer.dll"
dotnet "$exe" | tee "$ws/kotlin-replacement.log"
grep -Fxq 'live:changed' "$ws/kotlin-replacement.log"
grep -Fxq 'introduced:13/23/33/42' "$ws/kotlin-replacement.log"
grep -Fxq 'witness:complete' "$ws/kotlin-replacement.log"
grep -Fxq 'extension:nullable' "$ws/kotlin-replacement.log"
cp "$ws/replacement.dll" "$ws/csharp/bin/Debug/net10.0/Producer.dll"
dotnet "$ws/csharp/bin/Debug/net10.0/Consumer.dll"
dotnet clean "$lib/Producer.ktproj" --nologo > "$ws/clean.log" 2>&1
[[ ! -e "$ref" && ! -e "$refint" ]]
