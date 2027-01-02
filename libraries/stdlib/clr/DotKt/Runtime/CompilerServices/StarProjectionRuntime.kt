@file:Suppress("UNCHECKED_CAST")

package DotKt.Runtime.CompilerServices

import System.Diagnostics.CodeAnalysis.DynamicDependencyMemberTypesTypeNameAssemblyName as DynamicDependencyByName
import System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes
import kotlin.clr.ClrRef
import kotlin.clr.byref

// Minimal CLR reflection vocabulary for the runtime implementation below. These internal bindings follow the same
// @ClrTypeAlias pattern as the array runtime helpers. They are erased to
// the named BCL types and never become DotKt runtime classifiers of their own.
@kotlin.clr.ClrTypeAlias("System.Reflection.Module")
@PublishedApi
internal interface StarProjectionModule

@kotlin.clr.ClrTypeAlias("System.Reflection.MemberInfo")
@PublishedApi
internal interface StarProjectionMember

@kotlin.clr.ClrTypeAlias("System.Reflection.MethodInfo")
@PublishedApi
internal interface StarProjectionMethod : StarProjectionMember {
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
internal interface StarProjectionConstructor : StarProjectionMember {
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "DeclaringType")
    val declaringType: StarProjectionType?

    @kotlin.clr.ClrIntrinsic("GetParameters")
    fun getParameters(): Array<StarProjectionParameter>

    @kotlin.clr.ClrIntrinsic("Invoke")
    fun invoke(arguments: Array<Any?>): Any?
}

@kotlin.clr.ClrTypeAlias("System.Reflection.BindingFlags")
@kotlin.clr.ClrEnum
internal enum class StarProjectionBindingFlags(value: Int) {
    INSTANCE_PUBLIC_NON_PUBLIC(52),
}

@kotlin.clr.ClrTypeAlias("System.Reflection.ParameterInfo")
@PublishedApi
internal interface StarProjectionParameter {
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "ParameterType")
    val parameterType: StarProjectionType
}

@kotlin.clr.ClrTypeAlias("System.Reflection.FieldInfo")
@PublishedApi
internal interface StarProjectionField : StarProjectionMember {
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "DeclaringType")
    val declaringType: StarProjectionType?

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "FieldType")
    val fieldType: StarProjectionType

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

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsPrimitive")
    val isPrimitive: Boolean

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsEnum")
    val isEnum: Boolean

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

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsByRefLike")
    val isByRefLike: Boolean

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "BaseType")
    val baseType: StarProjectionType?

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "FullName")
    val fullName: String?

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Name")
    val name: String

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Namespace")
    val namespace: String?

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "DeclaringType")
    val declaringType: StarProjectionType?

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Module")
    val module: StarProjectionModule

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsCollectible")
    val isCollectible: Boolean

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

    @kotlin.clr.ClrIntrinsic("GetMemberWithSameMetadataDefinitionAs")
    fun closeMember(definition: StarProjectionMember): StarProjectionMember

    @kotlin.clr.ClrIntrinsic("GetMethods")
    fun getMethods(flags: StarProjectionBindingFlags): Array<StarProjectionMethod>

    @kotlin.clr.ClrIntrinsic("GetMethod")
    fun functionInvoke(name: String): StarProjectionMethod?

    @kotlin.clr.ClrIntrinsic("GetConstructors")
    fun getConstructors(flags: StarProjectionBindingFlags): Array<StarProjectionConstructor>

    @kotlin.clr.ClrIntrinsic("GetInterfaces")
    fun getInterfaces(): Array<StarProjectionType>

    @kotlin.clr.ClrIntrinsic("IsAssignableFrom")
    fun isAssignableFrom(other: StarProjectionType): Boolean

    @kotlin.clr.ClrIntrinsic("IsInstanceOfType")
    fun isInstanceOfType(value: Any): Boolean
}

@PublishedApi
internal fun starProjectionTypeAcceptsNull(type: StarProjectionType): Boolean =
    !type.isValueType || clrNullableUnderlyingType(type) != null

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
    @kotlin.clr.ClrIntrinsic("Remove") fun remove(element: Any?)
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

// Reflection accepts Kotlin objects only when the selected parameter does.
// Delegate and native vector slots require the same conversions as direct calls.
private fun slotOperands(arguments: Array<Any?>, parameters: Array<StarProjectionParameter>): Array<Any?> =
    Array(arguments.size) { kotlinGenericSlot(arguments[it], parameters[it].parameterType) }

private fun needsSlotConversion(arguments: Array<Any?>): Boolean {
    for (argument in arguments) if (argument is KotlinFunctionSource || nativeArrayStorage(argument) !== argument) return true
    return false
}

internal fun StarProjectionMethod.invokeOperands(receiver: Any?, arguments: Array<Any?>): Any? =
    kotlinEnumBox(invoke(receiver, if (needsSlotConversion(arguments)) slotOperands(arguments, getParameters()) else arguments), returnType)

@PublishedApi
internal fun starProjectionInvoke(
    receiver: Any,
    closedViewHint: StarProjectionType?,
    methodTypeArguments: Array<StarProjectionType>,
    arguments: Array<Any?>,
    definition: StarProjectionMethod,
): Any? {
    val owner = checkNotNull(definition.declaringType)
    // An already constructed MethodInfo selects the CLR interface application
    // as well as the MethodDef. Only an open definition needs runtime closure.
    var method = if (owner.isGenericTypeDefinition) {
        val closedOwner = starProjectionClosedView(receiver.starProjectionRuntimeType(), owner, closedViewHint)
            ?: throw ClassCastException("Value is not an instance of " + owner.fullName)
        closedOwner.closeMember(definition) as StarProjectionMethod
    } else definition
    if (methodTypeArguments.size != 0) method = method.makeGenericMethod(methodTypeArguments)
    try {
        return method.invokeOperands(receiver, arguments)
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

// An alias instance body has a selected static implementation with a receiver parameter. Its receiver-dependent
// method slots must close over the actual CLR view, not the source projection's nominal approximation. All other
// slots retain the compiler-authored arguments. The selected declaration never depends on argument values.
@PublishedApi
internal fun starProjectionInvokeStaticHelper(
    method: StarProjectionMethod,
    authoredTypeArguments: Array<StarProjectionType>,
    receiverIndex: Int,
    arguments: Array<Any?>,
): Any? {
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
        return target.invokeOperands(null, arguments)
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

@PublishedApi
internal fun starProjectionInvokeStaticHelperUnit(
    method: StarProjectionMethod,
    authoredTypeArguments: Array<StarProjectionType>,
    receiverIndex: Int,
    arguments: Array<Any?>,
) {
    starProjectionInvokeStaticHelper(method, authoredTypeArguments, receiverIndex, arguments)
}

// Only the listed method slots lost their joint CLR proof in projected storage.
// Operands supply type arguments for the compiler-selected definition, never a
// different overload. The caller evaluates each operand once.
@PublishedApi
internal fun starProjectionInvokeIntersection(
    receiver: Any?, declaringType: StarProjectionType, definition: StarProjectionMethod,
    authored: Array<StarProjectionType>, slots: IntArray, facets: Array<StarProjectionType>,
    arguments: Array<Any?>, captureOwners: Array<StarProjectionType>?, capturePlan: IntArray?,
): Any? {
    val target = starProjectionCloseIntersection(declaringType, definition,
        authored, slots, facets, arguments, null, captureOwners, capturePlan)
    // MethodInfo.Invoke would silently substitute default(T) for a null value-type argument.
    if (null in arguments) {
        val parameters = target.getParameters()
        for (index in arguments.indices)
            if (arguments[index] == null) requireClosedNullParameter(parameters[index].parameterType)
    }
    try {
        return target.invokeOperands(receiver, arguments)
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

private fun starProjectionCloseIntersection(
    declaringType: StarProjectionType, definition: StarProjectionMethod,
    authored: Array<StarProjectionType>, slots: IntArray, facets: Array<StarProjectionType>,
    arguments: Array<Any?>, physicalSlots: Array<StarProjectionType?>?,
    captureOwners: Array<StarProjectionType>?, capturePlan: IntArray?,
): StarProjectionMethod {
    val selected = if (declaringType == definition.declaringType) definition
        else declaringType.closeMember(definition) as StarProjectionMethod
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
    adapter: StarProjectionType, declaringType: StarProjectionType, definition: StarProjectionMethod?,
    authored: Array<StarProjectionType>, slots: IntArray, facets: Array<StarProjectionType>,
    arguments: Array<Any?>, physicalSlots: Array<StarProjectionType?>,
    captureOwners: Array<StarProjectionType>?, capturePlan: IntArray?, scalarNulls: IntArray?,
): Any? {
    val method = if (slots.isEmpty() && scalarNulls == null) {
        // The adapter already calls the selected MethodDef. A capture fixes its type arguments
        // directly; only intersection proofs or a null-parameter check need the method itself.
        val captured = starProjectionCollectCaptures(authored.size, arguments, captureOwners, capturePlan)
        if (captured == null) authored else Array<StarProjectionType>(authored.size) { captured[it] ?: authored[it] }
    } else {
        val selected = starProjectionCloseIntersection(declaringType, definition!!,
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
    receiver: Any?, declaringType: StarProjectionType, definition: StarProjectionMethod,
    authored: Array<StarProjectionType>, slots: IntArray, facets: Array<StarProjectionType>,
    arguments: Array<Any?>, captureOwners: Array<StarProjectionType>?, capturePlan: IntArray?,
) {
    starProjectionInvokeIntersection(receiver, declaringType, definition, authored, slots, facets,
        arguments, captureOwners, capturePlan)
}

private fun starProjectionBindCapture(inferred: Array<StarProjectionType?>, argument: Any?, owner: StarProjectionType,
    position: Int, slot: Int, nullableSlot: Int) {
    // Native class tokens represent T directly; other values expose their
    // declared construction, not necessarily their own TypeDef's arguments.
    val actual = if (argument is StarProjectionType && (RepresentedTypeConstruction::class as StarProjectionType).isAssignableFrom(owner)) representedClassStorage(argument)
        else if (argument == null) null
        else if (owner == ProjectedArrayVector::class as StarProjectionType) {
            // The declared CLR vector supplies the number of levels, not
            // the value. A single int[][] can witness either Int or IntArray.
            var element = argument.starProjectionRuntimeType().getElementType()
            var level = 0
            while (level < position) {
                element = element?.getElementType()
                level++
            }
            element
        }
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

// The compiler selects the operation and fixes its other method and owner slots.
// An executor supplies only the one remaining, independently captured type.
@PublishedApi
internal interface CapturedOperation {
    fun <T> applyCaptured(arguments: Array<Any?>): Any?
}

private interface CapturedExecutor {
    fun run(operation: CapturedOperation, arguments: Array<Any?>): Any?
}

private class CapturedTypeExecutor<T> : CapturedExecutor {
    override fun run(operation: CapturedOperation, arguments: Array<Any?>): Any? =
        operation.applyCaptured<T>(arguments)
}

@kotlin.clr.ClrTypeAlias("System.Runtime.CompilerServices.ConditionalWeakTable")
private class CapturedExecutorTable<K : Any, V : Any> {
    constructor()
    @kotlin.clr.ClrIntrinsic("TryAdd") fun tryAdd(key: K, value: V): Boolean = error("CLR binding")
    @kotlin.clr.ClrIntrinsic("TryGetValue") fun find(key: K, value: ClrRef<V?>): Boolean = error("CLR binding")
}

private object CapturedExecutors {
    // The key is the exact CLR runtime type. Keeping the executor behind a
    // weak key allows its closed generic type and assembly to be collected.
    val table = CapturedExecutorTable<StarProjectionType, CapturedExecutor>()
}

@kotlin.clr.ClrIntrinsic("System.Runtime.CompilerServices.RuntimeFeature.get_IsDynamicCodeSupported")
private fun capturedDynamicCodeSupported(): Boolean = error("CLR binding")

private fun capturedExecutor(type: StarProjectionType): CapturedExecutor? {
    var executor: CapturedExecutor? = null
    CapturedExecutors.table.find(type, byref(executor))
    return executor
}

@PublishedApi
internal fun <T> supplyCapturedType(type: StarProjectionType) {
    // The compiler passes typeof(T), not a type recovered from a value.
    if (!capturedDynamicCodeSupported() && capturedExecutor(type) == null)
        CapturedExecutors.table.tryAdd(type, CapturedTypeExecutor<T>())
}

// A captured invocation carries explicit argument witnesses and method-slot ownership. Other slots retain the
// compiler-authored type arguments, even if variance permits a witness to expose a different physical view.
@PublishedApi
internal fun starProjectionInvokeCapturedHelper(
    method: StarProjectionMethod,
    authoredTypeArguments: Array<StarProjectionType>,
    capturedOwners: Array<StarProjectionType>?,
    capturePlan: IntArray?,
    arguments: Array<Any?>,
    operation: Any?,
): Any? {
    val inferred = starProjectionCollectCaptures(authoredTypeArguments.size, arguments, capturedOwners, capturePlan)
    if (operation != null && inferred != null && !capturedDynamicCodeSupported()) {
        // An operation is emitted only for one independent capture, with no nullable companion.
        val type = inferred[capturePlan!![2]]
        val executor = if (type != null) capturedExecutor(type) else null
        if (executor != null) return executor.run(operation as CapturedOperation, arguments)
    }
    val parameters = method.getParameters()
    if (!method.isStatic || parameters.size != arguments.size)
        throw IllegalStateException("Projected helper declaration does not match its call")
    val closedArguments = if (inferred == null) authoredTypeArguments else Array<StarProjectionType>(authoredTypeArguments.size) { slot ->
        inferred[slot] ?: authoredTypeArguments[slot]
    }
    val target = if (closedArguments.isEmpty()) method else method.makeGenericMethod(closedArguments)
    try {
        return target.invokeOperands(null, arguments)
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

@PublishedApi
internal fun starProjectionInvokeCapturedHelperUnit(
    method: StarProjectionMethod,
    authoredTypeArguments: Array<StarProjectionType>,
    capturedOwners: Array<StarProjectionType>?,
    capturePlan: IntArray?,
    arguments: Array<Any?>,
    operation: Any?,
) {
    starProjectionInvokeCapturedHelper(method, authoredTypeArguments, capturedOwners, capturePlan, arguments, operation)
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
    closedViewHint: StarProjectionType?,
    methodTypeArguments: Array<StarProjectionType>,
    arguments: Array<Any?>,
    definition: StarProjectionMethod,
): StarProjectionInvocationOutcome = try {
    StarProjectionInvocationOutcome(
        starProjectionInvoke(receiver, closedViewHint, methodTypeArguments, arguments, definition),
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
    closedViewHint: StarProjectionType?,
    methodTypeArguments: Array<StarProjectionType>,
    arguments: Array<Any?>,
    definition: StarProjectionMethod,
) {
    starProjectionInvoke(receiver, closedViewHint, methodTypeArguments, arguments, definition)
}

// A member result can itself be a delegate whose closed generic signature contains the hidden owner argument.
// bir2cir wraps it in a statically typed Kotlin-facing closure; only this boundary sees the opaque CLR delegate.
@PublishedApi
internal fun starProjectionInvokeDelegate(receiver: Any?, arguments: Array<Any?>): Any? = try {
    val operands = if (!needsSlotConversion(arguments)) arguments
        else slotOperands(arguments, receiver!!.starProjectionRuntimeType().functionInvoke("Invoke")!!.getParameters())
    val result = (receiver as StarProjectionDelegate).dynamicInvoke(operands)
    if (result is NativeEnumValue) kotlinEnumBox(result, receiver.starProjectionRuntimeType().functionInvoke("Invoke")!!.returnType)
    else result
} catch (failure: StarProjectionInvocationException) {
    throw (failure.innerException ?: failure)
}

// CLR has no syntax for constructing G<Capture> when the capture arrives through a Kotlin G<*> value. The compiler
// supplies the open constructor. Runtime operands infer its owner arguments, never the overload.
@PublishedApi
internal fun starProjectionConstruct(
    openConstructor: StarProjectionConstructor,
    fallbackTypeArguments: Array<StarProjectionType>,
    arguments: Array<Any?>,
): Any? {
    val openGenericType = openConstructor.declaringType
        ?: throw IllegalStateException("Projected constructor lacks a declaring type")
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
    val target = closedOwner.closeMember(openConstructor) as StarProjectionConstructor
    try {
        return target.invoke(if (needsSlotConversion(arguments)) slotOperands(arguments, target.getParameters()) else arguments)
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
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

@PublishedApi
internal fun starProjectionGetField(
    receiver: Any,
    definition: StarProjectionField,
    closedViewHint: StarProjectionType?,
): Any? {
    val field = starProjectionCloseField(receiver, definition, closedViewHint)
    return kotlinEnumBox(field.getValue(receiver), field.fieldType)
}

@PublishedApi
internal fun starProjectionSetField(
    receiver: Any,
    definition: StarProjectionField,
    closedViewHint: StarProjectionType?,
    value: Any?,
) {
    val field = starProjectionCloseField(receiver, definition, closedViewHint)
    field.setValue(receiver, kotlinGenericSlot(value, field.fieldType))
}

private fun starProjectionCloseField(
    receiver: Any,
    definition: StarProjectionField,
    closedViewHint: StarProjectionType?,
): StarProjectionField {
    val openOwner = definition.declaringType ?: throw IllegalStateException("Field has no declaring type")
    if (!openOwner.isGenericTypeDefinition) return definition
    val closedOwner = starProjectionClosedView(receiver.starProjectionRuntimeType(), openOwner, closedViewHint)
        ?: throw ClassCastException("Value is not an instance of " + openOwner.fullName)
    return closedOwner.closeMember(definition) as StarProjectionField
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

// CLR array casts compare reduced element types, including inside jagged arrays.
// Preserve Kotlin enum identity without changing primitive storage views or
// the separate Kotlin rules for erased and star-projected reference components.
@PublishedApi
internal fun arrayEnumComponentsAgree(actual: StarProjectionType, target: StarProjectionType): Boolean {
    var from = actual
    var to = target
    while (from != to && from.isArray && to.isArray) {
        from = from.getElementType()!!
        to = to.getElementType()!!
    }
    return from == to || !from.isValueType || !to.isValueType || (!from.isEnum && !to.isEnum)
}

// Inlining can erase a static collection view to System.Object. Only a view that
// still carries its element argument can prefer one of the receiver's CLR faces.
private fun preferredCollectionElement(view: StarProjectionType?): StarProjectionType? =
    view?.getGenericArguments()?.singleOrNull()

internal fun mutableListSelection(receiver: Any, sourceWitness: Any?): ProjectedViewSelection =
    projectedViewSelection(receiver, sourceWitness as? StarProjectionType, 6)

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

internal fun rawListIsMapStorage(receiver: Any): Boolean {
    for (face in collectionMapStorageFaces(receiver.starProjectionRuntimeType())) {
        if (face == (StarProjectionRawList::class as StarProjectionType)) return true
    }
    return false
}

// Prefer the read-only contract and fall back to its mutable counterpart. A List's parent Collection
// closure can be independent even when the same object also exposes dictionary entry storage.
internal fun findErasedProjectedView(receiver: Any, preferred: StarProjectionType, fallback: StarProjectionType,
    excludeDictionaryStorage: Boolean = false, elementWitness: StarProjectionType? = null,
    failOnAmbiguity: Boolean = true, requiredElement: StarProjectionType? = null,
    includeRawList: Boolean = false): StarProjectionType? {
    val runtimeType = receiver.starProjectionRuntimeType()
    val interfaces = runtimeType.getInterfaces()
    val listView = preferred == (System.Collections.Generic.IReadOnlyList::class as StarProjectionType)
        || preferred == (System.Collections.Generic.IList::class as StarProjectionType)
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
        val definition = candidate.getGenericTypeDefinition()
        if (definition != preferred && definition != fallback) continue
        if (requiredElement != null && candidate.getGenericArguments()[0] != requiredElement) continue
        if (listView && hasExactFace(storageFaces, candidate)) continue
        if (excludeDictionaryStorage) {
            var dictionaryParent = hasExactFace(storageFaces, candidate)
            var independentParent = false
            for (root in interfaces) {
                if (!root.isGenericType) continue
                val rootDefinition = root.getGenericTypeDefinition()
                val dictionary = rootDefinition == (System.Collections.Generic.IDictionary::class as StarProjectionType)
                    || rootDefinition == (System.Collections.Generic.IReadOnlyDictionary::class as StarProjectionType)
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
                throw IllegalStateException("Ambiguous projected view " + preferred.fullName)
            }
            preferredMatch = candidate
        } else if (definition == fallback) {
            if (fallbackMatch != null && fallbackMatch != candidate) {
                if (!failOnAmbiguity) return null
                throw IllegalStateException("Ambiguous projected view " + fallback.fullName)
            }
            fallbackMatch = candidate
        }
    }
    // Preference chooses between two representations of the same element closure, not between
    // unrelated contracts. Distinct element types remain ambiguous across the two definitions too.
    if (preferredMatch != null && fallbackMatch != null
        && !sameProjectedArguments(preferredMatch, fallbackMatch)) {
        if (!failOnAmbiguity) return null
        throw IllegalStateException("Ambiguous projected view " + preferred.fullName + " or " + fallback.fullName)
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
    return when (view.getGenericTypeDefinition()) {
        (System.Collections.Generic.IReadOnlyList::class as StarProjectionType), (System.Collections.Generic.IList::class as StarProjectionType),
        (System.Collections.Generic.IReadOnlySet::class as StarProjectionType), (System.Collections.Generic.ISet::class as StarProjectionType) -> true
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
    val selection = projectedViewSelection(receiver, null, 0)
    // Preserve an existing generic view (and ambiguity errors). Raw Count supplies a capability only when
    // neither generic collection face exists. Native getter exceptions must not be unwrapped as reflection failures.
    if (selection.view == null) {
        if (receiver is StarProjectionRawCollection) return receiver.count
        throw UnsupportedOperationException("Projected receiver has no System.Collections.Generic.IReadOnlyCollection`1"
            + " or System.Collections.Generic.ICollection`1 surface")
    }
    return projectedViewCount(receiver, selection)
}

@PublishedApi
internal fun projectedListCountErased(receiver: Any): Int = projectedListViewCount(receiver, null)

private fun projectedListViewCount(receiver: Any, preferred: StarProjectionType?): Int {
    val selection = projectedViewSelection(receiver, preferred, 3)
    if (selection.view == null && receiver is StarProjectionRawList && !selection.rawListIsStorage(receiver)) return receiver.count
    if (selection.view == null) throw UnsupportedOperationException("Projected receiver has no CLR List surface")
    return projectedViewCount(receiver, selection)
}

@PublishedApi
internal fun projectedSetCountErased(receiver: Any): Int = projectedSetViewCount(receiver, null)

@PublishedApi
internal fun projectedSetViewCount(receiver: Any, sourceWitness: Any?): Int {
    // Kotlin Set uses the Collection ABI plus a nominal classifier; only foreign Sets
    // use CLR Set interfaces. Keep the authored Kotlin Count contract authoritative.
    val selection = projectedViewSelection(receiver, sourceWitness as StarProjectionType?, 1)
    if (selection.view == null) throw UnsupportedOperationException("Projected receiver has no CLR Set surface")
    return projectedViewCount(receiver, selection)
}

internal fun projectedSetFamily(receiver: Any, sourceWitness: Any?,
    failOnAmbiguity: Boolean = true): StarProjectionType? {
    // The operation supplies its static view preference. No originating view survives opaque value transport.
    val element = preferredCollectionElement(sourceWitness as StarProjectionType?)
    return if (receiver is KotlinSetClassifier)
        findErasedProjectedView(receiver,
            (System.Collections.Generic.IReadOnlyCollection::class as StarProjectionType), (System.Collections.Generic.ICollection::class as StarProjectionType),
            excludeDictionaryStorage = true, elementWitness = element, failOnAmbiguity = failOnAmbiguity)
    else findErasedProjectedView(receiver,
        (System.Collections.Generic.IReadOnlySet::class as StarProjectionType), (System.Collections.Generic.ISet::class as StarProjectionType),
        elementWitness = element, failOnAmbiguity = failOnAmbiguity)
}

@PublishedApi
internal fun projectedSetEnumeratorErased(receiver: Any, sourceWitness: Any?): Any {
    val selection = projectedViewSelection(receiver, sourceWitness as StarProjectionType?, 1)
    if (selection.view == null) throw UnsupportedOperationException("Projected receiver has no CLR Set surface")
    return projectedViewEnumerator(receiver, selection)
}

// The uncached selection. Callers use projectedViewSelection, which remembers it per runtime type and static view.
internal fun selectProjectedView(receiver: Any, preferred: StarProjectionType?, family: Int): ProjectedViewSelection {
    val element = preferredCollectionElement(preferred)
    val view = when (family) {
        0 -> findErasedProjectedView(receiver,
            (System.Collections.Generic.IReadOnlyCollection::class as StarProjectionType), (System.Collections.Generic.ICollection::class as StarProjectionType),
            excludeDictionaryStorage = true, elementWitness = element)
        1 -> projectedSetFamily(receiver, preferred)
        3 -> findErasedProjectedView(receiver,
            (System.Collections.Generic.IReadOnlyList::class as StarProjectionType), (System.Collections.Generic.IList::class as StarProjectionType), elementWitness = element)
        else -> {
            val definition = when (family) {
                4 -> (System.Collections.Generic.ISet::class as StarProjectionType)
                5 -> (System.Collections.Generic.ICollection::class as StarProjectionType)
                6 -> (System.Collections.Generic.IList::class as StarProjectionType)
                else -> (System.Collections.Generic.IEnumerable::class as StarProjectionType)
            }
            findErasedProjectedView(receiver, definition, definition,
                excludeDictionaryStorage = family != 4, elementWitness = element)
        }
    }
    return ProjectedViewSelection(family, view)
}

private fun projectedOperationFamily(receiver: Any, sourceWitness: Any?, family: Int): StarProjectionType? =
    if (family == 2 || family == 3) null
        else projectedViewSelection(receiver, sourceWitness as StarProjectionType?, family).view

@kotlin.clr.ClrTypeAlias("System.Collections.Generic.IReadOnlySet")
private interface ExactSet<P> {
    @kotlin.clr.ClrVirtualArrayPublication
    fun Contains(value: P): Boolean
}
@kotlin.clr.ClrTypeAlias("System.Collections.Generic.ISet")
private interface ExactMutableSet<P>
@kotlin.clr.ClrTypeAlias("System.Collections.Generic.ICollection")
internal interface MembershipParent<P> {
    @kotlin.clr.ClrVirtualArrayPublication
    fun Contains(value: P): Boolean
    @kotlin.clr.ClrVirtualArrayPublication
    fun Remove(value: P): Boolean
    @kotlin.clr.ClrVirtualArrayPublication
    fun Add(value: P)
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Count")
    val count: Int
}

// Same closed ICollection.Add slot, used only where exact ArrayList storage
// proves the standard List body stores the operand without a callback.
@kotlin.clr.ClrTypeAlias("System.Collections.Generic.ICollection")
private interface ArrayListStorageAdd<P> {
    fun Add(value: P)
}

// Only a Set supplies native membership. In particular, an IList<T>.Contains
// is not evidence that it implements Kotlin equality.
@Suppress("UNCHECKED_CAST")
internal fun <P> exactMembership(receiver: Any, family: Int, element: Any?, token: Any): Boolean? {
    if (family == 3 || family == 6) return null
    val readOnly = if (family == 0 || family == 1) receiver as? ExactSet<P> else null
    if (readOnly == null && receiver as? ExactMutableSet<P> == null) return null
    val parameter = token as StarProjectionType
    val physical = kotlinGenericSlot(element, parameter)
    if (!nativeSlotAccepts(parameter, physical)) return false
    return if (readOnly != null) readOnly.Contains(physical as P)
        else (receiver as MembershipParent<P>).Contains(physical as P)
}

internal fun nativeSlotAccepts(parameter: StarProjectionType, physical: Any?): Boolean =
    if (physical == null) starProjectionTypeAcceptsNull(parameter)
    else parameter.isInstanceOfType(physical)

@PublishedApi
@kotlin.clr.ClrRetainMethodMetadata("Contains(`0)", System.Collections.Generic.IReadOnlySet::class)
@kotlin.clr.ClrRetainMethodMetadata("Contains(`0)", System.Collections.Generic.ICollection::class)
internal fun projectedMembershipContainsErased(receiver: Any, sourceWitness: Any?, family: Int, element: Any?): Boolean? {
    // Authored default bodies may call the collection helpers themselves. They
    // retain Kotlin dispatch/iteration, rather than recursing through their slots.
    if (receiver is KotlinCollectionDefaultSlots) return null
    // List membership retains its existing equality/iteration default. The new
    // native operation here belongs to a Set, including a Collection view of it.
    if (family == 6) return null
    var view = projectedOperationFamily(receiver, sourceWitness, family) ?: return null
    if (family == 0 || family == 5) {
        val definition = if (family == 5) (System.Collections.Generic.ISet::class as StarProjectionType)
            else (System.Collections.Generic.IReadOnlySet::class as StarProjectionType)
        view = findErasedProjectedView(receiver, definition, (System.Collections.Generic.ISet::class as StarProjectionType),
            requiredElement = view.getGenericArguments()[0]) ?: return null
    }
    val parameter = view.getGenericArguments()[0]
    val definition = view.getGenericTypeDefinition()
    var contains: StarProjectionMethod? = null
    if (definition == (System.Collections.Generic.IReadOnlySet::class as StarProjectionType)) {
        contains = erasedProjectedMethod(view, "Contains", 1)
    } else if (definition == (System.Collections.Generic.ISet::class as StarProjectionType)) {
        // ISet inherits Contains from its own ICollection<T> parent, not an
        // unrelated collection or a same-named public method on the receiver.
        contains = erasedProjectedMethod(mutableParent(view), "Contains", 1)
    }
    val selected = contains ?: return null
    val physical = kotlinGenericSlot(element, parameter)
    if (!nativeSlotAccepts(parameter, physical)) return false
    return invokeObservedInterface(selected, receiver, arrayOf(physical)) as Boolean
}

@DynamicDependencyByName(DynamicallyAccessedMemberTypes.PublicMethods, "System.Collections.Generic.IEnumerable`1", "System.Runtime")
internal fun projectedFamilyEnumeratorMethod(family: StarProjectionType): StarProjectionMethod {
    var enumerable: StarProjectionType? = null
    for (parent in family.getInterfaces()) {
        if (!parent.isGenericType
            || parent.getGenericTypeDefinition() != (System.Collections.Generic.IEnumerable::class as StarProjectionType)) continue
        if (enumerable != null && enumerable != parent)
            throw IllegalStateException("Ambiguous collection enumerable parent")
        enumerable = parent
    }
    val selected = enumerable ?: throw UnsupportedOperationException("Collection has no generic enumerable parent")
    return erasedProjectedMethod(selected, "GetEnumerator", 0)
}

private fun projectedViewEnumerator(receiver: Any, selection: ProjectedViewSelection): Any =
    invokeProjectedEnumerator(receiver, selection.enumerator(), selection.family)

internal fun missingProjectedEnumerator(family: Int): Nothing =
    throw IllegalStateException(if (family == 2) "Iterable GetEnumerator returned null" else "Collection GetEnumerator returned null")

private fun invokeProjectedEnumerator(receiver: Any, method: StarProjectionMethod, family: Int): Any = try {
    method.invoke(receiver, projectedNoArguments) ?: missingProjectedEnumerator(family)
} catch (failure: StarProjectionInvocationException) {
    throw (failure.innerException ?: failure)
}

private val projectedNoArguments = emptyArray<Any?>()

/** A selected cursor's value contract, independent of advancement and disposal. */
@PublishedApi
internal class ProjectedEnumeratorCurrent internal constructor(
    private val enumerator: Any, private val getter: StarProjectionMethod
) {
    fun current(): Any? {
        // Only an actual compiler-owned adapter exposes this capability. A
        // foreign cursor's raw Current can disagree with its selected generic slot.
        if (enumerator is KotlinErasedEnumerator) return enumerator.dotktCurrentValue()
        return try {
            kotlinEnumBox(getter.invoke(enumerator, projectedNoArguments), getter.returnType)
        } catch (failure: StarProjectionInvocationException) {
            throw (failure.innerException ?: failure)
        }
    }
}

@DynamicDependencyByName(DynamicallyAccessedMemberTypes.PublicMethods, "System.Collections.Generic.IEnumerator`1", "System.Runtime")
internal fun projectedEnumeratorCurrent(enumerator: Any, selectedGetEnumerator: StarProjectionMethod): ProjectedEnumeratorCurrent =
    ProjectedEnumeratorCurrent(enumerator, erasedProjectedMethod(selectedGetEnumerator.returnType, "get_Current", 0))

@PublishedApi
internal fun projectedViewIterator(receiver: Any, preferredView: Any?, family: Int): Iterator<Any?>? {
    val selection = projectedViewSelection(receiver, preferredView as StarProjectionType?, family)
    if (selection.view == null) {
        if (family == 1) throw UnsupportedOperationException("Projected receiver has no CLR Set surface")
        return null
    }
    return selectedViewIterator(receiver, selection)
}

internal fun selectedViewIterator(receiver: Any, selection: ProjectedViewSelection): Iterator<Any?> {
    kotlin.collections.arrayListReadCursor<Any?>(receiver)?.let { return it }
    if (selection.view == null) return kotlin.collections.iteratorOverRawEnumerable(receiver)
    val cursor = projectedViewEnumerator(receiver, selection)
    return kotlin.collections.KotlinIteratorOverRawEnumerator(cursor as kotlin.collections.ClrRawEnumerator,
        projectedEnumeratorCurrent(cursor, selection.enumerator()))
}

@PublishedApi
internal fun projectedViewEnumeratorErased(receiver: Any, preferredView: Any?, family: Int): Any? {
    if (family == 1) return projectedSetEnumeratorErased(receiver, preferredView)
    val selection = projectedViewSelection(receiver, preferredView as StarProjectionType?, family)
    return if (selection.view == null) null else projectedViewEnumerator(receiver, selection)
}

internal fun projectedCollectionFamily(receiver: Any, preferred: StarProjectionType?): StarProjectionType? =
    projectedViewSelection(receiver, preferred, 0).view

@PublishedApi
internal fun projectedViewCountErased(receiver: Any, preferredView: Any?, family: Int): Int {
    if (family == 1) return projectedSetViewCount(receiver, preferredView)
    val preferred = preferredView as StarProjectionType?
    if (family == 3) return projectedListViewCount(receiver, preferred)
    if (family == 6) return selectedMutableListCount(receiver, mutableListSelection(receiver, preferred))
    val mutable = family == 4 || family == 5
    val selection = projectedViewSelection(receiver, preferred, if (mutable) family else 0)
    if (selection.view != null) return projectedViewCount(receiver, selection)
    if (family != 4 && receiver is StarProjectionRawCollection) return receiver.count
    throw UnsupportedOperationException(if (mutable) "Projected receiver has no mutable CLR collection surface"
        else "Projected receiver has no CLR Collection surface")
}

@PublishedApi
internal fun projectedMutableListCountErased(receiver: Any): Int =
    selectedMutableListCount(receiver, mutableListSelection(receiver, null))

internal fun selectedMutableListCount(receiver: Any, selection: ProjectedViewSelection): Int {
    if (selection.view == null && receiver is StarProjectionRawList && !selection.rawListIsStorage(receiver)) return receiver.count
    if (selection.view == null) throw UnsupportedOperationException("Projected receiver has no mutable CLR List surface")
    return projectedViewCount(receiver, selection)
}

@PublishedApi
internal fun projectedMutableSetCountErased(receiver: Any): Int {
    if (receiver is KotlinMutableSetClassifier) return projectedMutableCollectionCountErased(receiver)
    val selection = projectedViewSelection(receiver, null, 4)
    if (selection.view == null) throw UnsupportedOperationException("Projected receiver has no mutable CLR Set surface")
    return projectedViewCount(receiver, selection)
}

// Follow the selected family to its actual parent Count declaration. Unrelated Collection
// implementations on the original receiver cannot change that family's size.
@DynamicDependencyByName(DynamicallyAccessedMemberTypes.PublicProperties, "System.Collections.Generic.IReadOnlyCollection`1", "System.Runtime")
private fun projectedParentCountGetter(view: StarProjectionType, collectionType: StarProjectionType): StarProjectionMethod {
    if (view.isGenericType && view.getGenericTypeDefinition() == collectionType)
        return erasedProjectedMethod(view, "get_Count", 0)
    var getter: StarProjectionMethod? = null
    for (parent in view.getInterfaces()) {
        if (!parent.isGenericType || parent.getGenericTypeDefinition() != collectionType) continue
        for (method in parent.getMethods()) {
            if (method.name != "get_Count" || method.getParameters().size != 0) continue
            if (getter != null) throw IllegalStateException("Ambiguous parent Count slot")
            getter = method
        }
    }
    return getter ?: throw IllegalStateException("Missing parent Count slot")
}

@DynamicDependencyByName(DynamicallyAccessedMemberTypes.PublicProperties, "System.Collections.Generic.ICollection`1", "System.Runtime")
internal fun projectedParentCollectionCount(receiver: Any, view: StarProjectionType): Int {
    return try {
        projectedViewCountGetter(view).invoke(receiver, projectedNoArguments) as Int
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

// A read-only family counts through its read-only parent, and every other one through ICollection<T>.
@DynamicDependencyByName(DynamicallyAccessedMemberTypes.PublicProperties, "System.Collections.Generic.ICollection`1", "System.Runtime")
internal fun projectedViewCountGetter(view: StarProjectionType): StarProjectionMethod =
    projectedParentCountGetter(view, when (view.getGenericTypeDefinition()) {
        (System.Collections.Generic.IReadOnlyCollection::class as StarProjectionType), (System.Collections.Generic.IReadOnlyList::class as StarProjectionType),
        (System.Collections.Generic.IReadOnlySet::class as StarProjectionType),
        (System.Collections.Generic.IReadOnlyDictionary::class as StarProjectionType) -> (System.Collections.Generic.IReadOnlyCollection::class as StarProjectionType)
        else -> (System.Collections.Generic.ICollection::class as StarProjectionType)
    })

private fun projectedViewCount(receiver: Any, selection: ProjectedViewSelection): Int = try {
    selection.count().invoke(receiver, projectedNoArguments) as Int
} catch (failure: StarProjectionInvocationException) {
    throw (failure.innerException ?: failure)
}

// Read-only access can also select IList<T>, even if the application never uses a mutable-list operation.
@DynamicDependencyByName(DynamicallyAccessedMemberTypes.PublicProperties, "System.Collections.Generic.IList`1", "System.Runtime")
internal fun projectedListItemGetter(list: StarProjectionType): StarProjectionMethod =
    erasedProjectedMethod(list, "get_Item", 1)

internal fun StarProjectionType.isArrayListStorage(): Boolean =
    isGenericType && getGenericTypeDefinition() === System.Collections.Generic.List::class as StarProjectionType

// Kotlin ArrayList shares its storage with BCL List. Only that exact type
// guarantees Count belongs to this indexer and cannot invoke user code.
@PublishedApi
internal fun checkedListIndex(receiver: Any, index: Int, insertion: Boolean): Int {
    if (receiver.starProjectionRuntimeType().isArrayListStorage()) {
        val size = (receiver as StarProjectionRawList).count
        if (insertion) AbstractList.checkPositionIndex(index, size)
        else AbstractList.checkElementIndex(index, size)
    }
    return index
}

private fun projectedListItem(receiver: Any, selection: ProjectedViewSelection, index: Int): Any? {
    // Only a declared compiler forwarder can name a Kotlin source getter.
    // Do not query a foreign object's dynamic cast hook for a compiler slot.
    if ((KotlinListGetSource::class as StarProjectionType).isAssignableFrom(receiver.starProjectionRuntimeType())) {
        val source = receiver as KotlinListGetSource
        if (source.dotktListUsesSourceGet(selection.view!!)) return source.dotktListGetValue(index)
    }
    checkedListIndex(receiver, index, false)
    val getter = selection.item()
    return try {
        kotlinEnumBox(getter.invoke(receiver, arrayOf(index)), getter.returnType)
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

// NativeAOT can remember the target of an interface call per calling method and receiver type, although two objects
// with dynamic interfaces can implement it differently. Keep the raw getter calls of the two list views apart.
@PublishedApi
@DynamicDependencyByName(DynamicallyAccessedMemberTypes.PublicProperties, "System.Collections.Generic.IReadOnlyList`1", "System.Runtime")
internal fun projectedListViewGetErased(receiver: Any, preferredView: Any?, index: Int): Any? {
    val selection = projectedViewSelection(receiver, preferredView as StarProjectionType?, 3)
    if (selection.view == null && receiver is StarProjectionRawList && !selection.rawListIsStorage(receiver)) return receiver.get(index)
    if (selection.view == null) throw UnsupportedOperationException("Projected receiver has no CLR List surface")
    return projectedListItem(receiver, selection, index)
}

@PublishedApi
internal fun projectedReadOnlyCollectionCountErased(receiver: Any): Int =
    projectedCollectionCountErased(receiver)

@PublishedApi
internal fun projectedMutableCollectionCountErased(receiver: Any): Int {
    val selection = projectedViewSelection(receiver, null, 5)
    if (selection.view == null) {
        if (receiver is StarProjectionRawCollection) return receiver.count
        throw UnsupportedOperationException("Projected receiver has no mutable CLR Collection surface")
    }
    return projectedViewCount(receiver, selection)
}

// Follow the selected IList/ISet to its own ICollection, never a different
// ICollection implemented by the same object.
internal fun mutableParent(view: StarProjectionType): StarProjectionType {
    val definition = (System.Collections.Generic.ICollection::class as StarProjectionType)
    if (view.getGenericTypeDefinition() == definition) return view
    val parameter = view.getGenericArguments()[0]
    for (parent in view.getInterfaces()) {
        if (parent.isGenericType && parent.getGenericTypeDefinition() == definition
            && parent.getGenericArguments()[0] == parameter) return parent
    }
    throw IllegalStateException("Missing mutable collection parent")
}

// A statically supplied invariant ICollection<P> is itself the contract.
// Do not apply discovery exclusions (e.g. dictionary storage) to that slot.
@Suppress("UNCHECKED_CAST")
internal fun <P> mutationToken(receiver: Any, preferred: Any?, family: Int, physical: Any?): Any? {
    if (physical == null) return null
    val exact = if (family == 5) (receiver as? MembershipParent<P>) != null
        else canUseExactView(receiver, preferred, family)
    return if (exact) physical else null
}

// Only a validated raw IList has no generic parent. Ambiguous generic
// views have already failed before reaching this point.
internal fun mutationParent(selection: ProjectedViewSelection): StarProjectionType? =
    selection.view?.let { mutableParent(it) }

internal fun mutableEnumerableParent(receiver: Any, enumerable: StarProjectionType?, explicit: Boolean): ProjectedViewSelection? {
    val element = preferredCollectionElement(enumerable) ?: return null
    val collection = (System.Collections.Generic.ICollection::class as StarProjectionType)
    val view = findErasedProjectedView(receiver, collection, collection, excludeDictionaryStorage = !explicit,
        requiredElement = element) ?: return null
    return ProjectedViewSelection(5, view)
}

// A Collection can use positions only on the List with this very same
// ICollection<T> parent. An unrelated List (including raw IList) is not proof.
internal fun indexedMutationView(receiver: Any, selection: ProjectedViewSelection): ProjectedViewSelection? {
    if (selection.family == 6) return selection
    if (selection.family != 5) return null
    val list = (System.Collections.Generic.IList::class as StarProjectionType)
    val view = findErasedProjectedView(receiver, list, list, requiredElement = selection.view!!.getGenericArguments()[0])
    return if (view == null) null else ProjectedViewSelection(6, view)
}

internal fun mutationSelection(receiver: Any, sourceWitness: Any?, family: Int): ProjectedViewSelection {
    val kind = if (family == 4 && receiver is KotlinMutableSetClassifier) 5 else family
    val selection = projectedViewSelection(receiver, sourceWitness as StarProjectionType?, kind)
    if (selection.view == null && family == 6 && receiver is StarProjectionRawList && !selection.rawListIsStorage(receiver))
        return selection
    if (selection.view == null) throw UnsupportedOperationException("Projected receiver has no mutable CLR collection surface")
    return selection
}

@Suppress("UNCHECKED_CAST")
@kotlin.clr.ClrRetainMethodMetadata("Remove(`0)", System.Collections.Generic.ICollection::class)
internal fun <P> removeFromView(receiver: Any, selected: StarProjectionType?, element: Any?, exact: Any?): Boolean {
    if (selected == null && exact == null) {
        val raw = receiver as StarProjectionRawList
        val before = raw.count
        raw.remove(element)
        return before != raw.count
    }
    val parameter = exact as StarProjectionType? ?: selected!!.getGenericArguments()[0]
    val physical = kotlinGenericSlot(element, parameter)
    if (!nativeSlotAccepts(parameter, physical)) return false
    kotlin.collections.arrayListRemoveByEquality(receiver, element)?.let { return it }
    if (selected == null) return (receiver as MembershipParent<P>).Remove(physical as P)
    return invokeObservedInterface(erasedProjectedMethod(selected, "Remove", 1), receiver, arrayOf(physical)) as Boolean
}

@PublishedApi
@kotlin.clr.ClrRetainMethodMetadata("Clear()", System.Collections.Generic.ICollection::class)
@kotlin.clr.ClrRetainMethodMetadata("Add(`0)", System.Collections.Generic.ICollection::class)
internal fun mutableCollectionReplaceErased(receiver: Any, selected: StarProjectionType, elements: Array<Any?>) {
    val clear = erasedProjectedMethod(selected, "Clear", 0)
    val add = erasedProjectedMethod(selected, "Add", 1)
    try {
        clear.invoke(receiver, arrayOfNulls<Any?>(0))
        for (element in elements) add.invokeOperands(receiver, arrayOf(element))
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

@PublishedApi
internal fun mutableListGetErased(receiver: Any, index: Int, sourceWitness: Any? = null): Any? =
    selectedMutableListGet(receiver, index, mutableListSelection(receiver, sourceWitness))

internal fun selectedMutableListGet(receiver: Any, index: Int, selection: ProjectedViewSelection): Any? {
    if (selection.view == null && receiver is StarProjectionRawList && !selection.rawListIsStorage(receiver)) return receiver.get(index)
    if (selection.view == null) throw UnsupportedOperationException("Projected receiver has no mutable CLR List surface")
    return projectedListItem(receiver, selection, index)
}

@kotlin.clr.ClrRetainMethodMetadata("set_Item(System.Int32,`0)", System.Collections.Generic.IList::class)
internal fun selectedMutableListSet(receiver: Any, index: Int, element: Any?, selection: ProjectedViewSelection) {
    if (selection.view == null && receiver is StarProjectionRawList && !selection.rawListIsStorage(receiver)) {
        receiver.set(index, element)
        return
    }
    val list = selection.view ?: throw UnsupportedOperationException("Projected receiver has no mutable CLR List surface")
    try {
        erasedProjectedMethod(list, "set_Item", 2).invoke(receiver, arrayOf(index, writeOperand(list.getGenericArguments()[0], element)))
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

@PublishedApi
internal fun mutableListAddErased(receiver: Any, element: Any?, sourceWitness: Any?): Boolean {
    val slots = receiver as? KotlinMutableCollectionAddSlot
    if (slots != null) return slots.dotktAdd(element)
    return addToView<Any?>(receiver, mutationParent(mutationSelection(receiver, sourceWitness, 6)), element, null)
}

@Suppress("UNCHECKED_CAST")
@kotlin.clr.ClrRetainMethodMetadata("get_Count()", System.Collections.Generic.ICollection::class)
@kotlin.clr.ClrRetainMethodMetadata("Add(`0)", System.Collections.Generic.ICollection::class)
internal fun <P> addToView(receiver: Any, selected: StarProjectionType?, element: Any?, exact: Any?): Boolean {
    if (selected == null && exact == null) {
        val raw = receiver as StarProjectionRawList
        val before = raw.count
        raw.add(element)
        return before != raw.count
    }
    val parameter = exact as StarProjectionType? ?: selected!!.getGenericArguments()[0]
    val physical = writeOperand(parameter, element)
    val storage = receiver.starProjectionRuntimeType().isArrayListStorage()
    if (selected == null) {
        val collection = receiver as MembershipParent<P>
        val before = collection.count
        if (storage) (receiver as ArrayListStorageAdd<P>).Add(physical as P)
        else collection.Add(physical as P)
        return collection.count != before
    }
    val count = erasedProjectedMethod(selected, "get_Count", 0)
    val add = erasedProjectedMethod(selected, "Add", 1)
    val before = invokeSelectedInterface(count, receiver, projectedNoArguments) as Int
    val arguments = arrayOf(physical)
    if (storage) invokeSelectedInterface(add, receiver, arguments)
    else invokeObservedInterface(add, receiver, arguments)
    return (invokeSelectedInterface(count, receiver, projectedNoArguments) as Int) != before
}

// The CLR reflection binder can turn null into default(T) or widen a
// numeric operand. A Kotlin write must already fit the selected native slot.
private fun writeOperand(parameter: StarProjectionType, element: Any?): Any? {
    val physical = kotlinGenericSlot(element, parameter)
    if (!nativeSlotAccepts(parameter, physical)) throw ClassCastException()
    return physical
}

@PublishedApi
internal fun trySourceListInsert(receiver: Any, nativeFace: Any, index: Int, element: Any?): Boolean =
    receiver is KotlinListInsertSource && receiver.dotktTrySourceInsert(nativeFace, index, element)

@kotlin.clr.ClrRetainMethodMetadata("Insert(System.Int32,`0)", System.Collections.Generic.IList::class)
internal fun selectedMutableListInsert(receiver: Any, index: Int, element: Any?, selection: ProjectedViewSelection) {
    if (selection.view == null && receiver is StarProjectionRawList && !selection.rawListIsStorage(receiver)) {
        receiver.insert(index, element)
        return
    }
    val list = selection.view ?: throw UnsupportedOperationException("Projected receiver has no mutable CLR List surface")
    if (trySourceListInsert(receiver, list, index, element)) return
    checkedListIndex(receiver, index, true)
    try {
        erasedProjectedMethod(list, "Insert", 2).invoke(receiver, arrayOf(index, writeOperand(list.getGenericArguments()[0], element)))
    } catch (failure: StarProjectionInvocationException) {
        throw (failure.innerException ?: failure)
    }
}

@kotlin.clr.ClrRetainMethodMetadata("RemoveAt(System.Int32)", System.Collections.Generic.IList::class)
internal fun selectedMutableListRemoveAt(receiver: Any, index: Int, selection: ProjectedViewSelection) {
    if (selection.view == null && receiver is StarProjectionRawList && !selection.rawListIsStorage(receiver)) {
        receiver.removeAt(index)
        return
    }
    val list = selection.view ?: throw UnsupportedOperationException("Projected receiver has no mutable CLR List surface")
    try {
        erasedProjectedMethod(list, "RemoveAt", 1).invoke(receiver, arrayOf(index))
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
