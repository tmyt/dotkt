// Array battery — factory/index/iterate, collection ops, arrayOfNulls value-type nullability, slice/take/copyOfRange,
// plus/plusElement reified-element preservation, primitive-array-receiver stdlib extensions, overlap-safe copyInto,
// fill range validation, `.indices`/`.lastIndex` (value + reference element), unsigned specialized arrays, and the
// nested nullable-type-var array erasure. Migrates the array family of cases/il-* onto the in-process NUnit suite.
// Each old case's `main` + stdout-golden diff becomes one @TestAttribute method whose per-value assertEquals/assertNull
// is strictly stronger (typed) than the old text diff. Every value the old il_check asserted is preserved 1:1 (see the
// `// <expected>` comments); an array-print golden (`[a, b, c]`) becomes an assertEquals on the exact toString(), and a
// thrown-exception scenario becomes a try/catch sentinel (the catch clause pins the EXACT exception type).
//
// EXCLUDED (array-shaped but kept in the bash lane): il-arraydeque/il-arrslice-adjacent interop cases stay bash.
// The former il-copyofnull / il-boxgen nullable-generic findings are covered in this NUnit battery now that the
// compiler-defect ILVerify baseline is empty (#322).
//
// Coverage preserved (old case -> method):
//   il-arr            -> arr_basic                     intArrayOf factory, get/set, .size, indexed + for-in iteration
//   il-arrops         -> arrops_collectionOps          firstOrNull/map/filter/sum/count over Array + value-type first/lastOrNull
//   il-arrnull        -> arrnull_arrayOfNulls          #113 arrayOfNulls<T>(n) -> Nullable<T>[] + copyOf() round-trip (Int/Long/Double/Char/String)
//   il-arrslice       -> arrslice_sliceTakeCopyRange   #117 Array<value>.slice/take/takeLast/copyOfRange runtime-element-preserving
//   il-arrplus        -> arrplus_plusElement           #120 Array<value>.plus/plusElement reified body-local element
//   il-intarraytolist -> intarraytolist_primitiveArrayExt  #153 primitive-array-receiver stdlib ext (toList/copyOf/copyInto/contentToString), signed vs unsigned key
//   il-copyintoverlap -> copyintoverlap_overlapSafe    #97 copyInto overlap-safe (memmove) + ArrayDeque middle-insert victim
//   il-fillrange      -> fillrange_rangeValidation     #145 array fill range validation (IAE inverted, IOOBE out-of-bounds)
//   il-indices        -> indices_forInRange            for-in over a non-literal IntRange from .indices (Collection + CharSequence)
//   il-indicesv       -> indicesv_valueElementIndices  #30 value-element .indices/.lastIndex covariance-safe (Int/Double + reference)
//   il-ubytearr       -> ubytearr_unsignedArray        #53 UByteArray -> native Byte[]; to(U)ByteArray reinterpret
//   il-genarrlam      -> genarrlam_nullableTvArray     #142/#4 Array(size){ mk<T?>(null) } in a generic class; nested Nullable(Tv) erasure read-back
//
// Reified collection copies are also exercised at value and reference element instantiations.
//
// Top-level names are unique within this single battery assembly (one project = one namespace) and `Arr`-prefixed
// to avoid clashing with sibling batteries and stdlib names.
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals
import NUnit.Framework.Legacy.ClassicAssert.IsNull as assertNull

private class ArrNullableFactory<T>(val create: () -> Array<T?>)

private class ArrReferenceInputs(private val chars: CharArray) {
    var trace = ""
        private set

    fun receiver(): CharArray { trace += "r"; return chars }
    fun index(): Int { trace += "i"; return 1 }
    fun value(): Char { trace += "v"; return 'c' }
}

private class ArrCustomIndex {
    operator fun get(index: Int) = index + 40
}

private operator fun CharArray.get(index: String): Char = this[index.length]

@OptIn(ExperimentalUnsignedTypes::class)
private fun <A : UByteArray?> arrReadBound(array: A): UByte = array!![0]

private fun <A : IntArray?> arrBindRead(array: A): (Int) -> Int = array!!::get

private interface ArrBoundedNode
private class ArrBoundedItem : ArrBoundedNode
private class ArrGenericBounded<T>(val item: T) : ArrBoundedNode
private interface ArrOtherBound
private class ArrIntersectionItem : ArrBoundedNode, ArrOtherBound
private class ArrComparableItem : ArrBoundedNode, Comparable<ArrComparableItem> {
    override fun compareTo(other: ArrComparableItem) = 0
}
private open class ArrGenericNode<U>

@Suppress("UNCHECKED_CAST")
private fun <U, T : ArrGenericNode<U>> arrCheckConstructedBound() {
    val raw = arrayOfNulls<ArrGenericNode<Any?>>(1)
    val storage = raw as Array<T?>
    check(storage === raw && storage[0] == null)
    check(arrayOf("wrong") as Any as? Array<T> == null)
}

@Suppress("UNCHECKED_CAST")
private fun <T> arrCheckConstructedElement() {
    val raw = arrayOfNulls<List<Any?>>(1)
    val storage = raw as Array<List<T>?>
    check(storage === raw && storage[0] == null)
    check(arrayOf("wrong") as Any as? Array<List<T>> == null)
}

@Suppress("UNCHECKED_CAST")
private fun <T : ArrBoundedNode> arrCheckGenericCasts(item: T) {
    val good: Any = arrayOf<ArrBoundedNode>(item)
    val bad: Any = arrayOf("wrong")
    val none: Any? = null
    check((good as Array<T>) === good)
    check((good as? Array<T>) === good)
    check(bad as? Array<T> == null)
    check(none as? Array<T> == null && none as Array<T>? == null)
    var rejected = false
    try { bad as Array<T> } catch (e: System.InvalidCastException) { rejected = true }
    check(rejected)
    rejected = false
    try { none as Array<T> } catch (e: NullPointerException) { rejected = true }
    check(rejected)
    val nested: Any = arrayOf(arrayOf<ArrBoundedNode>(item))
    check((nested as Array<Array<T>>) === nested)
    check(arrayOf(arrayOf("wrong")) as Any as? Array<Array<T>> == null)
}

@Suppress("UNCHECKED_CAST")
private fun <T> arrCheckIntersection(item: T) where T : ArrBoundedNode, T : ArrOtherBound {
    val values: Any = arrayOf<ArrBoundedNode>(item)
    check((values as Array<T>) === values)
}

@Suppress("UNCHECKED_CAST")
private fun <T> arrReversedBounds(value: Any): Boolean where T : Comparable<T>, T : ArrBoundedNode? =
    value as? Array<T?> != null

@Suppress("UNCHECKED_CAST")
private fun <T> arrCheckComparableBound(item: T) where T : ArrBoundedNode, T : Comparable<T> {
    val values = arrayOfNulls<ArrBoundedNode>(1) as Array<T?>
    values[0] = item
    check(values[0] === item)
    check(arrayOf("wrong") as Any as? Array<T> == null)
}

@Suppress("UNCHECKED_CAST")
private fun <T : ArrBoundedNode, U : T> arrCheckTransitive(item: U) {
    val values: Any = arrayOf<ArrBoundedNode>(item)
    check((values as Array<U>) === values)
    check(arrayOf("wrong") as Any as? Array<U> == null)
}

@Suppress("UNCHECKED_CAST")
private fun <T> arrRejectMatrix(): Boolean {
    val values: Any = System.Array.CreateInstance(System.Type.GetType("System.String")!!, 1, 1)
    return values as? Array<T> == null
}

@Suppress("UNCHECKED_CAST")
private inline fun <reified T> arrReifiedSafeCast(value: Any): Array<T>? = value as? Array<T>
private inline fun <reified T> arrCastTarget(value: Any): T? = value as? T

private var arrStoreOrder = ""

private fun <T> arrVararg(vararg values: T): Any = values

@Suppress("UNCHECKED_CAST")
internal fun <T> arrVectorAndList(value: Any): Array<Any> {
    val item = value as T
    return arrayOf(arrVararg<T>(item), ArrayList<T>().also { it.add(item) })
}
private class BoundStore<K, V, B : MutableMap<K, V>> {
    fun put(builder: B, key: K, value: V) { builder[key] = value }
    fun get(builder: B, key: K): V? = builder[key]
}

private fun <T> arrOrderedStore(values: Array<T>, value: T) {
    (run { arrStoreOrder += "a"; values })[run { arrStoreOrder += "i"; 0 }] = run { arrStoreOrder += "v"; value }
}

@Suppress("UNCHECKED_CAST")
private fun <T> arrWrongComponentStore(value: T) {
    val values = arrayOf(1.0) as Array<T>
    values[0] = value
}

@Suppress("UNCHECKED_CAST")
private fun <T : ArrBoundedNode> arrResizeBoundedStorage(item: T) {
    var values = arrayOfNulls<ArrBoundedNode>(4) as Array<T?>
    val alias = values
    values[0] = item
    check(alias === values && alias[0] === item)
    values.fill(item, 1, 3)
    check(alias[1] === item && alias[2] === item && alias[3] == null)
    values.fill(null)
    check(alias.all { it == null })
    values[0] = item
    values = values.copyOf(8)
    check(values.size == 8 && values[0] === item && values[7] == null)
    check(alias.size == 4 && alias[0] === item)
}

private inline fun <reified T> arrNullableFactory(size: Int): ArrNullableFactory<T> =
    ArrNullableFactory { arrayOfNulls<T>(size) }

private inline fun <reified T> arrNullableLambda(size: Int): () -> Array<T?> =
    { arrayOfNulls<T>(size) }

private inline fun <reified T> arrForwardNullableLambda(size: Int): () -> Array<T?> =
    arrNullableLambda<T>(size)

private fun <T> arrInsertIntoGenericDeque(values: ArrayDeque<T>, value: T) {
    values.add(0, value)
}

// ---- #86 D2 : the OPEN forms of `Array<T?>` / `Array<T>`, exercised at a VALUE instantiation ---------------------
// `Array<T?>` is the erased slot itself; `Array<T>` at `T = Int?` is the same physical array reached through a BARE
// type parameter, which is what forces the instantiation to name the element's one representation.
fun <T> arrPresentCount(xs: Array<T?>): Int {
    var n = 0
    for (x in xs) if (x != null) n = n + 1
    return n
}

fun <T> arrLengthOf(xs: Array<T>): Int = xs.size

inline fun <reified T> arrBuild(size: Int, noinline init: (Int) -> T): Array<T> = Array(size) { init(it) }
inline fun <reified T> arrBuildNullable(size: Int, noinline init: (Int) -> T?): Array<T?> =
    Array(size) { init(it) }

// #86 D2 — ONE type variable at two positions, the array one LAST. What flows into `xs` forces the callee to be
// instantiated at `object`; `x` is a plain `T` slot of that same variable, and it is reconciled against whatever the
// instantiation settles on. Deriving positions in argument order made the answer depend on that order — `x` was
// converted and its descriptor rewritten before `xs` moved `T` — so the pair is pinned in both orders here.
fun <T> arrPairFirst(x: T, xs: Array<T>): Int = xs.size
fun <T> arrPairLast(xs: Array<T>, x: T): Int = xs.size

// ---- il-genarrlam : Array(size){ mk<T?>(null) } inside a generic class (nested Nullable(Tv) erasure) ------------
class ArrRef<X>(val v: X)
fun <X> arrMk(x: X): ArrRef<X> = ArrRef(x)
class ArrBox<T>(size: Int) {
    val a: Array<ArrRef<T?>> = Array(size) { arrMk<T?>(null) }
    fun count(): Int = a.size
    fun elem(i: Int): ArrRef<T?> = a[i]
}

// The open declaration is physically System.Array while a String instantiation remains a real string[] at runtime. The
// constructor argument and result projection are the two halves of one invariant: preserve a concrete reference
// construction through the covariant open slot, then check-project it at the concrete read boundary.
class ArrNullableRefHolder<T>(val values: Array<T?>) {
    fun all(): Array<T?> = values
}

enum class ArraySeason { SPRING, SUMMER, AUTUMN }
fun <T : Enum<T>> arrayEnumName(value: T): String = value.name

class ArrayTests {
    @TestAttribute
    fun genericOwnerRetainsConstructedMapBound() {
        val store = BoundStore<Int, String, MutableMap<Int, String>>()
        val map = mutableMapOf<Int, String>()
        store.put(map, 42, "value")
        check(store.get(map, 42) == "value")
    }

    @TestAttribute
    fun genericArrayCastsPreserveBoundsShapeAndReifiedChecks() {
        arrCheckGenericCasts(ArrBoundedItem())
        arrCheckIntersection(ArrIntersectionItem())
        arrCheckComparableBound(ArrComparableItem())
        check(arrReversedBounds<ArrComparableItem>(arrayOf("text")))
        arrCheckTransitive<ArrBoundedNode, ArrBoundedItem>(ArrBoundedItem())
        check(arrRejectMatrix<String>())
        check(arrReifiedSafeCast<String>(arrayOf("ok")) != null)
        check(arrReifiedSafeCast<String>(arrayOf(1)) == null)

        val seasons: Any = ArraySeason.values()
        check(seasons !is IntArray && seasons as? IntArray == null)
        check(seasons is Array<*> && seasons.contentToString() == "[SPRING, SUMMER, AUTUMN]")
        check(arrCastTarget<IntArray>(seasons) == null)
        check(arrReifiedSafeCast<Int>(seasons) == null)
        check(arrCastTarget<Array<IntArray>>(arrayOf(ArraySeason.values())) == null)
        val ints = intArrayOf(1)
        check(arrCastTarget<IntArray>(ints) === ints)
        check(arrReifiedSafeCast<ArraySeason>(ints) == null)
        check(arrReifiedSafeCast<ArraySeason>(seasons) === seasons)
        try {
            seasons as IntArray
            error("enum array cast as IntArray")
        } catch (_: ClassCastException) {}
        @Suppress("UNCHECKED_CAST")
        fun <T : ArrBoundedNode> accepts(input: Any): Boolean = input as? Array<T> != null
        // Both vectors use a Kotlin classifier face. Only the first declaration implements the bound.
        check(accepts<ArrBoundedItem>(arrayOf(ArrGenericBounded(1))))
        check(!accepts<ArrBoundedItem>(arrayOf(ArrGenericNode<Int>())))
    }

    @TestAttribute
    fun genericArrayCastsEraseConstructedKotlinComponents() {
        arrCheckConstructedBound<String, ArrGenericNode<String>>()
        arrCheckConstructedElement<String>()

        val first = ArrGenericBounded(42)
        val mixed = arrVectorAndList<ArrGenericBounded<Int>>(first)
        @Suppress("UNCHECKED_CAST")
        val array = mixed[0] as Array<ArrGenericBounded<Int>>
        @Suppress("UNCHECKED_CAST")
        val list = mixed[1] as ArrayList<ArrGenericBounded<Int>>
        check(array[0] === first && list[0] === first)
        val other = ArrGenericBounded("text")
        @Suppress("UNCHECKED_CAST")
        val unchecked = other as ArrGenericBounded<Int>
        array[0] = unchecked
        list.add(unchecked)
        check(array[0] === other && list[1] === other)
    }

    @TestAttribute
    fun genericArrayStoresKeepComponentChecksAndEvaluationOrder() {
        var rejected = false
        try { arrWrongComponentStore(1) } catch (e: Exception) { rejected = true }
        check(rejected)
        arrStoreOrder = ""
        val ints = arrayOf(1)
        arrOrderedStore(ints, 2)
        check(ints[0] == 2 && arrStoreOrder == "aiv")
        val nullable = arrayOfNulls<Int>(1)
        arrOrderedStore(nullable, 3)
        check(nullable[0] == 3)
        arrOrderedStore(nullable, null)
        check(nullable[0] == null)
    }

    @TestAttribute
    fun genericArrayConstructorUsesReifiedElement() {
        val stringBuilder: (Int, (Int) -> String) -> Array<String> = ::arrBuild
        var stringCalls = 0
        val strings = stringBuilder(3) {
            stringCalls = stringCalls + 1
            "s$it"
        }
        assertEquals(3, stringCalls)
        assertEquals("[s0, s1, s2]", strings.toList().toString())

        val intBuilder: (Int, (Int) -> Int) -> Array<Int> = ::arrBuild
        var intCalls = 0
        val ints = intBuilder(4) {
            intCalls = intCalls + 1
            it * 2
        }
        assertEquals(4, intCalls)
        assertEquals("[0, 2, 4, 6]", ints.toList().toString())

        val nullableIntBuilder: (Int, (Int) -> Int?) -> Array<Int?> = ::arrBuildNullable
        var nullableIntCalls = 0
        val nullableInts = nullableIntBuilder(3) {
            nullableIntCalls = nullableIntCalls + 1
            if (it == 1) null else it * 10
        }
        assertEquals(3, nullableIntCalls)
        assertEquals("[0, null, 20]", nullableInts.toList().toString())
    }

    @TestAttribute
    fun storedFunctionArrayInitializer() {
        val init: (Int) -> Int = { it * 3 }
        assertEquals("[0, 3, 6, 9]", IntArray(4, init).toList().toString())
        val factory: () -> (Int) -> Int = { init }
        assertEquals(6, Array(3, factory())[2])
        val zeroed: (Int) -> IntArray = ::IntArray
        val sameZeroed: (Int) -> IntArray = ::IntArray
        val initialized: (Int, (Int) -> Int) -> IntArray = ::IntArray
        check(zeroed(3).toList() == listOf(0, 0, 0))
        check(initialized(4, init)[3] == 9)
        check(mutableListOf(zeroed).remove(sameZeroed))
    }

    @TestAttribute
    fun boxedGenericValues() {
        val values = mutableMapOf<Int, Int>()
        assertEquals(42, values.getOrPut(5) { 42 })
        assertEquals(1, values.size)
        assertEquals(42, values[5])
        assertEquals(42, values.getOrPut(5) { 99 })
        assertEquals(10, mapOf(1 to 10, 2 to 20).getOrElse(1) { -1 })
        assertEquals(-1, mapOf(1 to 10).getOrElse(9) { -1 })
        assertEquals("[1, 2, 3]", listOf(3, 1, 2).sorted().toString())
        assertEquals("[1, 2, 3]", listOf(3, 1, 2).sortedWith(compareBy { it }).toString())
        assertEquals("[3, 2, 1]", listOf(3, 1, 2).sortedByDescending { it }.toString())
        val pairs = listOf(3 to "c", 1 to "a", 2 to "b")
        assertEquals("[a, b, c]", pairs.sortedWith(compareBy { it.first }).map { it.second }.toString())
        assertEquals("[1, null, 3]", arrayOf(1, null, 3).toList().toString())
        assertEquals("SUMMER", arrayEnumName(ArraySeason.SUMMER))
    }

    @TestAttribute
    fun copyOfGrowsWithNullTail() {
        val ints = arrayOf(1, 2, 3)
        val grown = ints.copyOf(5)
        assertEquals(1, grown[0])
        assertNull(grown[4])
        var sum = 0
        for (i in 0 until 3) sum += grown[i]!!
        assertEquals(6, sum)
        assertEquals("[x, y, null]", arrayOf("x", "y").copyOf(3).toList().toString())   // reference element
    }

    @TestAttribute
    fun openNullableReferenceArrayReturnKeepsRuntimeElementType() {
        val holder = ArrNullableRefHolder<String>(arrayOf<String?>("a", null))
        val values: Array<String?> = holder.all()
        assertEquals(2, values.size)
        assertEquals("a", values[0])
        assertNull(values[1])
        assertEquals("[a, null]", holder.all().toList().toString())
    }

    // Kept separate from the reference-element method because the value half takes the canonical object[] route:
    // `copyOf` returns object[], `toList()` instantiates at object, and List<Int?> has the same List<object> physical
    // representation. The split keeps each representation rule independently visible even though neither is XFAIL.
    @TestAttribute
    fun copyOfGrowsWithNullTailAtValueElements() {
        val ints = arrayOf(1, 2, 3)
        assertEquals("[1, 2, 3, null, null]", ints.copyOf(5).toList().toString())
        assertEquals("[1, 2]", ints.copyOf(2).toList().toString())
        assertEquals("[1, 2, 3]", ints.copyOf(3).toList().toString())
        assertEquals("[1, 2, null]", arrayOf(1L, 2L).copyOf(3).toList().toString())
        assertEquals("[2.5, 3.5, null]", arrayOf(2.5, 3.5).copyOf(3).toList().toString())
        assertEquals("[a, b, null]", arrayOf('a', 'b').copyOf(3).toList().toString())
        val nullable = arrayOfNulls<Int>(2)
        nullable[0] = 7
        assertEquals("[7, null, null]", nullable.copyOf(3).toList().toString())
    }

    @TestAttribute
    fun basic() {
        val a = intArrayOf(10, 20, 30)
        assertEquals(10, a[0])        // 10
        assertEquals(30, a[2])        // 30
        a[1] = 99
        assertEquals(99, a[1])        // 99
        assertEquals(3, a.size)       // 3
        var sum = 0
        var i = 0
        while (i < a.size) { sum = sum + a[i]; i = i + 1 }
        assertEquals(139, sum)        // 139
        var fsum = 0
        for (x in a) fsum = fsum + x
        assertEquals(139, fsum)       // 139
    }

    @TestAttribute
    @OptIn(ExperimentalUnsignedTypes::class)
    fun arrayOperatorReferencesReadAndWriteTheirSelectedReceiver() {
        val chars = charArrayOf('a', 'b')
        val inputs = ArrReferenceInputs(chars)
        val read: (CharArray, Int) -> Char = CharArray::get
        val write: (CharArray, Int, Char) -> Unit = CharArray::set
        assertEquals(chars[1], read(chars, 1))

        val boundRead: (Int) -> Char = inputs.receiver()::get
        val boundWrite: (Int, Char) -> Unit = inputs.receiver()::set
        assertEquals("rr", inputs.trace)
        boundWrite(inputs.index(), inputs.value())
        assertEquals('c', boundRead(1))
        assertEquals("rriv", inputs.trace)
        chars[1] = 'b'
        write(inputs.receiver(), inputs.index(), inputs.value())
        assertEquals("rrivriv", inputs.trace)
        assertEquals('c', chars[1])

        val words = arrayOf("old")
        val wordRead: (Array<String>, Int) -> String = Array<String>::get
        val wordWrite: (Array<String>, Int, String) -> Unit = Array<String>::set
        val boundWordRead: (Int) -> String = words::get
        val boundWordWrite: (Int, String) -> Unit = words::set
        wordWrite(words, 0, "new")
        assertEquals("new", boundWordRead(0))
        boundWordWrite(0, "final")
        assertEquals("final", wordRead(words, 0))

        val bytes = ubyteArrayOf(200u)
        val byteRead: (UByteArray, Int) -> UByte = UByteArray::get
        val byteWrite: (Int, UByte) -> Unit = bytes::set
        assertEquals(200, byteRead(bytes, 0).toInt())
        byteWrite(0, 250u)
        assertEquals(250, bytes[0].toInt())
        assertEquals(250, arrReadBound(bytes).toInt())
        assertEquals(73, arrBindRead(intArrayOf(73))(0))

        val custom: (ArrCustomIndex, Int) -> Int = ArrCustomIndex::get
        val extension: (CharArray, String) -> Char = CharArray::get
        assertEquals(42, custom(ArrCustomIndex(), 2))
        assertEquals(chars["x"], extension(chars, "x"))
    }

    @TestAttribute
    fun collectionOps() {
        val xs = arrayOf(3, 1, 4, 1, 5)
        assertEquals(3, xs.firstOrNull() ?: -1)                                       // 3
        assertEquals("6,8,10", xs.map { it * 2 }.filter { it > 4 }.joinToString(","))  // 6,8,10
        assertEquals(14, xs.sum())                                                    // 14
        assertEquals(2, xs.count { it == 1 })                                         // 2
        assertEquals(-1, (arrayOf<Int>()).firstOrNull() ?: -1)                        // -1
        val v = listOf(10, 20, 30)
        assertEquals(10, v.firstOrNull() ?: -1)                                       // 10 (value-type firstOrNull)
        assertEquals(30, v.lastOrNull() ?: -1)                                        // 30
    }

    @TestAttribute
    fun reifiedNullableArrayFactoriesPreserveTheirElementFrame() {
        val strings = arrNullableFactory<String>(2).create()
        assertEquals(2, strings.size)
        assertNull(strings[1])
        strings[0] = "item"
        assertEquals("item", strings[0])

        val integers = arrForwardNullableLambda<Int>(3)()
        assertEquals(3, integers.size)
        assertNull(integers[2])
        integers[0] = 17
        assertEquals(17, integers[0])

        val nullableIntegers = arrNullableLambda<Int?>(2)()
        assertNull(nullableIntegers[0])
        nullableIntegers[1] = 23
        assertEquals(23, nullableIntegers[1])
    }

    @TestAttribute
    fun arrayOfNulls() {
        val a = arrayOfNulls<Int>(3)
        a[0] = 5
        assertEquals(5, a[0])                              // 5
        assertNull(a[1])                                   // null
        assertEquals(3, a.size)                            // 3
        val c = a.copyOf()                                 // copyOf() -> Nullable<int>[] round-trip
        c[1] = 7
        assertEquals(5, c[0])                              // 5
        assertEquals(7, c[1])                              // 7
        assertNull(a[1])                                   // null (copy independent)
        assertEquals("[5, null, null]", a.toList().toString())  // [5, null, null]
        val la = arrayOfNulls<Long>(2)
        la[0] = 100L
        assertEquals(100L, la[0])                          // 100
        assertNull(la[1])                                  // null
        val da = arrayOfNulls<Double>(2)
        da[1] = 2.5
        assertNull(da[0])                                  // null
        assertEquals(2.5, da[1])                           // 2.5
        val ca = arrayOfNulls<Char>(2)
        ca[0] = 'x'
        assertEquals('x', ca[0])                           // x
        assertNull(ca[1])                                  // null
        val sa = arrayOfNulls<String>(2)
        sa[0] = "hi"
        assertEquals("hi", sa[0])                          // hi
        assertNull(sa[1])                                  // null
    }

    @TestAttribute
    fun sliceTakeCopyRange() {
        val a = arrayOf(10, 20, 30, 40, 50)
        assertEquals("[20, 30, 40]", a.slice(1..3).toString())  // [20, 30, 40]
        assertEquals("[10, 20]", a.take(2).toString())          // [10, 20]
        assertEquals("[40, 50]", a.takeLast(2).toString())      // [40, 50]
        val r = a.copyOfRange(1, 4)
        assertEquals(3, r.size)                                 // 3
        assertEquals(20, r[0])                                  // 20
        assertEquals(90, r.sum())                               // 90 (real int[] arithmetic)
        val la = arrayOf(1L, 2L, 3L, 4L)
        assertEquals("[1, 2]", la.take(2).toString())           // [1, 2]
        val da = arrayOf(1.5, 2.5, 3.5)
        assertEquals("[2.5, 3.5]", da.takeLast(2).toString())   // [2.5, 3.5]
        val ca = arrayOf('a', 'b', 'c', 'd')
        assertEquals("[b, c]", ca.slice(1..2).toString())       // [b, c]
        val s = arrayOf("a", "b", "c", "d")
        assertEquals("[b, c]", s.slice(1..2).toString())        // [b, c]
        assertEquals("[a, b]", s.take(2).toString())            // [a, b]
        assertEquals("[c, d]", s.takeLast(2).toString())        // [c, d]
    }

    @TestAttribute
    fun plusElement() {
        val a = arrayOf(1, 2, 3)
        assertEquals("[1, 2, 3, 4]", a.plus(4).toList().toString())          // [1, 2, 3, 4]
        assertEquals("[1, 2, 3, 5]", a.plusElement(5).toList().toString())   // [1, 2, 3, 5]
        assertEquals(6, a.sum())                                             // 6 (receiver untouched)
        val la = arrayOf(1L, 2L, 3L)
        assertEquals("[1, 2, 3, 4]", la.plus(4L).toList().toString())        // [1, 2, 3, 4]
        val da = arrayOf(1.5, 2.5)
        assertEquals("[1.5, 2.5, 3.5]", da.plusElement(3.5).toList().toString())  // [1.5, 2.5, 3.5]
        val ca = arrayOf('a', 'b')
        assertEquals("[a, b, c]", ca.plus('c').toList().toString())          // [a, b, c]
        val s = arrayOf("a", "b")
        assertEquals("[a, b, c]", s.plus("c").toList().toString())           // [a, b, c]
        assertEquals("[a, b, d]", s.plusElement("d").toList().toString())    // [a, b, d]
    }

    // #86 D2 — `Array<X?>` is `object[]` whenever X may be a value type, so the THREE representations that used to
    // coexist for one Kotlin type constructor are one. Every chain below was served by a representation that no
    // longer exists — the `arrayOfNulls<T>(n) … as Array<T>` reify-back that kept a bare `!T[]`, and the concrete
    // `Nullable<int32>[]` — so each is a value-instantiation guard that the single representation carries them all.
    // The reference instantiation is asserted beside every one: `Array<String?>` keeps its `string[]`, which is the
    // half of D2 that did NOT move, and it is what makes the value axis the subject rather than the array API.
    @TestAttribute
    fun nullableValueArrayIsUniform() {
        // The array FACTORIES: an explicitly nullable element, and the inferred one.
        val explicit = arrayOfNulls<Int>(3)
        explicit[0] = 4
        explicit[2] = 8
        assertEquals(3, explicit.size)                                       // 3
        assertEquals(4, explicit[0])                                         // 4
        assertNull(explicit[1])                                              // null
        assertEquals(8, explicit[2])                                         // 8
        val inferred = arrayOf(1, null, 3)
        assertEquals(1, inferred[0])                                         // 1
        assertNull(inferred[1])                                              // null
        val literal: Array<Int?> = arrayOf(5, null)
        assertEquals(5, literal[0])                                          // 5
        assertNull(literal[1])                                               // null
        val sized = Array<Int?>(2) { if (it == 0) 7 else null }
        assertEquals(7, sized[0])                                            // 7
        assertNull(sized[1])                                                 // null
        val bools = arrayOfNulls<Boolean>(2)
        bools[1] = true
        assertNull(bools[0])                                                 // null
        assertEquals(true, bools[1])                                         // True

        // ITERATION over one: the ldelem token and the loop variable are the same erased element.
        var sum = 0
        var nulls = 0
        for (x in explicit) if (x != null) sum = sum + x else nulls = nulls + 1
        assertEquals(12, sum)                                                // 12
        assertEquals(1, nulls)                                               // 1

        // The same array through a generic `Array<T?>` parameter — the OPEN form of the very same slot.
        assertEquals(2, arrPresentCount(explicit))                           // 2
        assertEquals(1, arrPresentCount(arrayOf("a", null)))                 // 1  (reference control)

        // A concrete `Array<Int?>` through a generic `Array<T>` parameter: T binds to `Int?`, whose array is the
        // `object[]` the caller holds, so the callee has to be instantiated at the type that names it.
        assertEquals(3, arrLengthOf(explicit))                               // 3
        assertEquals(2, arrLengthOf(arrayOf("a", null)))                     // 2  (reference control)

        // ONE type variable bound at a scalar AND an array position, in both argument orders: the instantiation the
        // array forces has to be the one the scalar is reconciled against, whichever is seen first.
        val v: Int? = 5
        assertEquals(3, arrPairFirst(v, explicit))                           // 3
        assertEquals(3, arrPairLast(explicit, v))                            // 3
        assertEquals(2, arrPairFirst("a", arrayOf("x", null)))               // 2  (reference control)

        // The REFERENCE instantiation keeps its typed array end to end.
        val refs = arrayOfNulls<String>(2)
        refs[0] = "hi"
        assertEquals("hi", refs[0])                                          // hi
        assertNull(refs[1])                                                  // null
        assertEquals("[hi, null]", refs.toList().toString())                 // [hi, null]
    }

    // Factories and append overloads must preserve Kotlin element values, including typed reads and sums.
    @TestAttribute
    fun typedArrayFactoriesAtValueElements() {
        assertEquals(0, emptyArray<Int>().size)                              // 0
        assertEquals(0, emptyArray<String>().size)                           // 0  (reference control)
        val grown = arrayOf(1, 2, 3).plus(4)
        assertEquals(4, grown.size)                                          // 4
        assertEquals(4, grown[3])                                            // 4
        assertEquals(10, grown.sum())                                        // 10 (typed Int reads)
        assertEquals("[1, 2, 3, 9]", arrayOf(1, 2, 3).plusElement(9).toList().toString())   // [1, 2, 3, 9]
        assertEquals("[1, 2, 3, 4]", arrayOf(1, 2).plus(arrayOf(3, 4)).toList().toString()) // [1, 2, 3, 4]
        assertEquals("[1, 2, 3, 4]", arrayOf(1, 2).plus(listOf(3, 4)).toList().toString())  // [1, 2, 3, 4]
        assertEquals("[a, b, c]", arrayOf("a", "b").plus("c").toList().toString())          // [a, b, c] (reference)

        // ArrayDeque's Collection-to-typed-array extension, independently of its protected toArray overloads.
        val deque = ArrayDeque<Int>()
        deque.addLast(1)
        deque.addLast(2)
        deque.addFirst(0)
        val dequeArray = deque.toTypedArray()
        assertEquals("[0, 1, 2]", dequeArray.toList().toString())          // [0, 1, 2]
        assertEquals(3, dequeArray.sum())                                  // 3
        // The RingBuffer-backed windowing terminal (its buffer is filled and snapshotted per window).
        assertEquals("[[1, 2], [2, 3], [3, 4]]", listOf(1, 2, 3, 4).windowed(2).toString())  // [[1, 2], [2, 3], [3, 4]]
        assertEquals("[[1, 2], [3, 4]]", listOf(1, 2, 3, 4).chunked(2).toString())           // [[1, 2], [3, 4]]
    }

    // Collection copies preserve typed element reads and compose with array append operations.
    @TestAttribute
    fun toTypedArrayAtValueElements() {
        val ints = listOf(1, 2, 3).toTypedArray()
        assertEquals(3, ints.size)                                              // 3
        assertEquals(6, ints.sum())                                             // 6
        assertEquals(1, ints[0])                                                // 1
        assertEquals(3, ints[2])                                                // 3
        assertEquals("[1, 2, 3]", ints.toList().toString())                     // [1, 2, 3]
        assertEquals("[1, 2, 3, 4]", ints.plus(4).toList().toString())          // [1, 2, 3, 4]
        assertEquals("[1, 2, 3, 5]", ints.plusElement(5).toList().toString())   // [1, 2, 3, 5]
        val bools = listOf(true, false).toTypedArray()
        assertEquals(2, bools.size)                                             // 2
        assertEquals("[True, False]", bools.toList().toString())                // [True, False] (CLR rendering)
        assertEquals("[True, False, True]", bools.plus(true).toList().toString())        // [True, False, True]
        assertEquals("[True, False, False]", bools.plusElement(false).toList().toString()) // [True, False, False]
        val strs = listOf("a", "b").toTypedArray()
        assertEquals("[a, b, c]", strs.plus("c").toList().toString())           // [a, b, c] (reference control)
        assertEquals(0, listOf<Int>().toTypedArray().size)                      // 0 (empty allocation)
    }

    @OptIn(kotlin.ExperimentalUnsignedTypes::class)
    @TestAttribute
    fun primitiveArrayExt() {
        assertEquals("[1, 2]", intArrayOf(1, 2).toList().toString())            // [1, 2]
        assertEquals("[a, b]", charArrayOf('a', 'b').toList().toString())       // [a, b]
        assertEquals("[1, 2, 3]", longArrayOf(1L, 2L, 3L).toList().toString())  // [1, 2, 3]
        assertEquals("[1.5, 2.5]", doubleArrayOf(1.5, 2.5).toList().toString()) // [1.5, 2.5]
        val grown = intArrayOf(1, 2).copyOf(4)
        assertEquals("[1, 2, 0, 0]", grown.toList().toString())                // [1, 2, 0, 0]
        val dst = IntArray(3)
        intArrayOf(7, 8).copyInto(dst)
        assertEquals("[7, 8, 0]", dst.toList().toString())                     // [7, 8, 0]
        assertEquals("[1, 2]", ubyteArrayOf(1u, 2u).toList().toString())       // [1, 2]
        assertEquals("[3, 4]", uintArrayOf(3u, 4u).toList().toString())        // [3, 4]
        assertEquals("[9, 8]", ubyteArrayOf(9u, 8u).contentToString())         // [9, 8]
        assertEquals("[7, 6]", uintArrayOf(7u, 6u).contentToString())           // [7, 6]
        assertEquals(true, uintArrayOf(3u, 4u).contains(4u))
        assertEquals(false, uintArrayOf(3u, 4u).isEmpty())
        assertEquals("[5, 6]", intArrayOf(5, 6).contentToString())             // [5, 6]
    }

    @TestAttribute
    fun arrayFactoriesPreserveSpreadArguments() {
        val middle = intArrayOf(2, 3)
        assertEquals("[2, 3]", intArrayOf(*middle).toList().toString())
        assertEquals("[1, 2, 3, 4]", intArrayOf(1, *middle, 4).toList().toString())
        val copied = intArrayOf(*middle)
        copied[0] = 9
        assertEquals(2, middle[0])

        val words = arrayOf("b", "c")
        assertEquals("[b, c]", arrayOf(*words).toList().toString())
        assertEquals("[a, b, c, d]", arrayOf("a", *words, "d").toList().toString())
        val widened = arrayOf<Any>(*words)
        widened[0] = 42
        assertEquals(42, widened[0])

        val widenedMixed = arrayOf<Any>("a", *words)
        widenedMixed[1] = 42
        assertEquals(listOf("a", 42, "c"), widenedMixed.toList())

        val numbers = arrayOf(1, 2)
        val widenedValues = arrayOf<Any>(*numbers)
        widenedValues[0] = "x"
        assertEquals(listOf("x", 2), widenedValues.toList())
        assertEquals(listOf(1, 2), numbers.toList())
        assertEquals(listOf(1, "b", "c"), arrayOf<Any>(1, *words).toList())
        assertEquals(listOf("a", 1, 2), arrayOf<Any>("a", *numbers).toList())

        var spreadReads = 0
        val withEffect = intArrayOf(1, *run { spreadReads = spreadReads + 1; middle }, 4)
        assertEquals(1, spreadReads)
        assertEquals("[1, 2, 3, 4]", withEffect.toList().toString())
    }

    @TestAttribute
    fun genericDequeInsertionUsesTheSelectedSlot() {
        val words = ArrayDeque<String>()
        arrInsertIntoGenericDeque(words, "selected")
        assertEquals("selected", words[0])
        val numbers = ArrayDeque<Int>()
        arrInsertIntoGenericDeque(numbers, 42)
        assertEquals(42, numbers[0])
    }

    @TestAttribute
    fun overlapSafe() {
        val a = arrayOf(1, 2, 3, 4, 5)
        a.copyInto(a, 1, 0, 4)                         // right shift (overlapping)
        assertEquals("1,1,2,3,4", a.joinToString(","))  // 1,1,2,3,4
        val b = arrayOf(1, 2, 3, 4, 5)
        b.copyInto(b, 0, 1, 5)                         // left shift (overlapping)
        assertEquals("2,3,4,5,5", b.joinToString(","))  // 2,3,4,5,5
        val s = arrayOf("a", "b", "c", "d", "e")
        s.copyInto(s, 2, 0, 3)                         // reference right shift by 2
        assertEquals("a,b,a,b,c", s.joinToString(","))  // a,b,a,b,c
        val dq = ArrayDeque<String>(10)
        dq.addAll(listOf("a", "b", "c", "d"))
        dq.add(2, "X")                                 // in-place overlapping shift (generic copyInto)
        assertEquals("a,b,X,c,d", dq.joinToString(",")) // a,b,X,c,d
    }

    @TestAttribute
    fun rangeValidation() {
        val a = arrayOf("a", "b", "c", "d", "e")
        a.fill("z", 1, 3)
        assertEquals("a,z,z,d,e", a.joinToString(","))  // a,z,z,d,e
        val r1 = try { arrayOf("a", "b", "c").fill("z", 2, 1); "no-throw" } catch (e: IllegalArgumentException) { "iae" }
        assertEquals("iae", r1)                         // iae (inverted range)
        val r2 = try { arrayOf("a", "b", "c").fill("z", 0, 5); "no-throw" } catch (e: IndexOutOfBoundsException) { "ioobe" }
        assertEquals("ioobe", r2)                       // ioobe (toIndex past end)
        val r3 = try { arrayOf("a", "b", "c").fill("z", -1, 2); "no-throw" } catch (e: IndexOutOfBoundsException) { "ioobe-neg" }
        assertEquals("ioobe-neg", r3)                   // ioobe-neg (negative fromIndex)
        val b = arrayOf(0, 0, 0)
        b.fill(4)
        assertEquals("4,4,4", b.joinToString(","))      // 4,4,4
    }

    @TestAttribute
    fun forInRange() {
        // The range and iterator paths each own one copy of their local declarations.
        var total = 0
        for (i in 0 until 3) {
            fun twice(x: Int): Int { val y = x * 2; return y }
            total += twice(i)
        }
        for (i in listOf(1, 2)) {
            fun addCurrent(x: Int) = x + i
            total = addCurrent(total)
        }
        assertEquals(9, total)
        for (i in listOf(1, 2, 3)) {
            listOf(10, 20).forEach {
                if (i == 1) continue
                if (i == 3) break
                total += it
            }
            total++
        }
        assertEquals(40, total)
        var s1 = ""
        for (i in listOf("a", "b", "c").indices) s1 = s1 + i
        assertEquals("012", s1)                         // 012
        var s2 = ""
        for (i in "hello".indices) s2 = s2 + i
        assertEquals("01234", s2)                       // 01234
        val r = listOf("x", "y", "z", "w").indices
        var s3 = ""
        for (i in r) s3 = s3 + i
        assertEquals("0123", s3)                        // 0123
        var s4 = ""
        for (i in listOf<String>().indices) s4 = s4 + i
        assertEquals("", s4)                            // (empty; the old "end" marker was a bare println)
    }

    @TestAttribute
    fun valueElementIndices() {
        var s1 = ""
        for (i in listOf(1, 2, 3).indices) s1 = s1 + i  // value-element (Int) — the #30 crash site
        assertEquals("012", s1)                         // 012
        assertEquals(2, listOf(1, 2, 3).lastIndex)      // 2
        assertEquals(1, listOf(10, 20).lastIndex)       // 1
        assertEquals(-1, listOf<Int>().lastIndex)       // -1
        var s2 = ""
        for (i in listOf<Int>().indices) s2 = s2 + i
        assertEquals("", s2)                            // (empty; the old "e" marker was a bare println)
        val d = listOf(1.5, 2.5, 3.5)                   // Double element (value type)
        var sum = 0
        for (i in d.indices) sum += i
        assertEquals(3, sum)                            // 3 (0+1+2)
        var s3 = ""
        for (i in listOf("a", "b", "c").indices) s3 = s3 + i  // reference element
        assertEquals("012", s3)                         // 012
        assertEquals(3, listOf("x", "y", "z", "w").lastIndex)  // 3
    }

    @OptIn(kotlin.ExperimentalUnsignedTypes::class)
    @TestAttribute
    fun unsignedArray() {
        val a: UByteArray = ubyteArrayOf(1u, 2u, 250u)
        assertEquals(3, a.size)                         // 3
        assertEquals(250, a[2].toInt())                 // 250 (unsigned read; a signed Byte would be -6)
        val b: ByteArray = a.toByteArray()
        assertEquals(-6, b[2].toInt())                  // -6 (signed reinterpret of 250)
        val c: UByteArray = b.toUByteArray()
        assertEquals(250, c[2].toInt())                 // 250 (reinterpret back to unsigned)
        val view = b.asUByteArray()
        b[2] = 7
        c[0] = 9u
        assertEquals(250, a[2].toInt())
        assertEquals(250, c[2].toInt())
        assertEquals(1, b[0].toInt())
        assertEquals(7, view[2].toInt())
        val ub: UByte = 200u
        assertEquals(200, ub.toInt())                   // 200
    }

    @TestAttribute
    fun nullableTvArray() {
        val b = ArrBox<Int>(2)
        assertEquals(2, b.count())      // 2
        assertNull(b.a[0].v)            // null (value-type element: chained read across the boundary)
        assertNull(b.elem(1).v)         // null (value-type element: via the getter method)
        val r: ArrRef<Int?> = b.a[0]    // retyped local (irreconcilable generic arg)
        assertNull(r.v)                 // null
        val x: Int? = b.a[1].v          // value-typed consumer (object -> Nullable<int32>)
        assertNull(x)                   // null
        val s = ArrBox<String>(3)
        assertEquals(3, s.count())      // 3
        assertNull(s.a[2].v)            // null (reference element: chained read across the boundary)
        val rs: ArrRef<String?> = s.elem(0)
        assertNull(rs.v)                // null
    }

    @TestAttribute
    fun boundedGenericArrayStorageKeepsIdentityAndResizes() {
        arrResizeBoundedStorage(ArrBoundedItem())
    }
}
