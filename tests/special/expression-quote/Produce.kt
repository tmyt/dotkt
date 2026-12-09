package expressionquote

import kotlin.clr.expr
import expressionquote.inlinefixture.KotlinBase
import expressionquote.inlinefixture.throughInline

fun predicate() = expr { user: User -> user.Age >= 18 }
fun selector() = expr { user: User -> user.Age * 2 }
fun guarded(minimum: Int) = expr { user: User -> user.Age >= minimum && user.Accept<String>(user.Age, "selected") }
fun smallerThanZero() = expr { x: Double -> x < 0.0 }
fun uncheckedAddition() = expr { x: Int -> x + 1 }
fun absolute() = expr { x: Int -> System.Math.Abs(x) }
fun nullString() = expr<Int, String?> { null }
fun crossAssemblyInline(): Int = throughInline { tree -> tree.Compile()(39) }
class LocalPayload
fun localConstructedOwner() = expr { owner: Owner<LocalPayload> -> owner.Age }
fun constrainedCall() = expr { owner: NeedsDefault<LocalPayload> -> QuotedCalls.Read<LocalPayload>(owner) }
fun nullGenericArgument() = expr<Int, String?> { QuotedCalls.Echo<String>(null) }
fun quotedNativeAccessor() = expr { value: QuotedProperty<Int, String> -> value.Value }
fun quotedKotlinAccessor() = expr { value: KotlinBase -> value.Score }
fun quotedInheritedKotlinAccessor() = expr { value: NativeChild -> value.Score }

fun mixedPropertySlots(): Boolean {
    val value = NativeChild()
    return value.Score == 41 && NativeChild::Score.get(value) == 41 && (value as IScore).Score == 82
}

private interface HandleInput<T> { fun read(): T }
private class HandleAllocation<T>(val input: HandleInput<T>)
private fun projectedAllocation(input: HandleInput<*>): HandleAllocation<*> = HandleAllocation(input)

fun projectedConstructor(): Boolean =
    projectedAllocation(object : HandleInput<String> {
        override fun read(): String = "constructor"
    }).input.read() == "constructor"

fun projectedHandles(owner: Owner<*>): Boolean = owner.Value == 20 && owner.ReadValue() == 20
fun preservesSelectedNamesake(): Boolean = HandleNamesake.IsOwn(HandleNamesake.Create())

fun countAdults(source: System.Collections.Generic.IEnumerable<User>): Int {
    val query = System.Linq.Queryable.AsQueryable(source)
    return System.Linq.Queryable.Count(System.Linq.Queryable.Where(query, predicate()))
}

fun ordinaryFunctionAlsoNamedExpr(): Int {
    fun expr(argument: Int): Int = argument + 1
    return expr(41)
}

fun capturesOnlyQuoted(newMinimum: Int): System.Linq.Expressions.Expression1<System.Func2<User, Boolean>> {
    var minimum = 18
    val tree = expr { user: User -> user.Age >= minimum }
    minimum = newMinimum
    return tree
}

fun capturesSharedWithWriter(user: User): Boolean {
    var minimum = 18
    val first = expr { candidate: User -> candidate.Age >= minimum }.Compile()
    val second = expr { candidate: User -> candidate.Age < minimum }.Compile()
    val update = { value: Int -> minimum = value }
    check(first(user) && !second(user))
    update(21)
    return !first(user) && second(user)
}
