package roundtriptests.reflectedtypes

import NUnit.Framework.TestAttribute
import kotlin.reflect.KClass
import kotlin.reflect.KTypeProjection
import kotlin.reflect.KTypeParameter
import kotlin.reflect.KType
import kotlin.reflect.KFunction
import kotlin.reflect.KFunction1
import kotlin.reflect.KSuspendFunction1
import kotlin.reflect.KVariance
import kotlin.reflect.typeOf
import roundtrip.reflectedtypes.reflected
import roundtrip.reflectedtypes.reflectedDefinitelyNonNull
import roundtrip.reflectedtypes.reflectedArrayAfter
import roundtrip.reflectedtypes.reflectedLiteralAndType
import roundtrip.reflectedtypes.reflectedList
import roundtrip.reflectedtypes.reflectedInLambda
import roundtrip.reflectedtypes.LibraryBox
import roundtrip.reflectedtypes.declaredBox
import roundtrip.reflectedtypes.defaultType
import roundtrip.reflectedtypes.reflectAfter
import roundtrip.reflectedtypes.declaredInCallback
import roundtrip.reflectedtypes.declaredInDefault
import roundtrip.kclassvalues.reflectedLiteral
import roundtrip.kclassvalues.ImportedTyped
import roundtrip.kclassvalues.CollectionKey
import roundtrip.kclassvalues.defaultCollectionKey
import roundtrip.kclassvalues.defaultReifiedKey
import roundtrip.kclassvalues.classifierAfter

private class Box<T>
@ImportedTyped(Map::class) private class MapKey
@CollectionKey private class DefaultMapKey
private inline fun <reified T> forwardedDefault() = defaultType<T>()
private fun <T : CharSequence> boundedType() = typeOf<List<T?>>()
private inline fun <reified R, T : R> dependentBound() = typeOf<List<T>>()
private fun <T : CharSequence> forwardedType() = reflected<List<T?>>()
private fun <T : Comparable<T>> recursiveBound() = reflected<List<T>>()
private class DeclaringClass<out E> { fun element() = typeOf<List<E>>() }
private interface Visitor { fun <V> visit(): KType }
private fun <T> verifyLexicalBinders() {
    fun <U> local() {
        val pair = reflected<Pair<T, U>>()
        check(pair == typeOf<Pair<T, U>>() && pair.arguments[0] != pair.arguments[1])
    }
    local<Int>()
    val visitor: Visitor = object : Visitor {
        val captured = reflected<List<T>>()
        override fun <V> visit(): KType {
            val result = reflected<Pair<T, V>>()
            check(captured.arguments.single() == result.arguments.first())
            return result
        }
    }
    check(visitor.visit<Int>().arguments.first() == typeOf<List<T>>().arguments.single())
}
private class Enclosing<E> {
    fun element() = typeOf<List<E>>()
    inner class Inner { fun sameElement() = typeOf<List<E>>() }
}

class ReflectedTypeTests {
    @TestAttribute fun ordinaryParametersBelongToTheirDeclaration() {
        fun <T> local() = typeOf<List<T>>()
        fun parameter(shape: KType) = shape.arguments.single().type!!.classifier as KTypeParameter
        verifyLexicalBinders<String>()
        val localT = parameter(local<Int>())
        val callbackT = parameter(declaredInCallback<String> { it })
        val stored: (KType) -> KType = { it }
        val defaultT = parameter(declaredInDefault<String>())
        check(localT.name == "T" && localT == parameter(local<String>()))
        check(callbackT == parameter(declaredInCallback<Int>(stored)) && defaultT == parameter(declaredInDefault<Int>()))
        check(localT != callbackT && callbackT != defaultT && localT != defaultT)
        val dependent = dependentBound<Any, String>().arguments.single().type!!.classifier as KTypeParameter
        val upper = dependent.upperBounds.single().classifier as KTypeParameter
        check(upper.name == "R" && upper.isReified && upper.upperBounds.single() == typeOf<Any?>())
        val outer = Enclosing<String>()
        check(outer.element() == outer.Inner().sameElement())
        val element = boundedType<String>().arguments.single().type!!
        val t = element.classifier as KTypeParameter
        check(element.isMarkedNullable && t.name == "T" && !t.isReified)
        check(t.upperBounds.single().classifier == CharSequence::class && t.variance == KVariance.INVARIANT)
        check(t.upperBounds.single() == typeOf<CharSequence>())
        check(reflected<List<CharSequence?>>().arguments.single().type == typeOf<CharSequence?>())
        check(t == boundedType<StringBuilder>().arguments.single().type!!.classifier)
        val forwarded = forwardedType<String>().arguments.single().type!!
        check(forwarded.isMarkedNullable && forwarded.classifier is KTypeParameter && forwarded.classifier != t)
        val recursive = parameter(recursiveBound<String>())
        val nested = parameter(recursive.upperBounds.single())
        check(nested == recursive && nested.upperBounds == recursive.upperBounds)
        val e = DeclaringClass<Any?>().element().arguments.single().type!!
        check(!e.isMarkedNullable)
        val classifier = e.classifier as KTypeParameter
        check(classifier.variance == KVariance.OUT && classifier.upperBounds.single() == typeOf<Any?>())
    }

    @TestAttribute fun nestedTypeSurvivesReifiedLibraryCalls() {
        check(declaredBox() == typeOf<LibraryBox<String>>())
        check(forwardedDefault<String>() == typeOf<List<String>>())
        var calls = 0
        check(reflectAfter<CharSequence> { calls++ } == typeOf<CharSequence>() && calls == 1)
        val direct = typeOf<List<String?>>()
        val imported = reflected<List<String?>>()
        check(listOf("a", "b").reflected() == 2)
        val composed = reflectedList<String>()
        check(direct == imported && direct == composed)
        check(direct == reflectedInLambda<String>()())
        check(direct.toString() == "kotlin.collections.List<kotlin.String?>")
        check(direct.classifier == List::class && !direct.isMarkedNullable)
        // Equality with its own literal alone cannot distinguish a classifier from erased Object storage.
        val keys = mapOf(List::class to "list", Set::class to "set", Map::class to "map", Any::class to "any")
        check(keys.size == 4 && keys[reflectedLiteral<Map<String, Int>>()] == "map")
        check(reflectedLiteral<List<suspend () -> Unit>>() == List::class)
        val suspendType = reflected<List<suspend () -> Unit>>().arguments.single().type!!
        check(suspendType.classifier == null && suspendType.arguments.single().type == typeOf<Unit>())
        check(reflectedLiteral<Array<String>>() == arrayOf("element")::class)
        check(reflectedLiteral<IntArray>() == intArrayOf(42)::class)
        check(classifierAfter<Int> {} == "Int" && defaultCollectionKey() == Map::class)
        check(defaultReifiedKey<Map<String, Int>>() == Map::class)
        check(reflectedLiteral<HashSet<Int>>() == HashSet::class && HashSet::class != Set::class)
        val defaultKey = (DefaultMapKey::class as System.Type).GetCustomAttributes(false).filterIsInstance<CollectionKey>().single()
        check(defaultKey.type == Map::class)
        check(keys[reflected<Set<Int>>().classifier as KClass<*>] == "set")
        val stored = reflected<ArrayList<Int>>().classifier as KClass<*>
        check(stored == ArrayList::class && stored.simpleName == "ArrayList" && stored !in keys)
        val list: Any = ArrayList<Int>()
        check(stored.isInstance(list))
        val map = mapOf(1 to "one")
        check(Map::class.isInstance(map) && !List::class.isInstance(map))
        check(Set::class != Collection::class && Map::class != MutableMap::class)
        val attribute = (MapKey::class as System.Type).GetCustomAttributes(false).filterIsInstance<ImportedTyped>().single()
        check(attribute.type == Map::class)
        val arg = direct.arguments.single()
        check(arg.variance == KVariance.INVARIANT)
        check(arg.type!!.classifier == String::class && arg.type!!.isMarkedNullable)
        check(direct != reflected<List<String>>())
    }

    @TestAttribute fun useSiteProjectionsAndOuterNullabilitySurvive() {
        check(reflectedDefinitelyNonNull<Int?>(42) == (Int::class to typeOf<Int>()))
        check(reflectedLiteralAndType<Int?>() == (Int::class to typeOf<Int?>()))
        check(reflected<Int?>() == typeOf<Int?>())
        val (classifier, qualified) = reflectedDefinitelyNonNull<List<Int?>?>(listOf(1, null))
        check(classifier == List::class)
        check(qualified == typeOf<List<Int?>>())
        check(!qualified.isMarkedNullable && qualified.arguments.single().type == typeOf<Int?>())
        var visits = 0
        val (nullableArray, qualifiedArray) = reflectedArrayAfter<Int?>(42) { visits++ }
        check(visits == 1 && nullableArray == typeOf<Array<Int?>>() && qualifiedArray == typeOf<Array<Int>>())

        val (foreignLiteral, foreign) = reflectedLiteralAndType<System.Collections.Generic.List<*>>()
        check(foreignLiteral != Any::class && foreign.classifier == foreignLiteral)
        val star = reflected<Box<*>?>()
        check(star.isMarkedNullable && star.classifier == Box::class)
        check(star.arguments.single() == KTypeProjection.STAR)
        val covariant = reflected<Box<out String>>().arguments.single()
        val contravariant = reflected<Box<in Int>>().arguments.single()
        check(covariant.variance == KVariance.OUT && covariant.type!!.classifier == String::class)
        check(contravariant.variance == KVariance.IN && contravariant.type!!.classifier == Int::class)
        val function = reflected<(String) -> Int>()
        check(function.classifier == Function1::class)
        check(function.arguments.map { it.type!!.classifier } == listOf(String::class, Int::class))
        val projectedFunction = reflected<Function1<*, Int>>()
        check(projectedFunction.classifier == Function1::class)
        check(projectedFunction.arguments == listOf(KTypeProjection.STAR, KTypeProjection.invariant(typeOf<Int>())))
        check(typeOf<Function1<*, *>>().arguments == listOf(KTypeProjection.STAR, KTypeProjection.STAR))
        val rootLiteral: KClass<*> = Function::class
        check(rootLiteral != Any::class && rootLiteral.qualifiedName == "kotlin.Function")
        check(Function::class.simpleName == "Function" && classifierAfter<Function<*>> {} == "Function")
        check(typeOf<Function<*>>().classifier == rootLiteral && reflected<Function<*>>().classifier == rootLiteral)
        check(rootLiteral.isInstance { value: Int -> value + 1 } && !rootLiteral.isInstance("text"))
        val callable = typeOf<KFunction1<String, Int>>()
        check(callable != function && callable.arguments == function.arguments)
        check(callable.classifier == KFunction1::class && callable.classifier == KFunction::class)
        check(callable.classifier != function.classifier && reflected<KFunction1<String, Int>>() == callable)
        check(reflectAfter<List<KFunction1<String, Int>>> {}.arguments.single().type == callable)
        val suspended = reflected<List<KSuspendFunction1<String, Int>>>().arguments.single().type!!
        check(suspended != callable && suspended.arguments == callable.arguments)
        check(suspended != reflected<List<suspend (String) -> Int>>().arguments.single().type)
    }
}
