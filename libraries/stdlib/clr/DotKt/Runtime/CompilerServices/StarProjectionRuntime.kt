@file:Suppress("UNCHECKED_CAST")

package DotKt.Runtime.CompilerServices

import System.Diagnostics.CodeAnalysis.DynamicDependencyAttribute
import System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes

// Minimal CLR reflection vocabulary for the runtime implementation below. These internal bindings follow the same
// @ClrTypeAlias pattern as the array runtime helpers. They are erased to
// the named BCL types and never become DotKt runtime classifiers of their own.
@kotlin.clr.ClrTypeAlias("System.Reflection.Module")
@PublishedApi
internal interface StarProjectionModule

@kotlin.clr.ClrTypeAlias("System.Reflection.MethodInfo")
@PublishedApi
internal interface StarProjectionMethod {
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "ReturnType")
    val returnType: StarProjectionType

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsVirtual")
    val isVirtual: Boolean

    @kotlin.clr.ClrIntrinsic("GetBaseDefinition")
    fun getBaseDefinition(): StarProjectionMethod

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsStatic")
    val isStatic: Boolean

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Name")
    val name: String

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "DeclaringType")
    val declaringType: StarProjectionType?

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "MetadataToken")
    val metadataToken: Int

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Module")
    val module: StarProjectionModule

    @kotlin.clr.ClrIntrinsic("MakeGenericMethod")
    fun makeGenericMethod(typeArguments: Array<StarProjectionType>): StarProjectionMethod

    @kotlin.clr.ClrIntrinsic("Invoke")
    fun invoke(receiver: Any?, arguments: Array<Any?>): Any?

    @kotlin.clr.ClrIntrinsic("GetGenericArguments")
    fun getGenericArguments(): Array<StarProjectionType>

    @kotlin.clr.ClrIntrinsic("GetParameters")
    fun getParameters(): Array<StarProjectionParameter>
}

@kotlin.clr.ClrTypeAlias("System.Reflection.ConstructorInfo")
@PublishedApi
internal interface StarProjectionConstructor {
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "DeclaringType")
    val declaringType: StarProjectionType?

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "MetadataToken")
    val metadataToken: Int

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Module")
    val module: StarProjectionModule

    @kotlin.clr.ClrIntrinsic("GetParameters")
    fun getParameters(): Array<StarProjectionParameter>

    @kotlin.clr.ClrIntrinsic("Invoke")
    fun invoke(arguments: Array<Any?>): Any?
}

@kotlin.clr.ClrTypeAlias("System.Reflection.BindingFlags")
@kotlin.clr.ClrEnum
internal enum class StarProjectionBindingFlags(value: Int) {
    INSTANCE_PUBLIC_NON_PUBLIC(52),
    DECLARED_INSTANCE_STATIC_PUBLIC_NON_PUBLIC(62),
}

@kotlin.clr.ClrTypeAlias("System.Reflection.ParameterInfo")
@PublishedApi
internal interface StarProjectionParameter {
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "ParameterType")
    val parameterType: StarProjectionType
}

@kotlin.clr.ClrTypeAlias("System.Reflection.FieldInfo")
@PublishedApi
internal interface StarProjectionField {
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Name")
    val name: String

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "DeclaringType")
    val declaringType: StarProjectionType?

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "MetadataToken")
    val metadataToken: Int

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Module")
    val module: StarProjectionModule

    @kotlin.clr.ClrIntrinsic("GetValue")
    fun getValue(receiver: Any?): Any?

    @kotlin.clr.ClrIntrinsic("SetValue")
    fun setValue(receiver: Any?, value: Any?)
}

@kotlin.clr.ClrTypeAlias("System.Type")
@PublishedApi
internal interface StarProjectionType {
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsCOMObject")
    val isComObject: Boolean

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsValueType")
    val isValueType: Boolean

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsGenericType")
    val isGenericType: Boolean

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsGenericTypeDefinition")
    val isGenericTypeDefinition: Boolean

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsGenericParameter")
    val isGenericParameter: Boolean

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "GenericParameterPosition")
    val genericParameterPosition: Int

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "DeclaringMethod")
    val declaringMethod: Any?

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsArray")
    val isArray: Boolean

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsSZArray")
    val isSzArray: Boolean

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsByRef")
    val isByRef: Boolean

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "BaseType")
    val baseType: StarProjectionType?

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "FullName")
    val fullName: String?

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Module")
    val module: StarProjectionModule

    @kotlin.clr.ClrIntrinsic("GetGenericTypeDefinition")
    fun getGenericTypeDefinition(): StarProjectionType

    @kotlin.clr.ClrIntrinsic("GetGenericArguments")
    fun getGenericArguments(): Array<StarProjectionType>

    @kotlin.clr.ClrIntrinsic("MakeGenericType")
    fun makeGenericType(typeArguments: Array<StarProjectionType>): StarProjectionType

    @kotlin.clr.ClrIntrinsic("GetGenericParameterConstraints")
    fun getGenericParameterConstraints(): Array<StarProjectionType>

    @kotlin.clr.ClrIntrinsic("GetElementType")
    fun getElementType(): StarProjectionType?

    @kotlin.clr.ClrIntrinsic("GetArrayRank")
    fun getArrayRank(): Int

    @kotlin.clr.ClrIntrinsic("GetMethods")
    fun getMethods(): Array<StarProjectionMethod>

    @kotlin.clr.ClrIntrinsic("GetMethods")
    fun getMethods(flags: StarProjectionBindingFlags): Array<StarProjectionMethod>

    @kotlin.clr.ClrIntrinsic("GetMethod")
    fun functionInvoke(name: String): StarProjectionMethod?

    @kotlin.clr.ClrIntrinsic("GetConstructors")
    fun getConstructors(flags: StarProjectionBindingFlags): Array<StarProjectionConstructor>

    @kotlin.clr.ClrIntrinsic("GetFields")
    fun getFields(): Array<StarProjectionField>

    @kotlin.clr.ClrIntrinsic("GetInterfaces")
    fun getInterfaces(): Array<StarProjectionType>

    @kotlin.clr.ClrIntrinsic("IsAssignableFrom")
    fun isAssignableFrom(other: StarProjectionType): Boolean
}

@PublishedApi
internal fun starProjectionTypeAcceptsNull(type: StarProjectionType): Boolean =
    !type.isValueType || (type.isGenericType && type.getGenericTypeDefinition().fullName == "System.Nullable`1")

@kotlin.clr.ClrTypeAlias("System.Reflection.TargetInvocationException")
@PublishedApi
internal open class StarProjectionInvocationException : Throwable() {
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "InnerException")
    val innerException: Throwable? get() = null
}

@kotlin.clr.ClrTypeAlias("System.Delegate")
@PublishedApi
internal interface StarProjectionDelegate {
    @kotlin.clr.ClrIntrinsic("DynamicInvoke")
    fun dynamicInvoke(arguments: Array<Any?>): Any?
}

@kotlin.clr.ClrIntrinsic("GetType")
internal fun Any.starProjectionRuntimeType(): StarProjectionType = TODO("clr binding should be implemented")

// CLR generics are reified, so an arbitrary foreign G<X> has no nominal type that can represent Kotlin's G<*>.
// bir2cir keeps the value itself (no wrapper) and calls this runtime only for classifier tests/casts and member
// dispatch through that existential view. The compiler supplies the exact open declaring type and metadata token;
// this code never resolves an overload by source name.
@PublishedApi
internal fun starProjectionIsInstance(value: Any?, openGenericType: StarProjectionType,
    preferredView: StarProjectionType?): Boolean =
    value != null && starProjectionClosedView(value.starProjectionRuntimeType(), openGenericType, preferredView) != null

@PublishedApi
internal fun starProjectionCast(value: Any?, openGenericType: StarProjectionType,
    preferredView: StarProjectionType?): Any {
    if (value != null && starProjectionClosedView(value.starProjectionRuntimeType(), openGenericType, preferredView) != null) return value
    throw ClassCastException("Value is not an instance of " + openGenericType.fullName)
}

@PublishedApi
internal fun starProjectionSafeCast(value: Any?, openGenericType: StarProjectionType,
    preferredView: StarProjectionType?): Any? =
    if (value != null && starProjectionClosedView(value.starProjectionRuntimeType(), openGenericType, preferredView) != null) value else null

// String, arrays and dictionary storage have CLR enumerators without Kotlin Iterable membership.
// Declaration-owned Kotlin identities are checked before this foreign-storage policy, so a map that
// explicitly implements Kotlin Iterable still has its declared identity.
private fun foreignKotlinIterable(value: Any?, dictionary: StarProjectionType, readOnlyDictionary: StarProjectionType,
    set: StarProjectionType, readOnlySet: StarProjectionType, list: StarProjectionType,
    genericList: StarProjectionType, readOnlyList: StarProjectionType): Boolean {
    if (value == null) return true
    if (value !is kotlin.collections.ClrRawEnumerable || value is String) return false
    val type = value.starProjectionRuntimeType()
    if (type.isArray) return false
    // Independent List/Set contracts still grant iteration when the object also implements a dictionary.
    if (starProjectionHasView(type, list) || starProjectionHasView(type, genericList)
        || starProjectionHasView(type, readOnlyList) || starProjectionHasView(type, set)
        || starProjectionHasView(type, readOnlySet)) return true
    return value !is kotlin.collections.ClrRawDictionary
        && !starProjectionHasView(type, dictionary) && !starProjectionHasView(type, readOnlyDictionary)
}

// bir2cir supplies a trusted Kotlin map-only class alias's exact storage definition. Interfaces
// inherited from that storage remain operational faces, while a foreign subtype can introduce a
// genuinely additional closed List/Set contract. Element-type guesses cannot make this distinction.
@PublishedApi
internal fun kotlinCollectionStorageMatches(value: Any?, witness: Int, storage: StarProjectionType,
    list: StarProjectionType, genericList: StarProjectionType, readOnlyList: StarProjectionType,
    set: StarProjectionType, readOnlySet: StarProjectionType): Boolean {
    if (value == null || value is KotlinIterableClassifier) return true
    when (witness and -2) {
        2, 4, 6, 8, 14, 16 -> {}
        else -> return true
    }
    val type = value.starProjectionRuntimeType()
    val storageView = starProjectionClosedView(type, storage) ?: return true
    if (type == storageView) return false
    val storageFaces = storageView.getInterfaces()
    for (face in type.getInterfaces()) {
        val definition = if (face.isGenericType) face.getGenericTypeDefinition() else face
        val mutableList = definition == list || definition == genericList
        val readableList = mutableList || definition == readOnlyList
        val eligible = when (witness and -2) {
            6 -> readableList
            8 -> mutableList
            4 -> mutableList || definition == set
            else -> readableList || definition == set || definition == readOnlySet
        }
        if (!eligible) continue
        var inherited = false
        for (storageFace in storageFaces) {
            if (face == storageFace) { inherited = true; break }
        }
        if (!inherited) return true
    }
    return false
}

@PublishedApi
internal fun kotlinCollectionStorageCastCandidate(value: Any?, witness: Int, storage: StarProjectionType,
    list: StarProjectionType, genericList: StarProjectionType, readOnlyList: StarProjectionType,
    set: StarProjectionType, readOnlySet: StarProjectionType): Any? {
    if (!kotlinCollectionStorageMatches(value, witness, storage, list, genericList, readOnlyList, set, readOnlySet))
        throw ClassCastException("Value is not an instance of the requested Kotlin collection classifier")
    return value
}

// Operational storage faces do not grant Kotlin mutability. This predicate is separate from the physical type
// test: an erased reified target may be object, which would accept even an ineligible sentinel object.
@PublishedApi
internal fun kotlinCollectionMatches(candidate: Any?, witness: Int, dictionary: StarProjectionType,
    readOnlyDictionary: StarProjectionType, set: StarProjectionType, readOnlySet: StarProjectionType,
    list: StarProjectionType, genericList: StarProjectionType, readOnlyList: StarProjectionType,
    collection: StarProjectionType, readOnlyCollection: StarProjectionType): Boolean {
    val value = kotlinCollectionSourceValue(candidate, witness)
    // An opaque Object carrier no longer supplies a native checked cast's null rejection.
    // The source witness owns nullability for both membership tests and checked casts.
    if (value == null) return (witness and 1) != 0
    if ((witness and -2) == 18 || (witness and -2) == 20) {
        if (value is KotlinMapDefaultSlots)
            return (witness and -2) == 18 || value is KotlinMutableMapSlots
        return value is kotlin.collections.ClrRawDictionary || starProjectionHasView(value.starProjectionRuntimeType(), dictionary)
    }
    if (value !is KotlinIterableClassifier) return when (witness and -2) {
        14, 16 -> foreignKotlinIterable(value, dictionary, readOnlyDictionary, set, readOnlySet,
            list, genericList, readOnlyList)
        // A reified star target may have become object by the physical test. The witness must
        // retain the actual family, not merely iteration eligibility or an erased object test.
        2, 4 -> value == null || (foreignKotlinIterable(value, dictionary, readOnlyDictionary, set, readOnlySet,
            list, genericList, readOnlyList) && starProjectionKotlinCollectionIsInstance(value,
                if ((witness and -2) == 2) 0 else 5,
                if ((witness and -2) == 2) readOnlyCollection else collection, collection))
        10, 12 -> value == null || starProjectionKotlinCollectionIsInstance(value,
            if ((witness and -2) == 10) 1 else 2,
            if ((witness and -2) == 10) readOnlySet else set, set)
        6, 8 -> value == null || (foreignKotlinIterable(value, dictionary, readOnlyDictionary, set, readOnlySet,
            list, genericList, readOnlyList) && starProjectionKotlinCollectionIsInstance(value,
                if ((witness and -2) == 6) 3 else 4,
                if ((witness and -2) == 6) readOnlyList else genericList, genericList))
        else -> true
    }
    // bir2cir supplies KotlinTypeWitness: low bit is nullability; the remaining code is nominal identity.
    return when (witness and -2) {
        2 -> value is KotlinCollectionClassifier
        4 -> value is KotlinMutableCollectionClassifier
        6 -> value is KotlinListClassifier
        8 -> value is KotlinMutableListClassifier
        10 -> value is KotlinSetClassifier
        12 -> value is KotlinMutableSetClassifier
        14 -> true
        16 -> value is KotlinMutableIterableClassifier
        else -> true
    }
}

@PublishedApi
internal fun kotlinCollectionCastCandidate(candidate: Any?, witness: Int, dictionary: StarProjectionType,
    readOnlyDictionary: StarProjectionType, set: StarProjectionType, readOnlySet: StarProjectionType,
    list: StarProjectionType, genericList: StarProjectionType, readOnlyList: StarProjectionType,
    collection: StarProjectionType, readOnlyCollection: StarProjectionType): Any? {
    val value = kotlinCollectionSourceValue(candidate, witness)
    if (value == null && (witness and 1) == 0)
        throw NullPointerException("null cannot be cast to a non-null type")
    if (!kotlinCollectionMatches(value, witness, dictionary, readOnlyDictionary, set, readOnlySet,
            list, genericList, readOnlyList, collection, readOnlyCollection))
        throw ClassCastException("Value is not an instance of the requested Kotlin collection classifier")
    return value
}

@kotlin.clr.ClrIntrinsic("DotKt.Runtime.CompilerServices.CollectionNativeViews.Source")
private fun collectionSourceValue(value: Any?): Any? = error("CLR binding")

@PublishedApi
internal fun kotlinCollectionSourceValue(value: Any?, witness: Int): Any? =
    if ((witness and -2) == 0) value else collectionSourceValue(value)

@kotlin.clr.ClrTypeAlias("System.Collections.IList")
private interface StarProjectionRawList {
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Count") val count: Int
    @kotlin.clr.ClrIntrinsic("get_Item") fun get(index: Int): Any?
    @kotlin.clr.ClrIntrinsic("set_Item") fun set(index: Int, element: Any?)
    @kotlin.clr.ClrIntrinsic("Insert") fun insert(index: Int, element: Any?)
    @kotlin.clr.ClrIntrinsic("Add") fun add(element: Any?): Int
    @kotlin.clr.ClrIntrinsic("RemoveAt") fun removeAt(index: Int)
}

@kotlin.clr.ClrTypeAlias("System.Collections.ICollection")
private interface StarProjectionRawCollection {
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Count") val count: Int
}

// Collection/Set/List use overlapping BCL faces for member dispatch, so their Kotlin classifier is a composite physical
// fact. KotlinCollectionClassifierLowering supplies the eligibility guard before this physical test,
// including on the cast operand consumed by smart-cast member lowering. Do not repeat a dictionary
// exclusion here: a dictionary can have an independent List/Set contract that grants Collection.
// Emitted Kotlin identities and the actual generic CLR faces select the narrower physical classifier.
@PublishedApi
internal fun starProjectionKotlinCollectionIsInstance(
    candidate: Any?,
    kind: Int,
    firstOpenType: StarProjectionType,
    secondOpenType: StarProjectionType,
): Boolean {
    val value = collectionSourceValue(candidate)
    if (value == null) return false
    if (kind == 6 || kind == 7) {
        if (value is KotlinMapDefaultSlots) return kind == 6 || value is KotlinMutableMapSlots
        return value is kotlin.collections.ClrRawDictionary || starProjectionHasView(value.starProjectionRuntimeType(), firstOpenType)
    }
    if (kind == 2 && value is KotlinMutableSetClassifier) return true
    if (kind == 1 && value is KotlinSetClassifier) return true
    if (kind == 0 && value is KotlinCollectionClassifier) return true
    if (kind == 3 && value is KotlinListClassifier) return true
    if (kind == 4 && value is KotlinMutableListClassifier) return true
    if (kind == 5 && value is KotlinMutableCollectionClassifier) return true
    if ((kind == 0 || kind == 5) && value is StarProjectionRawCollection) return true
    if ((kind == 3 || kind == 4) && value is StarProjectionRawList) return true
    val runtimeType = value.starProjectionRuntimeType()
    return starProjectionHasView(runtimeType, firstOpenType) || starProjectionHasView(runtimeType, secondOpenType)
}

@PublishedApi
internal fun starProjectionKotlinNullableCollectionIsInstance(
    value: Any?,
    kind: Int,
    firstOpenType: StarProjectionType,
    secondOpenType: StarProjectionType,
): Boolean = value == null || starProjectionKotlinCollectionIsInstance(value, kind, firstOpenType, secondOpenType)

@PublishedApi
internal fun starProjectionKotlinCollectionCast(
    candidate: Any?,
    kind: Int,
    firstOpenType: StarProjectionType,
    secondOpenType: StarProjectionType,
): Any {
    val value = collectionSourceValue(candidate)
    if (starProjectionKotlinCollectionIsInstance(value, kind, firstOpenType, secondOpenType)) return value!!
    throw ClassCastException("Value is not an instance of the requested Kotlin collection classifier")
}

@PublishedApi
internal fun starProjectionKotlinCollectionSafeCast(
    candidate: Any?,
    kind: Int,
    firstOpenType: StarProjectionType,
    secondOpenType: StarProjectionType,
): Any? {
    val value = collectionSourceValue(candidate)
    return if (starProjectionKotlinCollectionIsInstance(value, kind, firstOpenType, secondOpenType)) value else null
}

@PublishedApi
internal fun starProjectionKotlinNullableCollectionCast(
    value: Any?,
    kind: Int,
    firstOpenType: StarProjectionType,
    secondOpenType: StarProjectionType,
): Any? = if (value == null) null else starProjectionKotlinCollectionCast(value, kind, firstOpenType, secondOpenType)

@PublishedApi
internal fun starProjectionCloneValue(value: Any): Any = starProjectionCloneValueIntrinsic(value)

@kotlin.clr.ClrIntrinsic("System.Runtime.CompilerServices.RuntimeHelpers.GetObjectValue")
private fun starProjectionCloneValueIntrinsic(value: Any): Any = TODO("clr binding should be implemented")

@PublishedApi
internal fun starProjectionInvoke(
    receiver: Any,
    openGenericType: StarProjectionType,
    closedViewHint: StarProjectionType?,
    metadataToken: Int,
    memberName: String,
    methodArity: Int,
    parameterTypeKeys: Array<String>,
    methodTypeArguments: Array<StarProjectionType>,
    arguments: Array<Any?>,
): Any? {
    val closedOwner = starProjectionClosedView(receiver.starProjectionRuntimeType(), openGenericType, closedViewHint)
        ?: throw ClassCastException("Value is not an instance of " + openGenericType.fullName)
    // Resolve against the runtime OPEN definition first. Its signature still contains owner type parameters, so the
    // compile-time declaration key remains comparable even when the receiver is G<String>. The chosen open member's
    // runtime token then maps one-to-one to its substituted MethodInfo on the closed receiver view. This also prevents
    // a ref.dll token that happens to identify a DIFFERENT implementation member from being accepted accidentally.
    val openMethod = starProjectionOpenMethod(openGenericType, metadataToken, memberName,
        methodArity, parameterTypeKeys)
    var target: StarProjectionMethod? = null
    for (candidate in closedOwner.getMethods()) {
        if (candidate.metadataToken == openMethod.metadataToken && candidate.module == openMethod.module) {
            target = candidate
            break
        }
    }
    var method = target ?: throw IllegalStateException(
        "Missing star-projection member " + openGenericType.fullName + " token " + metadataToken
    )
    if (methodTypeArguments.size != 0) method = method.makeGenericMethod(methodTypeArguments)
    try {
        return method.invoke(receiver, arguments)
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

// An alias instance body has a selected static implementation with a receiver parameter. Its receiver-dependent
// method slots must close over the actual CLR view, not the source projection's nominal approximation. All other
// slots retain the compiler-authored arguments. The selected declaration never depends on argument values.
@PublishedApi
internal fun starProjectionInvokeStaticHelper(
    declaringType: StarProjectionType,
    metadataToken: Int,
    memberName: String,
    parameterTypeKeys: Array<String>,
    authoredTypeArguments: Array<StarProjectionType>,
    receiverIndex: Int,
    arguments: Array<Any?>,
): Any? {
    val method = starProjectionOpenMethod(declaringType, metadataToken, memberName,
        authoredTypeArguments.size, parameterTypeKeys)
    val parameters = method.getParameters()
    if (!method.isStatic || parameters.size != arguments.size)
        throw IllegalStateException("Projected helper declaration does not match its call")
    val receiver = arguments[receiverIndex] ?: throw NullPointerException("Projected helper receiver is null")
    val inferred = arrayOfNulls<StarProjectionType>(authoredTypeArguments.size)
    starProjectionBindConstructionSlots(parameters[receiverIndex].parameterType,
        receiver.starProjectionRuntimeType(), inferred, true)
    val closedArguments = Array<StarProjectionType>(authoredTypeArguments.size) { slot ->
        inferred[slot] ?: authoredTypeArguments[slot]
    }
    val target = if (closedArguments.isEmpty()) method else method.makeGenericMethod(closedArguments)
    try {
        return target.invoke(null, arguments)
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

@PublishedApi
internal fun starProjectionInvokeStaticHelperUnit(
    declaringType: StarProjectionType,
    metadataToken: Int,
    memberName: String,
    parameterTypeKeys: Array<String>,
    authoredTypeArguments: Array<StarProjectionType>,
    receiverIndex: Int,
    arguments: Array<Any?>,
) {
    starProjectionInvokeStaticHelper(declaringType, metadataToken, memberName, parameterTypeKeys,
        authoredTypeArguments, receiverIndex, arguments)
}

// Only the listed method slots lost their joint CLR proof in projected storage.
// Resolve the declaration before looking at any value; operands supply type
// arguments, never a different overload. The caller evaluates each operand once.
@PublishedApi
internal fun starProjectionInvokeIntersection(
    receiver: Any?, declaringType: StarProjectionType, metadataToken: Int, memberName: String,
    parameterTypeKeys: Array<String>, authored: Array<StarProjectionType>, slots: IntArray, facets: Array<StarProjectionType>,
    arguments: Array<Any?>, captureOwners: Array<StarProjectionType>?, capturePlan: IntArray?,
): Any? {
    val target = starProjectionCloseIntersection(declaringType, metadataToken, memberName, parameterTypeKeys,
        authored, slots, facets, arguments, null, captureOwners, capturePlan)
    // MethodInfo.Invoke would silently substitute default(T) for a null value-type argument.
    if (null in arguments) {
        val parameters = target.getParameters()
        for (index in arguments.indices)
            if (arguments[index] == null) requireClosedNullParameter(parameters[index].parameterType)
    }
    try {
        return target.invoke(receiver, arguments)
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

private fun starProjectionCloseIntersection(
    declaringType: StarProjectionType, metadataToken: Int, memberName: String,
    parameterTypeKeys: Array<String>, authored: Array<StarProjectionType>, slots: IntArray, facets: Array<StarProjectionType>,
    arguments: Array<Any?>, physicalSlots: Array<StarProjectionType?>?,
    captureOwners: Array<StarProjectionType>?, capturePlan: IntArray?,
): StarProjectionMethod {
    val open = if (declaringType.isGenericType) declaringType.getGenericTypeDefinition() else declaringType
    // A local lexical super forwarder has a compiler-allocated unique name,
    // but no metadata token at the point the call is lowered.
    val flags = StarProjectionBindingFlags.DECLARED_INSTANCE_STATIC_PUBLIC_NON_PUBLIC
    val definition = if (metadataToken == 0) open.getMethods(flags).single {
        it.name == memberName && it.getGenericArguments().size == authored.size
    } else starProjectionOpenMethod(open, metadataToken, memberName, authored.size, parameterTypeKeys, true)
    var selected = definition
    if (open != declaringType) {
        var closed: StarProjectionMethod? = null
        for (candidate in declaringType.getMethods(flags)) {
            if (candidate.module == definition.module && candidate.metadataToken == definition.metadataToken) {
                closed = candidate
                break
            }
        }
        selected = closed ?: throw IllegalStateException("Missing closed projected method")
    }
    // Captures are exact: an invariant IKey<string> fixes its method slot to
    // string. Only slots still missing an intersection proof can be widened.
    val captured = starProjectionCollectCaptures(authored.size, arguments, captureOwners, capturePlan)
    val initial = if (captured == null) authored else Array<StarProjectionType>(authored.size) { captured[it] ?: authored[it] }
    val missing = slots.indices.filter { captured?.get(slots[it]) == null && !facets[it].isAssignableFrom(initial[slots[it]]) }
        .map { slots[it] }.distinct().toIntArray()
    if (missing.isEmpty()) return selected.makeGenericMethod(initial)
    val parameters = selected.getParameters()
    val inferred = arrayOfNulls<StarProjectionType>(authored.size)
    val exact = BooleanArray(authored.size)
    for (i in arguments.indices) {
        val storage = physicalSlots?.get(i)
        val actual = storage ?: arguments[i]?.starProjectionRuntimeType() ?: continue
        val parameter = parameters[i].parameterType
        val formal = if (parameter.isByRef) parameter.getElementType()!! else parameter
        val direct = storage == null && formal.isGenericParameter && formal.declaringMethod != null
        val fromValue = arrayOfNulls<StarProjectionType>(authored.size)
        starProjectionBindConstructionSlots(formal, actual, fromValue, true, missing)
        for (slot in missing) {
            val next = fromValue[slot] ?: continue
            val previous = inferred[slot]
            inferred[slot] = when {
                previous == null || previous == next -> next
                exact[slot] && (!direct || !previous.isAssignableFrom(next)) ->
                    throw ClassCastException("Incompatible arguments for projected generic method")
                exact[slot] -> previous
                !direct && !next.isAssignableFrom(previous) ->
                    throw ClassCastException("Incompatible arguments for projected generic method")
                !direct -> next
                else -> {
                    var common: StarProjectionType? = previous
                    while (common != null && !common.isAssignableFrom(next)) common = common.baseType
                    common ?: throw ClassCastException("No shared CLR class for projected generic method")
                }
            }
            if (!direct) exact[slot] = true
        }
    }
    val types = Array<StarProjectionType>(authored.size) { inferred[it] ?: initial[it] }
    // Direct values may have no common *class* satisfying an interface-only
    // native contract. A declared interface proof works even with no operands.
    // Never widen invariant operand evidence (e.g. a native ref or List<T>).
    val genericParameters = selected.getGenericArguments()
    // A parameter constrained by another parameter supplies a lower bound
    // for that other slot. In M<X,Y> where Y : X, X must admit both its own
    // direct operands and the chosen Y, not just the first observed X value.
    // Invariant/ref witnesses and unaffected authored slots cannot be widened.
    repeat(genericParameters.size) {
        for (child in genericParameters.indices) {
            for (bound in genericParameters[child].getGenericParameterConstraints()) {
                if (!bound.isGenericParameter || bound.declaringMethod == null) continue
                val parent = bound.genericParameterPosition
                if (parent !in missing || exact[parent] || types[parent].isAssignableFrom(types[child])) continue
                var common: StarProjectionType? = types[parent]
                while (common != null && !common.isAssignableFrom(types[child])) common = common.baseType
                if (common != null) types[parent] = common
            }
        }
    }
    for (slot in missing) {
        if (exact[slot]) continue
        val constraints = genericParameters[slot].getGenericParameterConstraints().map { bound ->
            if (bound.isGenericParameter && bound.declaringMethod != null) types[bound.genericParameterPosition] else bound
        }
        if (constraints.all { it.isAssignableFrom(types[slot]) }) continue
        val available = slots.indices.filter { slots[it] == slot }.map { facets[it] }
        // A supplied derived interface can itself satisfy several otherwise
        // unrelated required interfaces; it need not occur in the constraint list.
        val common = (available + constraints).distinct().firstOrNull { candidate ->
            constraints.all { it.isAssignableFrom(candidate) } && available.any { candidate.isAssignableFrom(it) }
        }
        if (common != null) types[slot] = common
    }
    return selected.makeGenericMethod(types)
}

private fun starProjectionUsesMethodSlot(type: StarProjectionType, slots: IntArray): Boolean {
    if (type.isGenericParameter)
        return type.declaringMethod != null && type.genericParameterPosition in slots
    if (type.isArray || type.isByRef) return starProjectionUsesMethodSlot(type.getElementType()!!, slots)
    return type.isGenericType && type.getGenericArguments().any { starProjectionUsesMethodSlot(it, slots) }
}

// Only the stateless adapter constructor is reflected. User ref/out locations
// and byref-like operands never enter a reflection argument array.
@PublishedApi
internal fun starProjectionIntersectionAdapter(
    adapter: StarProjectionType, declaringType: StarProjectionType, metadataToken: Int, memberName: String,
    parameterTypeKeys: Array<String>, authored: Array<StarProjectionType>, slots: IntArray, facets: Array<StarProjectionType>,
    arguments: Array<Any?>, physicalSlots: Array<StarProjectionType?>,
    captureOwners: Array<StarProjectionType>?, capturePlan: IntArray?, scalarNulls: IntArray?,
): Any? {
    val method = if (slots.isEmpty() && scalarNulls == null) {
        // The adapter already calls the selected MethodDef. A capture fixes its type arguments
        // directly; only intersection proofs or a null-parameter check need the method itself.
        val captured = starProjectionCollectCaptures(authored.size, arguments, captureOwners, capturePlan)
        if (captured == null) authored else Array<StarProjectionType>(authored.size) { captured[it] ?: authored[it] }
    } else {
        val selected = starProjectionCloseIntersection(declaringType, metadataToken, memberName, parameterTypeKeys,
            authored, slots, facets, arguments, physicalSlots, captureOwners, capturePlan)
        if (scalarNulls != null) {
            val parameters = selected.getParameters()
            for (index in scalarNulls) {
                requireClosedNullParameter(parameters[index].parameterType)
            }
        }
        selected.getGenericArguments()
    }
    val owner = declaringType.getGenericArguments()
    val frame = Array<StarProjectionType>(owner.size + method.size) {
        if (it < owner.size) owner[it] else method[it - owner.size]
    }
    return adapter.makeGenericType(frame).getConstructors(StarProjectionBindingFlags.INSTANCE_PUBLIC_NON_PUBLIC)
        .single().invoke(emptyArray<Any?>())
}

private fun requireClosedNullParameter(type: StarProjectionType) {
    if (!starProjectionTypeAcceptsNull(type))
        throw ClassCastException("Null cannot be passed to the closed CLR parameter")
}

@PublishedApi
internal fun starProjectionInvokeIntersectionUnit(
    receiver: Any?, declaringType: StarProjectionType, metadataToken: Int, memberName: String,
    parameterTypeKeys: Array<String>, authored: Array<StarProjectionType>, slots: IntArray, facets: Array<StarProjectionType>,
    arguments: Array<Any?>, captureOwners: Array<StarProjectionType>?, capturePlan: IntArray?,
) {
    starProjectionInvokeIntersection(receiver, declaringType, metadataToken, memberName, parameterTypeKeys, authored, slots, facets,
        arguments, captureOwners, capturePlan)
}

private fun starProjectionBindCapture(inferred: Array<StarProjectionType?>, argument: Any?, owner: StarProjectionType,
    position: Int, slot: Int, nullableSlot: Int) {
    // Native class tokens represent T directly; other values expose their
    // declared construction, not necessarily their own TypeDef's arguments.
    val actual = if (argument is StarProjectionType && (RepresentedTypeConstruction::class as StarProjectionType).isAssignableFrom(owner)) representedClassStorage(argument)
        else if (argument == null) null
        else starProjectionClosedView(argument.starProjectionRuntimeType(), owner)?.getGenericArguments()?.get(position)
    if (actual == null) return
    val previous = inferred[slot]
    if (previous != null && previous != actual) throw IllegalStateException("Conflicting projected declaration type argument")
    inferred[slot] = actual
    if (nullableSlot >= 0) inferred[nullableSlot] = if (actual.isValueType) Any::class as StarProjectionType else actual
}

private fun starProjectionCollectCaptures(arity: Int, arguments: Array<Any?>,
    owners: Array<StarProjectionType>?, coordinates: IntArray?): Array<StarProjectionType?>? {
    if (owners == null) return null
    val plan = coordinates!!
    val found = arrayOfNulls<StarProjectionType>(arity)
    // Rows are sorted by the compiler: nominal, observed storage, then
    // constructed storage. Only a non-null witness fixes the rank of a slot.
    // Values at the same rank must still agree on its physical construction.
    val ranks = if (plan[4] != plan[plan.size - 1]) IntArray(arity) else null
    for (i in owners.indices) {
        val row = 5 * i
        val slot = plan[row + 2]
        val rank = plan[row + 4]
        if (ranks != null && found[slot] != null && ranks[slot] != rank) continue
        starProjectionBindCapture(found, arguments[plan[row]], owners[i], plan[row + 1], slot, plan[row + 3])
        if (ranks != null && found[slot] != null) ranks[slot] = rank
    }
    return found
}

// A captured invocation carries explicit argument witnesses and method-slot ownership. Other slots retain the
// compiler-authored type arguments, even if variance permits a witness to expose a different physical view.
@PublishedApi
internal fun starProjectionInvokeCapturedHelper(
    declaringType: StarProjectionType,
    metadataToken: Int,
    memberName: String,
    parameterTypeKeys: Array<String>,
    authoredTypeArguments: Array<StarProjectionType>,
    capturedOwners: Array<StarProjectionType>?,
    capturePlan: IntArray?,
    arguments: Array<Any?>,
): Any? {
    val method = starProjectionOpenMethod(declaringType, metadataToken, memberName,
        authoredTypeArguments.size, parameterTypeKeys)
    val parameters = method.getParameters()
    if (!method.isStatic || parameters.size != arguments.size)
        throw IllegalStateException("Projected helper declaration does not match its call")
    val inferred = starProjectionCollectCaptures(authoredTypeArguments.size, arguments, capturedOwners, capturePlan)
    val closedArguments = if (inferred == null) authoredTypeArguments else Array<StarProjectionType>(authoredTypeArguments.size) { slot ->
        inferred[slot] ?: authoredTypeArguments[slot]
    }
    val target = if (closedArguments.isEmpty()) method else method.makeGenericMethod(closedArguments)
    try {
        return target.invoke(null, arguments)
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

@PublishedApi
internal fun starProjectionInvokeCapturedHelperUnit(
    declaringType: StarProjectionType,
    metadataToken: Int,
    memberName: String,
    parameterTypeKeys: Array<String>,
    authoredTypeArguments: Array<StarProjectionType>,
    capturedOwners: Array<StarProjectionType>?,
    capturePlan: IntArray?,
    arguments: Array<Any?>,
) {
    starProjectionInvokeCapturedHelper(declaringType, metadataToken, memberName, parameterTypeKeys,
        authoredTypeArguments, capturedOwners, capturePlan, arguments)
}

// A boxed generic value receiver must be written back even when its method throws. Keep the invoke result separate
// so bir2cir can publish the mutated box before consuming (and possibly rethrowing) the result. Foreign-star
// ref/out and ref-return signatures are refused before this runtime because object[] cannot preserve their aliasing.
@PublishedApi
internal class StarProjectionInvocationOutcome(
    @PublishedApi internal val value: Any?,
    @PublishedApi internal val failure: Throwable?,
)

@PublishedApi
internal fun starProjectionInvokeCaptured(
    receiver: Any,
    openGenericType: StarProjectionType,
    closedViewHint: StarProjectionType?,
    metadataToken: Int,
    memberName: String,
    methodArity: Int,
    parameterTypeKeys: Array<String>,
    methodTypeArguments: Array<StarProjectionType>,
    arguments: Array<Any?>,
): StarProjectionInvocationOutcome = try {
    StarProjectionInvocationOutcome(
        starProjectionInvoke(receiver, openGenericType, closedViewHint, metadataToken, memberName, methodArity,
            parameterTypeKeys, methodTypeArguments, arguments),
        null,
    )
} catch (failure: Throwable) {
    StarProjectionInvocationOutcome(null, failure)
}

@PublishedApi
internal fun starProjectionInvocationValue(outcome: StarProjectionInvocationOutcome): Any? {
    if (outcome.failure != null) throw outcome.failure
    return outcome.value
}

@PublishedApi
internal fun starProjectionInvocationUnit(outcome: StarProjectionInvocationOutcome) {
    if (outcome.failure != null) throw outcome.failure
}

@PublishedApi
internal fun starProjectionInvokeUnit(
    receiver: Any,
    openGenericType: StarProjectionType,
    closedViewHint: StarProjectionType?,
    metadataToken: Int,
    memberName: String,
    methodArity: Int,
    parameterTypeKeys: Array<String>,
    methodTypeArguments: Array<StarProjectionType>,
    arguments: Array<Any?>,
) {
    starProjectionInvoke(receiver, openGenericType, closedViewHint, metadataToken, memberName, methodArity,
        parameterTypeKeys, methodTypeArguments, arguments)
}

// A member result can itself be a delegate whose closed generic signature contains the hidden owner argument.
// bir2cir wraps it in a statically typed Kotlin-facing closure; only this boundary sees the opaque CLR delegate.
@PublishedApi
internal fun starProjectionInvokeDelegate(receiver: Any?, arguments: Array<Any?>): Any? = try {
    (receiver as StarProjectionDelegate).dynamicInvoke(arguments)
} catch (failure: StarProjectionInvocationException) {
    throw (failure.innerException ?: failure)
}

// CLR has no syntax for constructing G<Capture> when the capture arrives through a Kotlin G<*> value. The compiler
// supplies the exact open constructor descriptor and fallback bounds; this helper recovers only the hidden closed
// owner arguments from the runtime generic witnesses carried by the constructor arguments, closes that exact owner,
// and invokes the already-selected constructor. It never selects an overload from argument values.
@PublishedApi
internal fun starProjectionConstruct(
    openGenericType: StarProjectionType,
    parameterTypeKeys: Array<String>,
    fallbackTypeArguments: Array<StarProjectionType>,
    arguments: Array<Any?>,
): Any? {
    val openConstructor = starProjectionOpenConstructor(openGenericType, parameterTypeKeys)
    val parameters = openConstructor.getParameters()
    if (parameters.size != arguments.size)
        throw IllegalStateException("Projected constructor argument count changed")
    val ownerParameters = openGenericType.getGenericArguments()
    if (ownerParameters.size != fallbackTypeArguments.size)
        throw IllegalStateException("Projected constructor owner arity changed")
    val inferred = arrayOfNulls<StarProjectionType>(ownerParameters.size)
    var index = 0
    while (index < parameters.size) {
        val argument = arguments[index]
        if (argument != null)
            starProjectionBindConstructionSlots(parameters[index].parameterType,
                argument.starProjectionRuntimeType(), inferred)
        index++
    }
    val closedArguments = Array<StarProjectionType>(ownerParameters.size) { slot ->
        inferred[slot] ?: fallbackTypeArguments[slot]
    }
    val closedOwner = openGenericType.makeGenericType(closedArguments)
    var closedConstructor: StarProjectionConstructor? = null
    for (candidate in closedOwner.getConstructors(StarProjectionBindingFlags.INSTANCE_PUBLIC_NON_PUBLIC)) {
        if (candidate.metadataToken == openConstructor.metadataToken
            && candidate.module == openConstructor.module) {
            if (closedConstructor != null)
                throw IllegalStateException("Ambiguous closed projected constructor")
            closedConstructor = candidate
        }
    }
    val target = closedConstructor ?: throw IllegalStateException("Missing closed projected constructor")
    try {
        return target.invoke(arguments)
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

private fun starProjectionOpenConstructor(
    openGenericType: StarProjectionType,
    parameterTypeKeys: Array<String>,
): StarProjectionConstructor {
    var match: StarProjectionConstructor? = null
    for (candidate in openGenericType.getConstructors(StarProjectionBindingFlags.INSTANCE_PUBLIC_NON_PUBLIC)) {
        if (!starProjectionDeclaresOn(candidate.declaringType, openGenericType)) continue
        val parameters = candidate.getParameters()
        if (parameters.size != parameterTypeKeys.size) continue
        var matches = true
        var index = 0
        while (index < parameters.size) {
            if (starProjectionProjectedConstructorTypeKey(parameters[index].parameterType)
                != parameterTypeKeys[index]) {
                matches = false
                break
            }
            index++
        }
        if (!matches) continue
        if (match != null) throw IllegalStateException(
            "Ambiguous projected constructor " + openGenericType.fullName
        )
        match = candidate
    }
    return match ?: throw IllegalStateException("Missing projected constructor " + openGenericType.fullName)
}

private fun starProjectionBindConstructionSlots(
    declaration: StarProjectionType,
    actual: StarProjectionType,
    bindings: Array<StarProjectionType?>,
    methodSlots: Boolean = false,
    allowedMethodSlots: IntArray? = null,
) {
    // A concrete sibling (e.g. ITag<Int>) can have several runtime views.
    // It cannot bind a requested method slot, so never choose a view for it.
    if (allowedMethodSlots != null && !starProjectionUsesMethodSlot(declaration, allowedMethodSlots)) return
    if (declaration.isGenericParameter && (declaration.declaringMethod != null) == methodSlots) {
        val slot = declaration.genericParameterPosition
        val previous = bindings[slot]
        if (previous != null && previous != actual)
            throw IllegalStateException("Conflicting projected declaration type argument")
        bindings[slot] = actual
        return
    }
    if (declaration.isArray) {
        if (actual.isArray && declaration.isSzArray == actual.isSzArray
            && declaration.getArrayRank() == actual.getArrayRank())
            starProjectionBindConstructionSlots(declaration.getElementType()!!, actual.getElementType()!!,
                bindings, methodSlots, allowedMethodSlots)
        return
    }
    if (!declaration.isGenericType) return
    val openDeclaration = if (declaration.isGenericTypeDefinition) declaration
        else declaration.getGenericTypeDefinition()
    val actualView = starProjectionClosedView(actual, openDeclaration) ?: return
    val declarationArguments = declaration.getGenericArguments()
    val actualArguments = actualView.getGenericArguments()
    if (declarationArguments.size != actualArguments.size) return
    var index = 0
    while (index < declarationArguments.size) {
        starProjectionBindConstructionSlots(declarationArguments[index], actualArguments[index], bindings,
            methodSlots, allowedMethodSlots)
        index++
    }
}

private fun starProjectionProjectedConstructorTypeKey(type: StarProjectionType): String {
    if (type.isGenericParameter)
        return (if (type.declaringMethod == null) "t" else "m") + type.genericParameterPosition
    if (type.isByRef) return "r[" + starProjectionProjectedConstructorTypeKey(type.getElementType()!!) + "]"
    if (type.isArray)
        return "a" + (if (type.isSzArray) "s" else "m") + type.getArrayRank() + "[" +
            starProjectionProjectedConstructorTypeKey(type.getElementType()!!) + "]"
    if (type.isGenericType) {
        val definition = if (type.isGenericTypeDefinition) type else type.getGenericTypeDefinition()
        var result = "g{" + starProjectionNormalizedTypeName(definition.fullName) + "}<"
        val arguments = type.getGenericArguments()
        var index = 0
        while (index < arguments.size) {
            if (index != 0) result += ","
            result += starProjectionProjectedConstructorTypeKey(arguments[index])
            index++
        }
        return result + ">"
    }
    return "n{" + starProjectionNormalizedTypeName(type.fullName) + "}"
}

private fun starProjectionNormalizedTypeName(name: String?): String {
    if (name == null) return ""
    var result = ""
    var index = 0
    while (index < name.length) {
        val c = name[index]
        if (c == '`') {
            index++
            while (index < name.length && name[index] >= '0' && name[index] <= '9') index++
        } else {
            result += if (c == '+') '.' else c
            index++
        }
    }
    return result
}

@PublishedApi
internal fun starProjectionGetField(
    receiver: Any,
    openGenericType: StarProjectionType,
    closedViewHint: StarProjectionType?,
    metadataToken: Int,
    memberName: String,
): Any? {
    val closedOwner = starProjectionClosedView(receiver.starProjectionRuntimeType(), openGenericType, closedViewHint)
        ?: throw ClassCastException("Value is not an instance of " + openGenericType.fullName)
    val openField = starProjectionOpenField(openGenericType, metadataToken, memberName)
    for (candidate in closedOwner.getFields()) {
        if (candidate.metadataToken == openField.metadataToken && candidate.module == openField.module)
            return candidate.getValue(receiver)
    }
    throw IllegalStateException("Missing star-projection field " + openGenericType.fullName + " token " + metadataToken)
}

@PublishedApi
internal fun starProjectionSetField(
    receiver: Any,
    openGenericType: StarProjectionType,
    closedViewHint: StarProjectionType?,
    metadataToken: Int,
    memberName: String,
    value: Any?,
) {
    val closedOwner = starProjectionClosedView(receiver.starProjectionRuntimeType(), openGenericType, closedViewHint)
        ?: throw ClassCastException("Value is not an instance of " + openGenericType.fullName)
    val openField = starProjectionOpenField(openGenericType, metadataToken, memberName)
    for (candidate in closedOwner.getFields()) {
        if (candidate.metadataToken == openField.metadataToken && candidate.module == openField.module) {
            candidate.setValue(receiver, value)
            return
        }
    }
    throw IllegalStateException("Missing star-projection field " + openGenericType.fullName + " token " + metadataToken)
}

private fun starProjectionOpenMethod(
    openGenericType: StarProjectionType,
    metadataToken: Int,
    memberName: String,
    methodArity: Int,
    parameterTypeKeys: Array<String>,
    includeNonPublic: Boolean = false,
): StarProjectionMethod {
    var tokenMatch: StarProjectionMethod? = null
    var structuralMatch: StarProjectionMethod? = null
    val methods = if (includeNonPublic) openGenericType.getMethods(StarProjectionBindingFlags.DECLARED_INSTANCE_STATIC_PUBLIC_NON_PUBLIC)
        else openGenericType.getMethods()
    for (candidate in methods) {
        if (!starProjectionDeclaresOn(candidate.declaringType, openGenericType)
            || candidate.name != memberName
            || candidate.getGenericArguments().size != methodArity) continue
        val parameters = candidate.getParameters()
        if (parameters.size != parameterTypeKeys.size) continue
        var matches = true
        var index = 0
        while (index < parameters.size) {
            if (starProjectionTypeKey(parameters[index].parameterType) != parameterTypeKeys[index]) {
                matches = false
                break
            }
            index++
        }
        if (!matches) continue
        if (candidate.metadataToken == metadataToken && candidate.module == openGenericType.module)
            tokenMatch = candidate
        if (structuralMatch != null) throw IllegalStateException(
            "Ambiguous star-projection member " + openGenericType.fullName + "." + memberName
        )
        structuralMatch = candidate
    }
    return tokenMatch ?: structuralMatch ?: throw IllegalStateException(
        "Missing star-projection member " + openGenericType.fullName + " token " + metadataToken
    )
}

private fun starProjectionOpenField(
    openGenericType: StarProjectionType,
    metadataToken: Int,
    memberName: String,
): StarProjectionField {
    var nameMatch: StarProjectionField? = null
    for (candidate in openGenericType.getFields()) {
        if (!starProjectionDeclaresOn(candidate.declaringType, openGenericType) || candidate.name != memberName)
            continue
        if (candidate.metadataToken == metadataToken && candidate.module == openGenericType.module) return candidate
        if (nameMatch != null) throw IllegalStateException(
            "Ambiguous star-projection field " + openGenericType.fullName + "." + memberName
        )
        nameMatch = candidate
    }
    return nameMatch ?: throw IllegalStateException(
        "Missing star-projection field " + openGenericType.fullName + " token " + metadataToken
    )
}

private fun starProjectionDeclaresOn(
    declaringType: StarProjectionType?,
    openGenericType: StarProjectionType,
): Boolean = declaringType != null && (declaringType == openGenericType
    || declaringType.isGenericType && declaringType.getGenericTypeDefinition() == openGenericType)

private fun starProjectionTypeKey(type: StarProjectionType): String {
    if (type.isGenericParameter)
        return (if (type.declaringMethod == null) "t" else "m") + type.genericParameterPosition
    if (type.isByRef) return "r[" + starProjectionTypeKey(type.getElementType()!!) + "]"
    if (type.isArray)
        return "a" + (if (type.isSzArray) "s" else "m") + type.getArrayRank() + "[" +
            starProjectionTypeKey(type.getElementType()!!) + "]"
    if (type.isGenericType) {
        val definition = if (type.isGenericTypeDefinition) type else type.getGenericTypeDefinition()
        var result = "g{" + definition.fullName + "}<"
        val arguments = type.getGenericArguments()
        var index = 0
        while (index < arguments.size) {
            if (index != 0) result += ","
            result += starProjectionTypeKey(arguments[index])
            index++
        }
        return result + ">"
    }
    return "n{" + type.fullName + "}"
}

private fun starProjectionClosedView(
    runtimeType: StarProjectionType,
    openGenericType: StarProjectionType,
    closedViewHint: StarProjectionType? = null,
): StarProjectionType? {
    // The compiler's preferred view describes the authored receiver. An inherited member can be declared on a
    // different open generic (`Derived<String>` -> `Base<String>`), so translate that preference through its physical
    // base/interface graph before comparing it with the declaring closure. Calling this helper without a hint is
    // also the ambiguity check: two distinct closed interface views are never guessed.
    val declaringHint = if (closedViewHint != null
        && closedViewHint != openGenericType
        && (!closedViewHint.isGenericType
            || closedViewHint.getGenericTypeDefinition() != openGenericType))
        starProjectionClosedView(closedViewHint, openGenericType, null)
    else closedViewHint
    // A Kotlin variant view can prefer a closure without proving it: List<Any> can still be a List<Int>.
    // Prefer an exact implemented view when present, otherwise require one unambiguous actual closure.
    var match: StarProjectionType? = null
    var ambiguous = false
    var current: StarProjectionType? = runtimeType
    while (current != null) {
        if (current == openGenericType) return current
        if (current.isGenericType && current.getGenericTypeDefinition() == openGenericType) {
            if (current == declaringHint) return current
            if (match != null && match != current) ambiguous = true
            match = current
        }
        current = current.baseType
    }
    for (candidate in runtimeType.getInterfaces()) {
        // A projected generic receiver can select a member declared on an exact non-generic base interface.
        if (candidate == openGenericType) return candidate
        if (!candidate.isGenericType || candidate.getGenericTypeDefinition() != openGenericType) continue
        if (candidate == declaringHint) return candidate
        if (match != null && match != candidate) ambiguous = true
        match = candidate
    }
    if (ambiguous) throw IllegalStateException("Ambiguous star-projection view " + openGenericType.fullName)
    return match
}

@PublishedApi
internal fun starProjectionHasView(runtimeType: StarProjectionType, openGenericType: StarProjectionType): Boolean =
    starProjectionFirstView(runtimeType, openGenericType) != null

// MutableIterable is covariant while its mutable BCL collection face is invariant. A widened or star-projected
// receiver therefore cannot name ICollection<T> statically even though the runtime object has one exact closed view.
// Resolve that physical view here and invoke only the fixed ICollection slots; source overload names are irrelevant.
private fun erasedMutableCollectionView(receiver: Any): StarProjectionType {
    var match: StarProjectionType? = null
    for (candidate in receiver.starProjectionRuntimeType().getInterfaces()) {
        if (!candidate.isGenericType
            || candidate.getGenericTypeDefinition().fullName != "System.Collections.Generic.ICollection`1") continue
        if (match != null && match != candidate)
            throw IllegalStateException("Ambiguous mutable collection view")
        match = candidate
    }
    return match ?: throw UnsupportedOperationException("MutableIterable has no mutable CLR collection surface")
}

private fun erasedMutableCollectionMethod(receiver: Any, name: String, parameterCount: Int): StarProjectionMethod {
    var match: StarProjectionMethod? = null
    for (candidate in erasedMutableCollectionView(receiver).getMethods()) {
        if (candidate.name != name || candidate.getParameters().size != parameterCount) continue
        if (match != null) throw IllegalStateException("Ambiguous ICollection member " + name)
        match = candidate
    }
    return match ?: throw IllegalStateException("Missing ICollection member " + name)
}

// Inlining can erase a static collection view to System.Object. Only a view that
// still carries its element argument can prefer one of the receiver's CLR faces.
private fun preferredCollectionElement(view: StarProjectionType?): StarProjectionType? =
    view?.getGenericArguments()?.singleOrNull()

private fun erasedMutableListView(receiver: Any, sourceWitness: Any? = null): StarProjectionType? =
    findErasedProjectedView(receiver,
        "System.Collections.Generic.IList`1", "System.Collections.Generic.IList`1",
        elementWitness = preferredCollectionElement(sourceWitness as? StarProjectionType))

// bir2cir supplies trusted map-only class-alias storage definitions, exactly as for collection classifiers.
// Cache those physical type tokens; do not infer Kotlin storage meaning from runtime CLR class names.
@kotlin.clr.ClrIntrinsic("dotkt.collectionMapStorageTypes")
@PublishedApi
internal fun collectionMapStorageTypes(): Array<StarProjectionType> =
    throw UnsupportedOperationException("compiler intrinsic")

private val collectionMapStorageDefinitions = collectionMapStorageTypes()

private fun collectionMapStorageFaces(type: StarProjectionType): Array<StarProjectionType> {
    var faces = emptyArray<StarProjectionType>()
    for (storage in collectionMapStorageDefinitions) {
        val view = starProjectionClosedView(type, storage) ?: continue
        faces += view.getInterfaces()
    }
    return faces
}

private fun hasExactFace(faces: Array<StarProjectionType>, face: StarProjectionType): Boolean {
    for (candidate in faces) if (candidate == face) return true
    return false
}

private fun rawListIsMapStorage(receiver: Any): Boolean {
    for (face in collectionMapStorageFaces(receiver.starProjectionRuntimeType())) {
        if (face.fullName == "System.Collections.IList") return true
    }
    return false
}

// Prefer the read-only contract and fall back to its mutable counterpart. A List's parent Collection
// closure can be independent even when the same object also exposes dictionary entry storage.
internal fun findErasedProjectedView(receiver: Any, preferred: String, fallback: String,
    excludeDictionaryStorage: Boolean = false, elementWitness: StarProjectionType? = null,
    failOnAmbiguity: Boolean = true, requiredElement: StarProjectionType? = null,
    includeRawList: Boolean = false): StarProjectionType? {
    val runtimeType = receiver.starProjectionRuntimeType()
    val interfaces = runtimeType.getInterfaces()
    val listView = preferred == "System.Collections.Generic.IReadOnlyList`1"
        || preferred == "System.Collections.Generic.IList`1"
    val storageFaces = if (excludeDictionaryStorage || listView) collectionMapStorageFaces(runtimeType)
        else emptyArray<StarProjectionType>()
    // A static element view is a preference, not a required physical instantiation. Try its exact
    // eligible closure first, then apply the same unique-family rule without that preference.
    if (elementWitness != null) {
        val exact = findErasedProjectedView(receiver, preferred, fallback, excludeDictionaryStorage,
            null, false, elementWitness)
        if (exact != null) return exact
    }
    var preferredMatch: StarProjectionType? = null
    var fallbackMatch: StarProjectionType? = null
    for (candidate in interfaces) {
        if (!candidate.isGenericType) continue
        val definition = candidate.getGenericTypeDefinition().fullName
        if (definition != preferred && definition != fallback) continue
        if (requiredElement != null && candidate.getGenericArguments()[0] != requiredElement) continue
        if (listView && hasExactFace(storageFaces, candidate)) continue
        if (excludeDictionaryStorage) {
            var dictionaryParent = hasExactFace(storageFaces, candidate)
            var independentParent = false
            for (root in interfaces) {
                if (!root.isGenericType) continue
                val rootName = root.getGenericTypeDefinition().fullName
                val dictionary = rootName == "System.Collections.Generic.IDictionary`2"
                    || rootName == "System.Collections.Generic.IReadOnlyDictionary`2"
                val independent = isIndependentCollectionView(root) && !hasExactFace(storageFaces, root)
                if (!dictionary && !independent) continue
                for (parent in root.getInterfaces()) {
                    if (parent == candidate) {
                        if (dictionary) dictionaryParent = true
                        if (independent) independentParent = true
                    }
                }
            }
            if (dictionaryParent && !independentParent) continue
        }
        if (definition == preferred) {
            if (preferredMatch != null && preferredMatch != candidate) {
                if (!failOnAmbiguity) return null
                throw IllegalStateException("Ambiguous projected view " + preferred)
            }
            preferredMatch = candidate
        } else if (definition == fallback) {
            if (fallbackMatch != null && fallbackMatch != candidate) {
                if (!failOnAmbiguity) return null
                throw IllegalStateException("Ambiguous projected view " + fallback)
            }
            fallbackMatch = candidate
        }
    }
    // Preference chooses between two representations of the same element closure, not between
    // unrelated contracts. Distinct element types remain ambiguous across the two definitions too.
    if (preferredMatch != null && fallbackMatch != null
        && !sameProjectedArguments(preferredMatch, fallbackMatch)) {
        if (!failOnAmbiguity) return null
        throw IllegalStateException("Ambiguous projected view " + preferred + " or " + fallback)
    }
    // A raw-only List can participate in ordered equality. An ambiguous generic
    // List already returned above; it must not gain a second chance through IList.
    return preferredMatch ?: fallbackMatch ?: if (includeRawList && receiver is StarProjectionRawList
        && !rawListIsMapStorage(receiver)) StarProjectionRawList::class as StarProjectionType else null
}

private fun sameProjectedArguments(left: StarProjectionType, right: StarProjectionType): Boolean {
    val first = left.getGenericArguments()
    val second = right.getGenericArguments()
    if (first.size != second.size) return false
    for (index in first.indices) if (first[index] != second[index]) return false
    return true
}

// List/Set contribute Kotlin Collection contracts independently of dictionary storage. Select their
// actual closed parent interfaces, not a guessed element type or the first reflection result.
private fun isIndependentCollectionView(view: StarProjectionType): Boolean {
    if (!view.isGenericType) return false
    return when (view.getGenericTypeDefinition().fullName) {
        "System.Collections.Generic.IReadOnlyList`1", "System.Collections.Generic.IList`1",
        "System.Collections.Generic.IReadOnlySet`1", "System.Collections.Generic.ISet`1" -> true
        else -> false
    }
}

internal fun erasedProjectedMethod(view: StarProjectionType, name: String, parameterCount: Int): StarProjectionMethod {
    var match: StarProjectionMethod? = null
    for (candidate in view.getMethods()) {
        if (candidate.name != name || candidate.getParameters().size != parameterCount) continue
        if (match != null) throw IllegalStateException("Ambiguous projected member " + name)
        match = candidate
    }
    return match ?: throw IllegalStateException("Missing projected member " + name)
}

@PublishedApi
internal fun projectedCollectionCountErased(receiver: Any): Int {
    val preferred = "System.Collections.Generic.IReadOnlyCollection`1"
    val fallback = "System.Collections.Generic.ICollection`1"
    val view = findErasedProjectedView(receiver, preferred, fallback, excludeDictionaryStorage = true)
    // Preserve an existing generic view (and ambiguity errors). Raw Count supplies a capability only when
    // neither generic collection face exists. Native getter exceptions must not be unwrapped as reflection failures.
    if (view == null && receiver is StarProjectionRawCollection) return receiver.count
    val selected = view
        ?: throw UnsupportedOperationException("Projected receiver has no " + preferred + " or " + fallback + " surface")
    return projectedParentCollectionCount(receiver, selected, selected.getGenericTypeDefinition().fullName!!)
}

@PublishedApi
internal fun projectedListCountErased(receiver: Any): Int = projectedListViewCount(receiver, null)

private fun projectedListFamily(receiver: Any, preferred: StarProjectionType?): StarProjectionType? =
    findErasedProjectedView(receiver,
        "System.Collections.Generic.IReadOnlyList`1", "System.Collections.Generic.IList`1",
        elementWitness = preferredCollectionElement(preferred))

private fun projectedListViewCount(receiver: Any, preferred: StarProjectionType?): Int {
    val view = projectedListFamily(receiver, preferred)
    if (view == null && receiver is StarProjectionRawList && !rawListIsMapStorage(receiver)) return receiver.count
    val list = view ?: throw UnsupportedOperationException("Projected receiver has no CLR List surface")
    val collectionName = if (list.getGenericTypeDefinition().fullName == "System.Collections.Generic.IReadOnlyList`1")
        "System.Collections.Generic.IReadOnlyCollection`1" else "System.Collections.Generic.ICollection`1"
    return projectedParentCollectionCount(receiver, list, collectionName)
}

@PublishedApi
internal fun projectedSetCountErased(receiver: Any): Int = projectedSetViewCount(receiver, null)

@PublishedApi
internal fun projectedSetViewCount(receiver: Any, sourceWitness: Any?): Int {
    // Kotlin Set uses the Collection ABI plus a nominal classifier; only foreign Sets
    // use CLR Set interfaces. Keep the authored Kotlin Count contract authoritative.
    val set = projectedSetFamily(receiver, sourceWitness)
        ?: throw UnsupportedOperationException("Projected receiver has no CLR Set surface")
    val definition = set.getGenericTypeDefinition().fullName
    val collectionName = if (definition == "System.Collections.Generic.IReadOnlySet`1"
        || definition == "System.Collections.Generic.IReadOnlyCollection`1")
        "System.Collections.Generic.IReadOnlyCollection`1" else "System.Collections.Generic.ICollection`1"
    return projectedParentCollectionCount(receiver, set, collectionName)
}

internal fun projectedSetFamily(receiver: Any, sourceWitness: Any?,
    failOnAmbiguity: Boolean = true): StarProjectionType? {
    // The operation supplies its static view preference. No originating view survives opaque value transport.
    val element = preferredCollectionElement(sourceWitness as StarProjectionType?)
    return if (receiver is KotlinSetClassifier)
        findErasedProjectedView(receiver,
            "System.Collections.Generic.IReadOnlyCollection`1", "System.Collections.Generic.ICollection`1",
            excludeDictionaryStorage = true, elementWitness = element, failOnAmbiguity = failOnAmbiguity)
    else findErasedProjectedView(receiver,
        "System.Collections.Generic.IReadOnlySet`1", "System.Collections.Generic.ISet`1",
        elementWitness = element, failOnAmbiguity = failOnAmbiguity)
}

@PublishedApi
internal fun projectedSetEnumeratorErased(receiver: Any, sourceWitness: Any?): Any {
    val family = projectedSetFamily(receiver, sourceWitness)
        ?: throw UnsupportedOperationException("Projected receiver has no CLR Set surface")
    return projectedFamilyEnumerator(receiver, family)
}

private fun projectedOperationFamily(receiver: Any, sourceWitness: Any?, family: Int): StarProjectionType? {
    val preferred = if (sourceWitness == null) null else sourceWitness as StarProjectionType
    if (family == 0) return projectedCollectionFamily(receiver, preferred)
    if (family == 1) return projectedSetFamily(receiver, sourceWitness)
    val definition = when (family) {
        4 -> "System.Collections.Generic.ISet`1"
        5 -> "System.Collections.Generic.ICollection`1"
        6 -> "System.Collections.Generic.IList`1"
        else -> return null
    }
    return findErasedProjectedView(receiver, definition, definition,
        excludeDictionaryStorage = family != 4, elementWitness = preferredCollectionElement(preferred))
}

@PublishedApi
internal fun projectedMembershipContainsErased(receiver: Any, sourceWitness: Any?, family: Int, element: Any?): Boolean? {
    // Authored default bodies may call the collection helpers themselves. They
    // retain Kotlin dispatch/iteration, rather than recursing through their slots.
    if (receiver is KotlinCollectionDefaultSlots) return null
    // List membership retains its existing equality/iteration default. The new
    // native operation here belongs to a Set, including a Collection view of it.
    if (family == 6) return null
    var view = projectedOperationFamily(receiver, sourceWitness, family) ?: return null
    if (family == 0 || family == 5) {
        val definition = if (family == 5) "System.Collections.Generic.ISet`1"
            else "System.Collections.Generic.IReadOnlySet`1"
        view = findErasedProjectedView(receiver, definition, "System.Collections.Generic.ISet`1",
            requiredElement = view.getGenericArguments()[0]) ?: return null
    }
    val parameter = view.getGenericArguments()[0]
    val definition = view.getGenericTypeDefinition().fullName
    var contains: StarProjectionMethod? = null
    if (definition == "System.Collections.Generic.IReadOnlySet`1") {
        contains = erasedProjectedMethod(view, "Contains", 1)
    } else if (definition == "System.Collections.Generic.ISet`1") {
        // ISet inherits Contains from its own ICollection<T> parent, not an
        // unrelated collection or a same-named public method on the receiver.
        for (parent in view.getInterfaces()) {
            if (!parent.isGenericType
                || parent.getGenericTypeDefinition().fullName != "System.Collections.Generic.ICollection`1"
                || parent.getGenericArguments()[0] != parameter) continue
            if (contains != null) throw IllegalStateException("Ambiguous collection membership slot")
            contains = erasedProjectedMethod(parent, "Contains", 1)
        }
    }
    val selected = contains ?: return null
    val physical = kotlinFunctionSlot(element, parameter)
    if (physical == null) {
        if (!starProjectionTypeAcceptsNull(parameter)) return false
    } else if (!parameter.isAssignableFrom(physical.starProjectionRuntimeType())) return false
    return try {
        selected.invoke(receiver, arrayOf(physical)) as Boolean
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

@DynamicDependencyAttribute(DynamicallyAccessedMemberTypes.PublicMethods, "System.Collections.Generic.IEnumerable`1", "System.Runtime")
internal fun projectedFamilyEnumeratorMethod(family: StarProjectionType): StarProjectionMethod {
    var enumerable: StarProjectionType? = null
    for (parent in family.getInterfaces()) {
        if (!parent.isGenericType
            || parent.getGenericTypeDefinition().fullName != "System.Collections.Generic.IEnumerable`1") continue
        if (enumerable != null && enumerable != parent)
            throw IllegalStateException("Ambiguous collection enumerable parent")
        enumerable = parent
    }
    val selected = enumerable ?: throw UnsupportedOperationException("Collection has no generic enumerable parent")
    return erasedProjectedMethod(selected, "GetEnumerator", 0)
}

internal fun projectedFamilyEnumerator(receiver: Any, family: StarProjectionType): Any {
    return try {
        projectedFamilyEnumeratorMethod(family).invoke(receiver, arrayOfNulls<Any?>(0))
            ?: throw IllegalStateException("Collection GetEnumerator returned null")
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

/** A selected cursor's value contract, independent of advancement and disposal. */
private val projectedEnumeratorNoArguments = emptyArray<Any?>()

@PublishedApi
internal class ProjectedEnumeratorCurrent internal constructor(
    private val enumerator: Any, private val getter: StarProjectionMethod
) {
    fun current(): Any? {
        // Only an actual compiler-owned adapter exposes this capability. A
        // foreign cursor's raw Current can disagree with its selected generic slot.
        if (enumerator is KotlinErasedEnumerator) return enumerator.dotktCurrentValue()
        return try {
            getter.invoke(enumerator, projectedEnumeratorNoArguments)
        } catch (failure: StarProjectionInvocationException) {
            throw (failure.innerException ?: failure)
        }
    }
}

@DynamicDependencyAttribute(DynamicallyAccessedMemberTypes.PublicMethods, "System.Collections.Generic.IEnumerator`1", "System.Runtime")
internal fun projectedEnumeratorCurrent(enumerator: Any, selectedGetEnumerator: StarProjectionMethod): ProjectedEnumeratorCurrent =
    ProjectedEnumeratorCurrent(enumerator, erasedProjectedMethod(selectedGetEnumerator.returnType, "get_Current", 0))

@PublishedApi
internal fun projectedViewEnumeratorErased(receiver: Any, preferredView: Any?, family: Int): Any? {
    if (family == 1) return projectedSetEnumeratorErased(receiver, preferredView)
    if (family == 4 || family == 5 || family == 6) {
        val view = projectedOperationFamily(receiver, preferredView, family) ?: return null
        return projectedFamilyEnumerator(receiver, view)
    }
    val preferred = if (preferredView == null) null else preferredView as StarProjectionType
    val view = if (family == 0) projectedCollectionFamily(receiver, preferred)
        else if (family == 3) projectedListFamily(receiver, preferred)
        else findErasedProjectedView(receiver,
            "System.Collections.Generic.IEnumerable`1", "System.Collections.Generic.IEnumerable`1",
            excludeDictionaryStorage = true, elementWitness = preferredCollectionElement(preferred))
    if (view == null) return null
    if (family == 0 || family == 3) return projectedFamilyEnumerator(receiver, view)
    return try {
        erasedProjectedMethod(view, "GetEnumerator", 0).invoke(receiver, arrayOfNulls<Any?>(0))
            ?: throw IllegalStateException("Iterable GetEnumerator returned null")
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

internal fun projectedCollectionFamily(receiver: Any, preferred: StarProjectionType?): StarProjectionType? =
    findErasedProjectedView(receiver,
        "System.Collections.Generic.IReadOnlyCollection`1", "System.Collections.Generic.ICollection`1",
        excludeDictionaryStorage = true, elementWitness = preferredCollectionElement(preferred))

@PublishedApi
internal fun projectedViewCountErased(receiver: Any, preferredView: Any?, family: Int): Int {
    if (family == 1) return projectedSetViewCount(receiver, preferredView)
    if (family == 4 || family == 5 || family == 6) {
        val view = projectedOperationFamily(receiver, preferredView, family)
        if (view == null) {
            if (family == 6 && receiver is StarProjectionRawList && !rawListIsMapStorage(receiver)) return receiver.count
            if (family == 5 && receiver is StarProjectionRawCollection) return receiver.count
            throw UnsupportedOperationException("Projected receiver has no mutable CLR collection surface")
        }
        return projectedParentCollectionCount(receiver, view, "System.Collections.Generic.ICollection`1")
    }
    val preferred = if (preferredView == null) null else preferredView as StarProjectionType
    if (family == 3) return projectedListViewCount(receiver, preferred)
    val view = projectedCollectionFamily(receiver, preferred)
    if (view == null && receiver is StarProjectionRawCollection) return receiver.count
    val selected = view ?: throw UnsupportedOperationException("Projected receiver has no CLR Collection surface")
    val collectionName = selected.getGenericTypeDefinition().fullName!!
    return projectedParentCollectionCount(receiver, selected, collectionName)
}

@PublishedApi
internal fun projectedMutableListCountErased(receiver: Any): Int {
    val view = erasedMutableListView(receiver)
    if (view == null && receiver is StarProjectionRawList && !rawListIsMapStorage(receiver)) return receiver.count
    val list = view ?: throw UnsupportedOperationException("Projected receiver has no mutable CLR List surface")
    return projectedParentCollectionCount(receiver, list, "System.Collections.Generic.ICollection`1")
}

@PublishedApi
internal fun projectedMutableSetCountErased(receiver: Any): Int {
    if (receiver is KotlinMutableSetClassifier) return projectedMutableCollectionCountErased(receiver)
    val set = findErasedProjectedView(receiver,
        "System.Collections.Generic.ISet`1", "System.Collections.Generic.ISet`1")
        ?: throw UnsupportedOperationException("Projected receiver has no mutable CLR Set surface")
    return projectedParentCollectionCount(receiver, set, "System.Collections.Generic.ICollection`1")
}

// Follow the selected family to its actual parent Count declaration. Unrelated Collection
// implementations on the original receiver cannot change that family's size.
@DynamicDependencyAttribute(DynamicallyAccessedMemberTypes.PublicProperties, "System.Collections.Generic.IReadOnlyCollection`1", "System.Runtime")
private fun projectedParentCountGetter(view: StarProjectionType, collectionName: String): StarProjectionMethod {
    if (view.isGenericType && view.getGenericTypeDefinition().fullName == collectionName)
        return erasedProjectedMethod(view, "get_Count", 0)
    var getter: StarProjectionMethod? = null
    for (parent in view.getInterfaces()) {
        if (!parent.isGenericType || parent.getGenericTypeDefinition().fullName != collectionName) continue
        for (method in parent.getMethods()) {
            if (method.name != "get_Count" || method.getParameters().size != 0) continue
            if (getter != null) throw IllegalStateException("Ambiguous parent Count slot")
            getter = method
        }
    }
    return getter ?: throw IllegalStateException("Missing parent Count slot")
}

@DynamicDependencyAttribute(DynamicallyAccessedMemberTypes.PublicProperties, "System.Collections.Generic.ICollection`1", "System.Runtime")
internal fun projectedParentCollectionCount(receiver: Any, view: StarProjectionType, collectionName: String): Int {
    return try {
        projectedParentCountGetter(view, collectionName).invoke(receiver, arrayOfNulls<Any?>(0)) as Int
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

@PublishedApi
internal fun projectedListGetErased(receiver: Any, index: Int): Any? = projectedListViewGetErased(receiver, null, index)

// Read-only access can also select IList<T>, even if the application never uses a mutable-list operation.
@DynamicDependencyAttribute(DynamicallyAccessedMemberTypes.PublicProperties, "System.Collections.Generic.IList`1", "System.Runtime")
private fun projectedListItem(receiver: Any, list: StarProjectionType, index: Int): Any? =
    erasedProjectedMethod(list, "get_Item", 1).invoke(receiver, arrayOf(index))

@PublishedApi
@DynamicDependencyAttribute(DynamicallyAccessedMemberTypes.PublicProperties, "System.Collections.Generic.IReadOnlyList`1", "System.Runtime")
internal fun projectedListViewGetErased(receiver: Any, preferredView: Any?, index: Int): Any? {
    val preferred = if (preferredView == null) null else preferredView as StarProjectionType
    val view = projectedListFamily(receiver, preferred)
    if (view == null && receiver is StarProjectionRawList && !rawListIsMapStorage(receiver)) return receiver.get(index)
    val list = view ?: throw UnsupportedOperationException("Projected receiver has no CLR List surface")
    if (receiver is KotlinListGetSource && receiver.dotktListUsesSourceGet(list))
        return receiver.dotktListGetValue(index)
    return try {
        projectedListItem(receiver, list, index)
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

@PublishedApi
internal fun projectedReadOnlyCollectionCountErased(receiver: Any): Int =
    projectedCollectionCountErased(receiver)

@PublishedApi
internal fun projectedMutableCollectionCountErased(receiver: Any): Int {
    val name = "System.Collections.Generic.ICollection`1"
    val view = findErasedProjectedView(receiver, name, name, excludeDictionaryStorage = true)
    if (view == null && receiver is StarProjectionRawCollection) return receiver.count
    val selected = view ?: throw UnsupportedOperationException("Projected receiver has no mutable CLR Collection surface")
    return projectedParentCollectionCount(receiver, selected, name)
}

@PublishedApi
internal fun mutableCollectionCountErased(receiver: Any): Int = try {
    erasedMutableCollectionMethod(receiver, "get_Count", 0)
        .invoke(receiver, arrayOfNulls<Any?>(0)) as Int
} catch (failure: StarProjectionInvocationException) {
    throw (failure.innerException ?: failure)
}

@PublishedApi
internal fun mutableCollectionAddErased(receiver: Any, element: Any?): Boolean {
    val slots = receiver as? KotlinMutableCollectionAddSlot
    if (slots != null) return slots.dotktAdd(element)
    return try {
        val count = erasedMutableCollectionMethod(receiver, "get_Count", 0)
        val add = erasedMutableCollectionMethod(receiver, "Add", 1)
        val before = count.invoke(receiver, arrayOfNulls<Any?>(0)) as Int
        add.invoke(receiver, arrayOf(kotlinFunctionSlot(element, add.getParameters()[0].parameterType)))
        (count.invoke(receiver, arrayOfNulls<Any?>(0)) as Int) != before
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

@PublishedApi
internal fun mutableCollectionRemoveErased(receiver: Any, element: Any?): Boolean = try {
    erasedMutableCollectionMethod(receiver, "Remove", 1).invoke(receiver, arrayOf(element)) as Boolean
} catch (failure: StarProjectionInvocationException) {
    throw (failure.innerException ?: failure)
}

@PublishedApi
internal fun mutableCollectionReplaceErased(receiver: Any, elements: Array<Any?>) {
    val clear = erasedMutableCollectionMethod(receiver, "Clear", 0)
    val add = erasedMutableCollectionMethod(receiver, "Add", 1)
    try {
        clear.invoke(receiver, arrayOfNulls<Any?>(0))
        for (element in elements) add.invoke(receiver, arrayOf(element))
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

@PublishedApi
internal fun mutableListGetErased(receiver: Any, index: Int, sourceWitness: Any? = null): Any? {
    val view = erasedMutableListView(receiver, sourceWitness)
    if (view == null && receiver is StarProjectionRawList && !rawListIsMapStorage(receiver)) return receiver.get(index)
    val list = view ?: throw UnsupportedOperationException("Projected receiver has no mutable CLR List surface")
    if (receiver is KotlinListGetSource && receiver.dotktListUsesSourceGet(list))
        return receiver.dotktListGetValue(index)
    return try {
        projectedListItem(receiver, list, index)
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

@PublishedApi
internal fun mutableListSetErased(receiver: Any, index: Int, element: Any?, sourceWitness: Any? = null) {
    val view = erasedMutableListView(receiver, sourceWitness)
    if (view == null && receiver is StarProjectionRawList && !rawListIsMapStorage(receiver)) {
        receiver.set(index, element)
        return
    }
    val list = view ?: throw UnsupportedOperationException("Projected receiver has no mutable CLR List surface")
    try {
        erasedProjectedMethod(list, "set_Item", 2).invoke(receiver, arrayOf(index, element))
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

@PublishedApi
internal fun mutableListAddErased(receiver: Any, element: Any?, sourceWitness: Any?): Boolean {
    val slots = receiver as? KotlinMutableCollectionAddSlot
    if (slots != null) return slots.dotktAdd(element)
    val view = erasedMutableListView(receiver, sourceWitness)
    if (view == null && receiver is StarProjectionRawList && !rawListIsMapStorage(receiver)) {
        val before = receiver.count
        receiver.add(element)
        return receiver.count != before
    }
    val list = view ?: throw UnsupportedOperationException("Projected receiver has no mutable CLR List surface")
    var collection: StarProjectionType? = null
    for (parent in list.getInterfaces()) {
        if (parent.isGenericType && parent.getGenericTypeDefinition().fullName == "System.Collections.Generic.ICollection`1") {
            if (collection != null && collection != parent) throw IllegalStateException("Ambiguous mutable List collection parent")
            collection = parent
        }
    }
    val selected = collection ?: throw IllegalStateException("Missing mutable List collection parent")
    try {
        val count = erasedProjectedMethod(selected, "get_Count", 0)
        val add = erasedProjectedMethod(selected, "Add", 1)
        val before = count.invoke(receiver, arrayOfNulls<Any?>(0)) as Int
        add.invoke(receiver, arrayOf(element))
        return (count.invoke(receiver, arrayOfNulls<Any?>(0)) as Int) != before
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

@PublishedApi
internal fun trySourceListInsert(receiver: Any, nativeFace: Any, index: Int, element: Any?): Boolean =
    receiver is KotlinListInsertSource && receiver.dotktTrySourceInsert(nativeFace, index, element)

@PublishedApi
@DynamicDependencyAttribute(DynamicallyAccessedMemberTypes.PublicMethods, "System.Collections.Generic.IList`1", "System.Runtime")
internal fun mutableListInsertErased(receiver: Any, index: Int, element: Any?, sourceWitness: Any? = null) {
    val view = erasedMutableListView(receiver, sourceWitness)
    if (view == null && receiver is StarProjectionRawList && !rawListIsMapStorage(receiver)) {
        receiver.insert(index, element)
        return
    }
    val list = view ?: throw UnsupportedOperationException("Projected receiver has no mutable CLR List surface")
    if (trySourceListInsert(receiver, list, index, element)) return
    try {
        erasedProjectedMethod(list, "Insert", 2).invoke(receiver, arrayOf(index, element))
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

@PublishedApi
internal fun mutableListRemoveAtErased(receiver: Any, index: Int, sourceWitness: Any? = null) {
    val view = erasedMutableListView(receiver, sourceWitness)
    if (view == null && receiver is StarProjectionRawList && !rawListIsMapStorage(receiver)) {
        receiver.removeAt(index)
        return
    }
    val list = view ?: throw UnsupportedOperationException("Projected receiver has no mutable CLR List surface")
    try {
        erasedProjectedMethod(list, "RemoveAt", 1).invoke(receiver, arrayOf(index))
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

private fun erasedMutableIteratorMethod(receiver: Any, name: String): StarProjectionMethod {
    var view: StarProjectionType? = null
    for (candidate in receiver.starProjectionRuntimeType().getInterfaces()) {
        if (!candidate.isGenericType
            || candidate.getGenericTypeDefinition().fullName != "kotlin.collections.MutableIterator`1") continue
        if (view != null && view != candidate) throw IllegalStateException("Ambiguous mutable iterator view")
        view = candidate
    }
    val closed = view ?: throw IllegalStateException("Missing mutable iterator view")
    var match: StarProjectionMethod? = null
    for (candidate in closed.getMethods()) {
        if (candidate.name != name || candidate.getParameters().size != 0) continue
        if (match != null) throw IllegalStateException("Ambiguous MutableIterator member " + name)
        match = candidate
    }
    return match ?: throw IllegalStateException("Missing MutableIterator member " + name)
}

private fun erasedIteratorMethod(receiver: Any, openInterface: String, name: String, parameterCount: Int): StarProjectionMethod {
    var view: StarProjectionType? = null
    for (candidate in receiver.starProjectionRuntimeType().getInterfaces()) {
        if (!candidate.isGenericType || candidate.getGenericTypeDefinition().fullName != openInterface) continue
        if (view != null && view != candidate) throw IllegalStateException("Ambiguous iterator view " + openInterface)
        view = candidate
    }
    val closed = view ?: throw IllegalStateException("Missing iterator view " + openInterface)
    var match: StarProjectionMethod? = null
    for (candidate in closed.getMethods()) {
        if (candidate.name != name || candidate.getParameters().size != parameterCount) continue
        if (match != null) throw IllegalStateException("Ambiguous iterator member " + name)
        match = candidate
    }
    return match ?: throw IllegalStateException("Missing iterator member " + name)
}

private fun invokeIteratorErased(receiver: Any, openInterface: String, name: String, arguments: Array<Any?>): Any? = try {
    erasedIteratorMethod(receiver, openInterface, name, arguments.size).invoke(receiver, arguments)
} catch (failure: StarProjectionInvocationException) {
    throw (failure.innerException ?: failure)
}

@PublishedApi
internal fun listIteratorHasNextErased(receiver: Any): Boolean =
    invokeIteratorErased(receiver, "kotlin.collections.Iterator`1", "hasNext", arrayOfNulls<Any?>(0)) as Boolean

@PublishedApi
internal fun listIteratorNextErased(receiver: Any): Any? {
    val values = receiver as? KotlinIteratorValueSlot
    if (values != null) return values.dotktNextValue()
    return invokeIteratorErased(receiver, "kotlin.collections.Iterator`1", "next", arrayOfNulls<Any?>(0))
}

@PublishedApi
internal fun listIteratorHasPreviousErased(receiver: Any): Boolean =
    invokeIteratorErased(receiver, "kotlin.collections.ListIterator`1", "hasPrevious", arrayOfNulls<Any?>(0)) as Boolean

@PublishedApi
internal fun listIteratorPreviousErased(receiver: Any): Any? {
    val values = receiver as? KotlinListIteratorValueSlot
    if (values != null) return values.dotktPreviousValue()
    return invokeIteratorErased(receiver, "kotlin.collections.ListIterator`1", "previous", arrayOfNulls<Any?>(0))
}

@PublishedApi
internal fun listIteratorNextIndexErased(receiver: Any): Int =
    invokeIteratorErased(receiver, "kotlin.collections.ListIterator`1", "nextIndex", arrayOfNulls<Any?>(0)) as Int

@PublishedApi
internal fun listIteratorPreviousIndexErased(receiver: Any): Int =
    invokeIteratorErased(receiver, "kotlin.collections.ListIterator`1", "previousIndex", arrayOfNulls<Any?>(0)) as Int

@PublishedApi
internal fun mutableListIteratorSetErased(receiver: Any, element: Any?) {
    invokeIteratorErased(receiver, "kotlin.collections.MutableListIterator`1", "set", arrayOf(element))
}

@PublishedApi
internal fun mutableListIteratorAddErased(receiver: Any, element: Any?) {
    invokeIteratorErased(receiver, "kotlin.collections.MutableListIterator`1", "add", arrayOf(element))
}

@PublishedApi
internal fun mutableIteratorHasNextErased(receiver: Any): Boolean = try {
    erasedMutableIteratorMethod(receiver, "hasNext").invoke(receiver, arrayOfNulls<Any?>(0)) as Boolean
} catch (failure: StarProjectionInvocationException) {
    throw (failure.innerException ?: failure)
}

@PublishedApi
internal fun mutableIteratorNextErased(receiver: Any): Any? {
    val values = receiver as? KotlinIteratorValueSlot
    if (values != null) return values.dotktNextValue()
    return try {
        erasedMutableIteratorMethod(receiver, "next").invoke(receiver, arrayOfNulls<Any?>(0))
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

@PublishedApi
internal fun mutableIteratorRemoveErased(receiver: Any) {
    try {
        erasedMutableIteratorMethod(receiver, "remove").invoke(receiver, arrayOfNulls<Any?>(0))
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

// Classifier checks need existence, not ForeignStarProjectionBinding's unique constructed witness. A CLR type may
// legally implement the same open interface more than once; either closure proves the erased Kotlin classifier.
private fun starProjectionFirstView(
    runtimeType: StarProjectionType,
    openGenericType: StarProjectionType,
): StarProjectionType? {
    var current: StarProjectionType? = runtimeType
    while (current != null) {
        if (current == openGenericType) return current
        if (current.isGenericType && current.getGenericTypeDefinition() == openGenericType) return current
        current = current.baseType
    }
    for (candidate in runtimeType.getInterfaces())
        if (candidate == openGenericType
            || candidate.isGenericType && candidate.getGenericTypeDefinition() == openGenericType) return candidate
    return null
}
