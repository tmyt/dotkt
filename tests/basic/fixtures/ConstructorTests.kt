// Constructor / constructor-reference battery (feature fixture) — migrates the object-construction family of
// cases/il-* onto the in-process NUnit suite. Each old case's `main` + stdout-golden diff becomes one
// @TestAttribute method whose per-value assertEquals is strictly stronger (typed) than the old text diff. Every
// value the old il_check asserted is preserved 1:1 (see the `// <expected>` comments).
//
// Coverage preserved (old case -> method):
//   il-ctor    -> secondaryCtors_initBlocks   secondary constructors + init blocks, delegating via this(...)
//   il-ctorref -> ctorReferences              `::Ctor` refs (stored / as HOF arg) + a user-type-returning lambda,
//                                             resolved via TypeBuilder.GetConstructor/GetMethod
//
// Assembly-wide collision rule (one battery assembly = one namespace): every top-level declaration is `Constructor`-prefixed so it
// cannot clash with a sibling fixture (e.g. il-ctorref's `Point` -> `ConstructorPointR`).
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals

// ---- il-ctor : secondary constructors + init blocks; secondary delegates to primary via this(...) --------------
class ConstructorRect(val w: Int, val h: Int) {
    var area: Int = 0
    init { area = w * h }
    constructor(side: Int) : this(side, side)
}
class ConstructorLabeled {
    val label: String
    val n: Int
    constructor(label: String, n: Int) {
        this.label = label
        this.n = n
    }
    constructor(label: String) : this(label, 0)
}

interface ConstructorReader<T> { fun read(): T }
open class ConstructorCaptureBase<T>(val label: String, val reader: ConstructorReader<T>)
class ConstructorCapture<T> : ConstructorCaptureBase<T> {
    constructor(value: T) : super("direct", object : ConstructorReader<T> {
        override fun read(): T = value
    })
    constructor(value: T, record: (String) -> String) : super(
        reader = object : ConstructorReader<T> {
            init { record("R") }
            override fun read(): T = value
        },
        label = record("L"),
    )
}

class ConstructorEarlyReturn {
    var value: String = "initial"

    constructor(stop: Boolean) {
        if (stop) return
        value = "continued"
    }

    constructor(text: String?) {
        val nonNull = text ?: return
        value = nonNull
    }
}

// ---- il-ctorref : `::Ctor` references + user-type-returning lambda through Func<…, UserType> ---------------------
class ConstructorPointR(val x: Int, val y: Int) { fun show(): String = "($x,$y)" }
fun constructorBuild(f: (Int, Int) -> ConstructorPointR): ConstructorPointR = f(3, 4)
fun constructorMakeWith(f: (Int) -> ConstructorPointR): String = f(9).show()
fun constructorReturnUnitAsAny(): Any = Unit
fun constructorReturnUnitAsNullableAny(condition: Boolean): Any? {
    if (condition) return Unit
    return 1
}

private class CtorTrace {
    var events = ""
    fun record(value: String): String { events += value; return value }
}
private open class OrderedCtorBase(trace: CtorTrace, val x: String, val y: String, val copy: String = x) {
    init { trace.record("B") }
}
private class OrderedCtorChild : OrderedCtorBase {
    private constructor(padding: Int = 0, t: CtorTrace, left: String, right: String) :
        super(y = t.record(right), x = t.record(left), trace = t) { t.record("S") }
    constructor(t: CtorTrace) : this(right = t.record("y"), left = t.record("x"), t = t) { t.record("T") }
}

private open class ConstructorReplayBase(protected val seed: Int)
private class ConstructorReplay : ConstructorReplayBase {
    val result: Int
    init {
        var value = seed
        fun add(delta: Int) { value += delta }
        val change: (Int) -> Unit = ::add
        change(3)
        result = value
    }
    // Both constructors project the same initializer, but own distinct local bindings.
    constructor(value: Int) : super(value)
    constructor(value: String) : super(value.length)
}

class ConstructorTests {
    @TestAttribute
    fun initBlocks() {
        val r = ConstructorRect(3, 4)
        assertEquals(12, r.area)                        // 12  (init block: w*h)
        val sq = ConstructorRect(5)
        assertEquals(25, sq.area)                       // 25  (secondary this(5,5) -> init)
        assertEquals("5x5", "${sq.w}x${sq.h}")          // 5x5
        val a = ConstructorLabeled("hi", 7)
        assertEquals("hi=7", "${a.label}=${a.n}")       // hi=7
        val b = ConstructorLabeled("solo")
        assertEquals("solo=0", "${b.label}=${b.n}")     // solo=0 (secondary delegates with n=0)
        val trace = CtorTrace()
        val reordered = OrderedCtorChild(trace)
        assertEquals("yxyxBST", trace.events)
        assertEquals("x:y:x", "${reordered.x}:${reordered.y}:${reordered.copy}")
        assertEquals(10, ConstructorReplay(7).result)
        assertEquals(6, ConstructorReplay("abc").result)
        val token = Any()
        val captureTrace = CtorTrace()
        check(ConstructorCapture<Int?>(7).reader.read() == 7)
        check(ConstructorCapture(token, captureTrace::record).reader.read() === token)
        check(ConstructorCapture<Int?>(null, captureTrace::record).reader.read() == null)
        assertEquals("RLRL", captureTrace.events)
    }

    @TestAttribute
    fun ctorReferences() {
        val mk = ::ConstructorPointR                             // constructor reference stored in a val
        assertEquals("(1,2)", mk(1, 2).show())          // (1,2)
        assertEquals("(3,4)", constructorBuild(::ConstructorPointR).show()) // (3,4)  (::Ctor as a higher-order arg)
        assertEquals("(9,9)", constructorMakeWith { n -> ConstructorPointR(n, n) }) // (9,9)  (lambda returning a user type)
    }

    @TestAttribute
    fun secondaryConstructorReturnsAreVoid() {
        assertEquals("initial", ConstructorEarlyReturn(true).value)
        assertEquals("continued", ConstructorEarlyReturn(false).value)
        assertEquals("initial", ConstructorEarlyReturn(null).value)
        assertEquals("value", ConstructorEarlyReturn("value").value)
    }

    @TestAttribute
    fun unitValuesSurviveNonUnitReturnTargets() {
        assertEquals(Unit, constructorReturnUnitAsAny())
        assertEquals(Unit, constructorReturnUnitAsNullableAny(true))
        assertEquals(1, constructorReturnUnitAsNullableAny(false))
    }
}
