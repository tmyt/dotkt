// Lambda / closure / higher-order / function-reference battery — migrates the lambda/closure/HOF/funref family of
// cases/il-* onto the in-process NUnit suite. Each old case's `main` + stdout-golden diff becomes one @TestAttribute
// method whose per-value assertEquals is strictly stronger (typed) and self-documenting. Every value the old il_check
// asserted is preserved 1:1 (see the `// <expected>` comments). Ordered side-effecting `println`s become a captured
// log list asserted in order — the closure/HOF STRUCTURE that was the actual subject is preserved unchanged.
//
// Multi-file subject preserved: il-mfclosure / il-mflambda existed to prove per-file synthetic-type (closure class /
// lifted lambda) naming does NOT collide across files in one linked assembly. Their "other file" decls live in the
// SIBLING file LambdaCrossFileSupport.kt (same assembly), so the closures/lambdas are lifted into a DIFFERENT file class —
// exactly the two-file collision shape the cases guarded.
//
// Coverage preserved (old case -> method):
//   il-closure      -> closure_capturingAdder        capturing lambda -> closure class field (captured `base`)
//   il-lambda       -> lambda_higherOrder            non-capturing lambda -> delegate; HOF/function-type params
//   il-genclosure   -> genclosure_capturesT          closure in a generic fn capturing T-typed values (generic closure class)
//   il-genhof       -> genhof_genericForEach         generic fn iterating List<T> applying (T)->Unit (TypeBuilderInstantiation)
//   il-mfclosure    -> mfclosure_multiFile           two files each emit a capturing closure + ref cell (no synthetic collision)
//   il-mflambda     -> mflambda_multiFile            two files each lift their own lambdas (per-file lifted state resets)
//   il-writecapture -> writecapture_localClassObject #68 local class / object expr WRITES a captured outer `var` (shared ref cell)
//                      — the FUNCTION-BODY root; the constructor/initializer/accessor/static-initializer roots of the
//                        same #68 subject live in CapturedVarRefCellTests.kt
//   il-funref       -> funref_callableReferences     `::foo` / `obj::m` / `Class::m` callable refs -> delegate
//   il-extfunref    -> extfunref_extensionReferences unbound `Type::extensionReferenceFn` refs (stdlib + same-module) -> static forwarder
//
// Top-level names use feature stems (`closure`, `lambda`, `genericClosure`, `genericHigherOrder`,
// `multiFileClosure`, `multiFileLambda`, `writeCapture`, `functionReference`, and `extensionReference`) so they
// remain readable and assembly-unique.
import NUnit.Framework.TestAttribute
import NUnit.Framework.Legacy.ClassicAssert.AreEqual as assertEquals

// ---- il-closure : capturing lambda (closure) — captured `base` becomes a closure-class field --------------------
fun closureMakeAdder(base: Int): (Int) -> Int = { x -> x + base }
fun closureApplyN(f: (Int) -> Int, n: Int): Int = f(n)

// ---- il-lambda : lambda -> delegate (non-capturing), higher-order functions, function-type params ---------------
fun lambdaApply2(f: (Int) -> Int, x: Int): Int = f(x)
fun lambdaTwice(g: (Int) -> Int, x: Int): Int = g(g(x))

// ---- il-genclosure : closures in a generic fn CAPTURING T-typed values (synthesized closure class generic over T) -
fun <T> genericClosureCapVal(x: T, log: MutableList<String>) { val run = { log.add(x.toString()) }; run() }
fun <T> genericClosureCapFn(f: (T) -> Unit, x: T) { val run = { f(x) }; run() }
fun <T> genericClosureCapList(xs: List<T>, log: MutableList<String>) { val run = { for (e in xs) log.add(e.toString()) }; run() }
fun <T> genericClosureCapRet(x: T): T { val run = { x }; return run() }
// A LOCAL FUNCTION capturing T is lifted to a generic static method (same root cause as the closure class).
fun <T> genericClosureCapLocalFn(x: T): T {
    fun inner(): T { return x }
    return inner()
}

private fun <T> localCallableResult(): Int = 41
private fun <T> localCallableFrames(): Pair<() -> Int, () -> (() -> Int)> {
    fun local(): Int = localCallableResult<T>()
    fun forwarded(n: Int): Int = if (n == 0) local() else 1 + forwarded(n - 1)
    fun selected(): Int = forwarded(2)
    return ({ local() }) to ({ ::selected })
}

private fun <A, B> localCallablePairResult(): Int = 42
private fun <T> localCallableNestedFrames(): () -> Int {
    fun <U> middle(): () -> Int {
        fun leaf(): Int = localCallablePairResult<T, U>()
        return { leaf() }
    }
    return middle<Long>()
}

// ---- il-genhof : generic fn iterating List<T> applying a (T)->Unit lambda (TypeBuilderInstantiation.GetMethod) ----
fun <T> genericHigherOrderEach(xs: List<T>, f: (T) -> Unit) { for (x in xs) f(x) }

// ---- il-mfclosure : file-A half — a capturing closure + ref cell for the captured `var` (other half in ...B.kt) --
fun multiFileClosureApplyA(f: () -> Int): Int = f()
fun multiFileClosureFromA(): Int { var flag = false; return multiFileClosureApplyA({ flag = true; if (flag) 10 else 0 }) }

// ---- il-mflambda : file-A half — lifts its own lambdas into THIS file class (other half in LambdaCrossFileSupport.kt) -------
fun multiFileLambdaRunA(f: () -> Unit) { f() }
fun multiFileLambdaFromA(log: MutableList<String>) { multiFileLambdaRunA { log.add("A1") }; multiFileLambdaRunA { log.add("A2") } }

// ---- il-writecapture : #68 local class / object expr WRITES a captured outer `var` (shared heap ref-cell) --------
fun writeCaptureCounterViaClass(): Int {
    var n = 0
    class Bump { fun go() { n++ } }
    val b = Bump()
    b.go(); b.go(); b.go()
    return n
}
fun writeCaptureCounterViaObject(): Int {
    var m = 10
    val o = object { fun go() { m += 5 } }
    o.go(); o.go()
    return m
}

// ---- il-funref : callable references (`::foo`, `obj::m`, `Class::m`) -> a delegate -------------------------------
fun functionReferenceIsEven(n: Int): Boolean = n % 2 == 0
fun functionReferenceSquare(n: Int): Int = n * n
fun functionReferenceGreet(name: String): String = "Hi, $name"
fun functionReferenceRender(n: Int): String = "n=$n"
fun <T> functionReferenceJoinRendered(xs: List<T>, render: (T) -> String): String =
    xs.joinToString(",", transform = render)
class FunctionReferenceCalc(val base: Int) {
    fun addTo(x: Int): Int = base + x
    open fun label(): String = "calc$base"
}
fun functionReferenceApply2(f: (Int) -> Int, v: Int): Int = f(v)
fun functionReferenceApplyTo(f: (FunctionReferenceCalc, Int) -> Int, c: FunctionReferenceCalc, v: Int): Int = f(c, v)
fun <T> functionReferenceInvokeNullable(value: T?, f: (T?) -> String): String = f(value)
fun <T, R> functionReferenceInvokeNullableUnbound(receiver: R, value: T?, f: (R, T?) -> String): String =
    f(receiver, value)
fun functionReferenceHandleNullable(value: Int?): String = "nullable=${value ?: -1}"
class FunctionReferenceNullableHandler(private val prefix: String) {
    fun handle(value: Int?): String = "$prefix=${value ?: -1}"
}
class FunctionReferenceCompanionHandler {
    companion object {
        fun handle(value: Int?): String = "companion=${value ?: -1}"
        fun marker(): String = "companion-marker"
    }
}
var functionReferenceCompanionReceiverEvaluations: Int = 0
fun functionReferenceMakeCompanionHandler(): FunctionReferenceCompanionHandler.Companion {
    functionReferenceCompanionReceiverEvaluations += 1
    return FunctionReferenceCompanionHandler.Companion
}
class FunctionReferenceGenericMethodHandler {
    fun <T> render(value: T): String = "bound-generic=$value"
    fun <T> renderNullable(value: T?): String = "bound-generic-nullable=${value ?: "null"}"
}
var functionReferenceReceiverEvaluations: Int = 0
fun functionReferenceMakeNullableHandler(): FunctionReferenceNullableHandler {
    functionReferenceReceiverEvaluations += 1
    return FunctionReferenceNullableHandler("once")
}
fun functionReferenceMakeNullableHandler(prefix: () -> String): FunctionReferenceNullableHandler =
    FunctionReferenceNullableHandler(prefix())
fun <T> functionReferenceKeepGeneric(value: T, f: (T) -> String): String = f(value)
fun <T> functionReferenceGenericTarget(value: T): String = "generic=$value"
fun <T> functionReferenceGenericNullableTarget(value: T?): String = "generic-nullable=${value ?: "null"}"
fun <T> functionReferenceIdentity(value: T): T = value

// ---- il-extfunref : unbound `Type::extensionReferenceFn` refs (stdlib `isNotBlank` + same-module) -> static forwarder ----------
fun String.extensionReferenceShout(): String = uppercase() + "!"
fun String.extensionReferenceDoubleLen(): Int = length * 2
fun String.extensionReferenceRepeatBy(n: Int): String = repeat(n)
fun String.extensionReferenceLogTo(sb: StringBuilder): Unit { sb.append("[").append(this).append("]") }

// Generic-frame closure: these shapes used to compile only because ilemit reinterpreted an unresolved `!i` as
// `!!i` (or vice versa), then erased a completely missing slot to object. Each declaration now names its own frame.
class FunctionReferenceGenericOwner<T>(val value: T) {
    fun read(): T = value
    fun replace(next: T): T = next
    fun <U> echo(next: U): U = next

    fun concreteGenericCall(): String = echo("concrete")
}

fun <T> functionReferenceGenericUnbound(value: T): T {
    val read: (FunctionReferenceGenericOwner<T>) -> T = FunctionReferenceGenericOwner<T>::read
    return read(FunctionReferenceGenericOwner(value))
}

fun <T> functionReferenceGenericOwnerCall(value: T): T =
    FunctionReferenceGenericOwner(value).replace(value)

fun <T> genericClosureInsideLiftedObject(value: T): T {
    val holder = object {
        fun read(): T {
            val capture = { value }
            return capture()
        }
    }
    return holder.read()
}

fun <A, B, C> sparseGenericLambda(value: C): C {
    val identity: (C) -> C = { it }
    return identity(value)
}

class GenericCtorFrameBox<A, B>(val value: A)

class GenericCtorFrameHost<X, Y> {
    fun make(value: Y): GenericCtorFrameBox<Y, String> = GenericCtorFrameBox(value)
}

interface GenericStarPreserver<A> {
    fun <X> preserve(value: X): X
}

private class GenericStarPreserverImpl : GenericStarPreserver<Int> {
    override fun <X> preserve(value: X): X = value
}

class GenericStarCaller<X> {
    fun call(box: GenericStarPreserver<*>, value: X): X = box.preserve(value)
}

private class ReplayedLocalCallable {
    val next: () -> Int
    constructor(seed: Int)
    constructor(label: String)
    init {
        var count = 0
        fun increment(): Int = ++count
        next = ::increment
    }
}

private inline fun repeatedListener(make: () -> (() -> Int)) = Pair(make(), make())

class LambdaTests {
    @TestAttribute
    fun capturingAdder() {
        val add10 = closureMakeAdder(10)
        val add100 = closureMakeAdder(100)
        assertEquals(15, closureApplyN(add10, 5))    // 15
        assertEquals(105, closureApplyN(add100, 5))  // 105
        assertEquals(17, add10(7))               // 17
    }

    @TestAttribute
    fun higherOrder() {
        assertEquals(42, lambdaApply2({ n -> n * 2 }, 21))  // 42
        assertEquals(12, lambdaTwice({ n -> n + 1 }, 10))   // 12
    }

    @TestAttribute
    fun capturesT() {
        val log = mutableListOf<String>()
        genericClosureCapVal(1, log)                        // 1
        genericClosureCapFn({ y -> log.add("fn:$y") }, 2)   // fn:2
        genericClosureCapList(listOf(3, 4), log)            // 3 / 4
        log.add("ret:" + genericClosureCapRet(5))           // ret:5
        log.add("lf:" + genericClosureCapLocalFn(6))        // lf:6
        assertEquals("1|fn:2|3|4|ret:5|lf:6", log.joinToString("|"))
        val (direct, reference) = localCallableFrames<String>()
        assertEquals(41, direct())
        assertEquals(43, reference()())
        assertEquals(42, localCallableNestedFrames<String>()())
    }

    @TestAttribute
    fun genericForEach() {
        val log = mutableListOf<Int>()
        genericHigherOrderEach(listOf(1, 2, 3)) { log.add(it) }
        assertEquals("1|2|3", log.joinToString("|"))  // 1 / 2 / 3
    }

    @TestAttribute
    fun multiFileClosureState() {
        // fromA (this file) and fromB (LambdaCrossFileSupport.kt) each emit a capturing closure + a ref cell for a captured
        // `var flag` — with per-file synthetic names these would collide in the one linked assembly.
        assertEquals(10, multiFileClosureFromA())  // 10
        assertEquals(20, multiFileClosureFromB())  // 20
    }

    @TestAttribute
    fun multiFileLambdaState() {
        // fromA's lambdas lift into THIS file's class; runB's lambda lifts into LambdaCrossFileSupport.kt's class — the
        // per-file lifted-lambda state must reset so file A's lambdas don't leak into file B's class.
        val log = mutableListOf<String>()
        multiFileLambdaFromA(log)               // A1 / A2
        multiFileLambdaRunB { log.add("B1") }   // B1
        assertEquals("A1|A2|B1", log.joinToString("|"))
    }

    @TestAttribute
    fun localClassObject() {
        assertEquals(3, writeCaptureCounterViaClass())    // 3
        assertEquals(20, writeCaptureCounterViaObject())  // 20
    }

    @TestAttribute
    fun callableReferences() {
        val xs = listOf(1, 2, 3, 4, 5, 6)
        assertEquals("2,4,6", xs.filter(::functionReferenceIsEven).joinToString(","))            // 2,4,6
        assertEquals("1,4,9,16,25,36", xs.map(::functionReferenceSquare).joinToString(","))      // 1,4,9,16,25,36
        val f: (String) -> String = ::functionReferenceGreet
        assertEquals("Hi, Kotlin", f("Kotlin"))                                       // Hi, Kotlin
        val c = FunctionReferenceCalc(100)
        val bound = c::addTo                                                          // bound instance ref
        assertEquals(105, bound(5))                                                   // 105
        assertEquals(107, functionReferenceApply2(c::addTo, 7))                                  // 107
        val lbl: () -> String = c::label                                             // bound ref to an open method (ldvirtftn)
        assertEquals("calc100", lbl())                                               // calc100
        val unb = FunctionReferenceCalc::addTo                                                   // unbound (FunctionReferenceCalc, Int) -> Int
        assertEquals(203, unb(FunctionReferenceCalc(200), 3))                                    // 203
        assertEquals(42, functionReferenceApplyTo(FunctionReferenceCalc::addTo, FunctionReferenceCalc(40), 2))         // 42
        // #190: a non-literal `(Int) -> String` must be adapted at the call boundary when
        // `joinToString` requires `(Int) -> CharSequence`; both stored and callable-reference values.
        val render: (Int) -> String = { n -> "v=$n" }
        assertEquals("v=1,v=2,v=3", listOf(1, 2, 3).joinToString(",", transform = render))
        assertEquals("n=4,n=5", listOf(4, 5).joinToString(",", transform = ::functionReferenceRender))
        assertEquals("g=6,g=7", functionReferenceJoinRendered(listOf(6, 7)) { n -> "g=$n" })
        selectedCallableIdentity()
        capturedCallableIdentity()
    }

    private fun counters(seed: Int): Pair<() -> Int, () -> Int> {
        var count = seed
        fun increment(): Int = ++count
        return ::increment to ::increment
    }

    private fun defaultedCallable(seed: Int): () -> Int {
        fun read(value: Int = seed): Int = value
        return ::read
    }

    private fun capturedCallableIdentity() {
        val (first, repeated) = counters(1)
        val (other, _) = counters(100)
        var count = 1
        fun increment(): Int = ++count
        val unrelated: () -> Int = ::increment
        check(first == repeated && first == other && first != unrelated)
        val listeners = mutableListOf(unrelated, first, repeated)
        check(other in listeners && listeners.indexOf(other) == 1 && listeners.lastIndexOf(other) == 2)
        check(listeners.remove(other) && listeners.remove(repeated) && listeners.single() === unrelated)
        val concrete = arrayListOf(first)
        check(other in concrete && concrete.indexOf(other) == 0 && concrete.remove(other))
        check(mutableSetOf(first).remove(other))
        check(listOf(first) == listOf(other))
        val discard: () -> Unit = ::increment
        val again: () -> Unit = ::increment
        val original: Any = discard
        check(original !is kotlin.reflect.KFunction<*> && mutableListOf(discard).remove(again))
        check(first() == 2 && repeated() == 3 && other() == 101 && unrelated() == 2)

        val native = original as System.Delegate
        val copy: Any? = native.Clone()
        check(native.Equals(copy) && original !== copy)
        check(original != copy && copy != original)
        val delegates = arrayListOf<Any?>(original)
        check(copy !in delegates && !delegates.remove(copy))

        val one = defaultedCallable(1)
        val two = defaultedCallable(2)
        check(one == two && one.hashCode() == two.hashCode())
        check(one() == 1 && two() == 2)

        val fromInt = ReplayedLocalCallable(1).next
        val fromString = ReplayedLocalCallable("s").next
        check(fromInt == fromString && fromInt.hashCode() == fromString.hashCode())
        check(fromInt() == 1 && fromInt() == 2 && fromString() == 1)

        val (left, right) = repeatedListener {
            var n = 0
            fun advance(): Int = ++n
            ::advance
        }
        check(left == right && left() == 1 && left() == 2 && right() == 1)
    }

    private fun selectedCallableIdentity() {
        fun name(value: kotlin.reflect.KCallable<*>): String = value.name
        var evaluations = 0
        val first = FunctionReferenceCalc(10)
        val second = FunctionReferenceCalc(40)
        fun receiver(value: FunctionReferenceCalc): FunctionReferenceCalc {
            evaluations++
            return value
        }
        val bound: () -> String = receiver(first)::label
        val repeated: () -> String = receiver(first)::label
        val distinct: () -> String = receiver(second)::label
        check(evaluations == 3)
        val callbacks = mutableListOf(bound)
        check(!callbacks.remove(distinct) && callbacks.remove(repeated))
        check(bound() == "calc10" && distinct() == "calc40" && evaluations == 3)
        check(receiver(first)::label.name == "label" && evaluations == 4)
        val original: Any = bound
        check(original is kotlin.reflect.KFunction<*> && name(original) == "label")
        check((original as () -> String)() == "calc10")
        val lambda: Any = { "ordinary" }
        check(lambda !is kotlin.reflect.KFunction<*>)
        val constructor = ::FunctionReferenceCalc
        check(name(constructor) == "<init>" && constructor(17).base == 17)
        val constructors = mutableListOf<(Int) -> FunctionReferenceCalc>(constructor)
        check(constructors.remove(::FunctionReferenceCalc))
    }

    @TestAttribute
    fun callableReferenceNullableTopLevelSlot() {
        assertEquals("nullable=3", functionReferenceInvokeNullable<Int>(3, ::functionReferenceHandleNullable))
    }

    @TestAttribute
    fun callableReferenceNullableBoundSlot() {
        val nullableHandler = FunctionReferenceNullableHandler("bound")
        assertEquals("bound=4", functionReferenceInvokeNullable<Int>(4, nullableHandler::handle))
        assertEquals("companion=5", functionReferenceInvokeNullable<Int>(5, FunctionReferenceCompanionHandler.Companion::handle))
        functionReferenceCompanionReceiverEvaluations = 0
        val companionHandler = functionReferenceMakeCompanionHandler()::marker
        assertEquals(1, functionReferenceCompanionReceiverEvaluations)
        assertEquals("companion-marker", companionHandler())
        assertEquals(1, functionReferenceCompanionReceiverEvaluations)
        functionReferenceReceiverEvaluations = 0
        val evaluatedOnce = functionReferenceMakeNullableHandler()::handle
        assertEquals(1, functionReferenceReceiverEvaluations)
        assertEquals("once=6", evaluatedOnce(6))
        assertEquals(1, functionReferenceReceiverEvaluations)
        val nestedCapture = functionReferenceMakeNullableHandler { "nested" }::handle
        assertEquals("nested=7", nestedCapture(7))
    }

    @TestAttribute
    fun callableReferenceNullableUnboundSlot() {
        assertEquals("unbound=5", functionReferenceInvokeNullableUnbound(
            FunctionReferenceNullableHandler("unbound"), 5, FunctionReferenceNullableHandler::handle,
        ))
    }

    @TestAttribute
    fun callableReferenceGenericTarget() {
        assertEquals("generic=6", functionReferenceKeepGeneric(6, ::functionReferenceGenericTarget))
        val genericHandler = FunctionReferenceGenericMethodHandler()
        assertEquals("bound-generic=7", functionReferenceKeepGeneric(7, genericHandler::render))
        assertEquals("generic-nullable=8",
            functionReferenceInvokeNullable<Int>(8, ::functionReferenceGenericNullableTarget))
        assertEquals("bound-generic-nullable=9",
            functionReferenceInvokeNullable<Int>(9, genericHandler::renderNullable))
        val unitIdentity: (Unit) -> Unit = ::functionReferenceIdentity
        unitIdentity(Unit)
        val unitRead: () -> Unit = FunctionReferenceGenericOwner(Unit)::read
        unitRead()
    }

    @TestAttribute
    fun extensionReferences() {
        val lines = listOf("  hi ", "   ", "world", "")
        // unbound cross-module stdlib extension ref passed to a HOF (the Indent.kt case)
        assertEquals("  hi |world", lines.filter(String::isNotBlank).joinToString("|"))  // "  hi |world"
        val words = listOf("a", "hey", "hello")
        assertEquals("2,6,10", words.map(String::extensionReferenceDoubleLen).joinToString(","))        // 2,6,10
        val f: (String) -> String = String::extensionReferenceShout
        assertEquals("KOTLIN!", f("kotlin"))                                            // KOTLIN!
        val g: (String, Int) -> String = String::extensionReferenceRepeatBy
        assertEquals("ababab", g("ab", 3))                                              // ababab
        val sb = StringBuilder()
        val h: (String, StringBuilder) -> Unit = String::extensionReferenceLogTo
        h("a", sb); h("b", sb)
        assertEquals("[a][b]", sb.toString())                                           // [a][b]
    }

    @TestAttribute
    fun genericFramesStayDeclarationOwned() {
        assertEquals("member", functionReferenceGenericUnbound("member"))
        assertEquals(42, functionReferenceGenericOwnerCall(42))
        assertEquals("concrete", FunctionReferenceGenericOwner(0).concreteGenericCall())
        assertEquals("closure", genericClosureInsideLiftedObject("closure"))
        assertEquals(37, sparseGenericLambda<String, Long, Int>(37))
        assertEquals(42, GenericCtorFrameHost<String, Int>().make(42).value)
        assertEquals("caller", GenericStarCaller<String>().call(GenericStarPreserverImpl(), "caller"))
    }

}
