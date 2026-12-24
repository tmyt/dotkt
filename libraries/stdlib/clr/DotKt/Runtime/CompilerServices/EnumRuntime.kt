package DotKt.Runtime.CompilerServices

// Compiler-owned comparison face for singleton-class enums. Keep it distinct from user-implemented CLR
// IComparable slots: Kotlin's final enum comparison always uses declaration order.
@PublishedApi
internal interface KotlinEnumComparison {
    fun compareEnumTo(other: Any): Int
    fun readEnumName(): String
    fun readEnumOrdinal(): Int
}

@PublishedApi
internal abstract class KotlinEnumComparable : Comparable<Any> {
    override fun compareTo(other: Any): Int = (this as KotlinEnumComparison).compareEnumTo(other)
}

@kotlin.clr.ClrTypeAlias("System.Enum")
internal interface NativeEnumValue {
    @kotlin.clr.ClrIntrinsic("Equals")
    fun nativeEquals(other: Any?): Boolean

    @kotlin.clr.ClrIntrinsic("GetHashCode")
    fun nativeHashCode(): Int
}

@kotlin.clr.ClrIntrinsic("System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode")
private fun enumIdentityHash(value: Any): Int = error("CLR binding")

// A selected Enum base implementation must not dispatch back through a rich entry's Object slot.
// Native CLR enums retain their value semantics, including separately boxed copies of the same value.
@PublishedApi
internal fun kotlinEnumEquals(receiver: Any, other: Any?): Boolean =
    if (receiver is NativeEnumValue) receiver.nativeEquals(other) else receiver === other

@PublishedApi
internal fun kotlinEnumHashCode(receiver: Any): Int =
    if (receiver is NativeEnumValue) receiver.nativeHashCode() else enumIdentityHash(receiver)

@kotlin.clr.ClrTypeAlias("System.Array")
private interface EnumArrayStorage

@PublishedApi
internal fun enumMatches(value: Any?, arrayShape: String): Boolean {
    if (arrayShape.length == 0) return value is NativeEnumValue || value is KotlinEnumComparison
    return value != null && enumArrayTypeMatches(value.starProjectionRuntimeType(), arrayShape, 0)
}

private fun enumArrayTypeMatches(type: StarProjectionType, shape: String, index: Int): Boolean {
    if (!type.isSzArray) return false
    val component = type.getElementType()!!
    if (index + 1 < shape.length) {
        if (shape[index + 1] == 'o' && component == (EnumArrayStorage::class as StarProjectionType)) return true
        return enumArrayTypeMatches(component, shape, index + 1)
    }
    return component == (Any::class as StarProjectionType) || enumComponentMatches(component)
}

@PublishedApi
internal fun enumComponentMatches(component: StarProjectionType): Boolean =
    (NativeEnumValue::class as StarProjectionType).isAssignableFrom(component) ||
        (KotlinEnumComparison::class as StarProjectionType).isAssignableFrom(component)

@PublishedApi
internal fun enumClassifier(arrayShape: String): (Any?) -> Boolean = { enumMatches(it, arrayShape) }

// Generic `T : Enum<T>` code cannot bake in one enum declaration's ordinal map. Metadata-bearing Kotlin basic enums
// stamp each literal with its declaration ordinal; this runtime reads that exact compiler carrier. Enums without the
// carrier use the same visible FieldDef order that dll2klib projects. Identical native alias bits select the first
// matching declaration; they cannot acquire distinguishable Kotlin entry identity without changing the CLR ABI.

@kotlin.clr.ClrTypeAlias("System.Collections.Generic.IList")
private interface EnumRuntimeList<T> {
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Count")
    val count: Int

    @kotlin.clr.ClrIntrinsic("get_Item")
    operator fun get(index: Int): T
}

@kotlin.clr.ClrTypeAlias("System.Reflection.CustomAttributeTypedArgument")
private interface EnumRuntimeAttributeArgument {
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Value")
    val value: Any?
}

@kotlin.clr.ClrTypeAlias("System.Reflection.CustomAttributeData")
private interface EnumRuntimeAttribute {
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "AttributeType")
    val attributeType: EnumRuntimeType

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "ConstructorArguments")
    val constructorArguments: EnumRuntimeList<EnumRuntimeAttributeArgument>
}

@kotlin.clr.ClrTypeAlias("System.Reflection.FieldInfo")
private interface EnumRuntimeField {
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Name")
    val name: String

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsStatic")
    val isStatic: Boolean

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsLiteral")
    val isLiteral: Boolean

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsPublic")
    val isPublic: Boolean

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsFamily")
    val isFamily: Boolean

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsFamilyOrAssembly")
    val isFamilyOrAssembly: Boolean

    @kotlin.clr.ClrIntrinsic("GetValue")
    fun getValue(receiver: Any?): Any?

    @kotlin.clr.ClrIntrinsic("GetCustomAttributesData")
    fun getCustomAttributesData(): EnumRuntimeList<EnumRuntimeAttribute>

}

@kotlin.clr.ClrTypeAlias("System.Reflection.BindingFlags")
@kotlin.clr.ClrEnum
private enum class EnumRuntimeBindingFlags(value: Int) {
    DECLARED_STATIC_PUBLIC(26),
    DECLARED_STATIC_PUBLIC_NON_PUBLIC(58),
}

@kotlin.clr.ClrTypeAlias("System.Reflection.MethodInfo")
private interface EnumRuntimeMethod {
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Name")
    val name: String
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "ReturnType")
    val returnType: EnumRuntimeType
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "IsGenericMethod")
    val isGenericMethod: Boolean
    @kotlin.clr.ClrIntrinsic("GetParameters")
    fun getParameters(): Array<StarProjectionParameter>
    @kotlin.clr.ClrIntrinsic("GetCustomAttributesData")
    fun getCustomAttributesData(): EnumRuntimeList<EnumRuntimeAttribute>
    @kotlin.clr.ClrIntrinsic("Invoke")
    fun invoke(receiver: Any?, arguments: Array<Any?>): Any?
}

@kotlin.clr.ClrTypeAlias("System.Type")
private interface EnumRuntimeType {
    @kotlin.clr.ClrIntrinsic("GetField")
    fun getField(name: String, flags: EnumRuntimeBindingFlags): EnumRuntimeField?

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "FullName")
    val fullName: String?

    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Assembly")
    val assembly: EnumRuntimeAssembly

    @kotlin.clr.ClrIntrinsic("GetFields")
    fun getFields(flags: EnumRuntimeBindingFlags): Array<EnumRuntimeField>

    @kotlin.clr.ClrIntrinsic("GetMethods")
    fun getMethods(flags: EnumRuntimeBindingFlags): Array<EnumRuntimeMethod>

    @kotlin.clr.ClrIntrinsic("MakeArrayType")
    fun makeArrayType(): EnumRuntimeType

    @kotlin.clr.ClrIntrinsic("GetCustomAttributesData")
    fun getCustomAttributesData(): EnumRuntimeList<EnumRuntimeAttribute>
}

@kotlin.clr.ClrTypeAlias("System.Reflection.Assembly")
private interface EnumRuntimeAssembly {
    @kotlin.clr.ClrIntrinsic("GetType")
    fun findType(name: String): EnumRuntimeType?
    @kotlin.clr.ClrIntrinsic("GetCustomAttributesData")
    fun getCustomAttributesData(): EnumRuntimeList<EnumRuntimeAttribute>
}

@kotlin.clr.ClrTypeAlias("System.Reflection.AssemblyMetadataAttribute")
private interface EnumAssemblyMarker

@kotlin.clr.ClrTypeAlias("System.Runtime.CompilerServices.CompilerGeneratedAttribute")
private interface EnumCarrierMarker

@kotlin.clr.ClrTypeAlias("System.Array")
private interface EnumRuntimeArray {
    @property:kotlin.clr.ClrProperty(kotlin.clr.READ, "Length")
    val length: Int

    @kotlin.clr.ClrIntrinsic("GetValue")
    fun getValue(index: Int): Any?

    @kotlin.clr.ClrIntrinsic("SetValue")
    fun setValue(value: Any?, index: Int)
}

@kotlin.clr.ClrIntrinsic("GetType")
private fun Any.enumRuntimeType(): EnumRuntimeType = TODO("clr binding should be implemented")

@kotlin.clr.ClrIntrinsic("System.Enum.GetValues")
private fun enumRuntimeValues(type: EnumRuntimeType): EnumRuntimeArray = TODO("clr binding should be implemented")

@kotlin.clr.ClrIntrinsic("System.Array.CreateInstance")
private fun enumRuntimeArray(type: EnumRuntimeType, length: Int): EnumRuntimeArray = TODO("clr binding should be implemented")

private const val BASIC_ENUM = "DotKt.Runtime.CompilerServices.KotlinBasicEnumAttribute"
// The producer owns the boxes. Cache only an index over its readonly fields;
// the weak type key must not root a collectible producer assembly.
private class EnumEntryIndex public constructor() {
    @kotlin.concurrent.Volatile var entries: Map<Any, Any>? = null
}

private val enumEntryIndices = RuntimeTypeCache<StarProjectionType, EnumEntryIndex>()

private fun EnumRuntimeType.entryBoxes(): Map<Any, Any> {
    if (!assembly.isCompilerAssembly()) return emptyMap()
    val attributes = getCustomAttributesData()
    for (i in 0 until attributes.count) {
        val attr = attributes[i]
        if (!attr.isCompilerCarrier(BASIC_ENUM, assembly)) continue
        val holder = attr.constructorArguments[0].value as EnumRuntimeType
        val result = mutableMapOf<Any, Any>()
        for (field in holder.getFields(EnumRuntimeBindingFlags.DECLARED_STATIC_PUBLIC)) {
            val box = field.getValue(null)!!
            result[box] = box
        }
        return result
    }
    return emptyMap()
}

@PublishedApi
internal fun kotlinEnumBox(value: Any?, source: StarProjectionType): Any? {
    // A CLR object (including a foreign box) has already acquired identity.
    if (value !is NativeEnumValue || !source.isValueType) return value
    val type = value.starProjectionRuntimeType()
    val index = enumEntryIndices.get(type)
    // Concurrent first readers all see the same CLR-initialized fields.
    val entries = index.entries ?: (type as EnumRuntimeType).entryBoxes().also { index.entries = it }
    return entries[value] ?: value // native enum or unnamed value
}

// Array.GetValue freshly boxes value elements; an object array already contains
// references, even when one of those references happens to be a boxed enum.
internal fun ProjectedArrayVector.readElement(index: Int): Any? {
    val value = read(index)
    return if (value is NativeEnumValue)
        kotlinEnumBox(value, starProjectionRuntimeType().getElementType()!!) else value
}

private const val BASIC_ENUM_ORDINAL = "DotKt.Runtime.CompilerServices.KotlinBasicEnumOrdinalAttribute"
private const val RICH_ENUM_API = "DotKt.Runtime.CompilerServices.KotlinEnumRuntimeApiAttribute"

@PublishedApi
internal fun kotlinEnumCompareTo(receiver: Any, other: Any): Int {
    if (receiver is KotlinEnumComparison) return receiver.compareEnumTo(other)
    if (receiver.enumRuntimeType() != other.enumRuntimeType()) throw ClassCastException()
    return kotlinEnumOrdinal(receiver) - kotlinEnumOrdinal(other)
}

@PublishedApi
internal fun kotlinEnumName(value: Any): String =
    if (value is KotlinEnumComparison) value.readEnumName() else value.toString()

@PublishedApi
internal fun kotlinEnumOrdinal(value: Any): Int {
    if (value is KotlinEnumComparison) return value.readEnumOrdinal()
    val type = value.enumRuntimeType()
    // .NET 7+ returns fields in metadata order, matching the FieldDef sequence used by dll2klib.
    val fields = type.getFields(EnumRuntimeBindingFlags.DECLARED_STATIC_PUBLIC_NON_PUBLIC)
    val explicit = type.hasExplicitOrder()
    var ordinal = 0
    for (field in fields) {
        if (!field.isProjectedEntry(explicit)) continue
        if (field.getValue(null) == value) return if (explicit) field.declarationOrdinal(type.assembly) else ordinal
        ordinal++
    }
    return -1
}

@PublishedApi
internal fun kotlinEnumValues(typeToken: Any): Any {
    val type = typeToken as EnumRuntimeType
    // A generic caller cannot select a rich enum's class API statically. Read the exact producer-owned map;
    // neither a values() naming convention nor the singleton fields' physical order is a declaration fact.
    if (type.assembly.isCompilerAssembly()) {
        val attributes = type.getCustomAttributesData()
        for (index in 0 until attributes.count) {
            val attribute = attributes[index]
            if (!attribute.isCompilerCarrier(RICH_ENUM_API, type.assembly)) continue
            val api = attribute.constructorArguments[0].value as String
            val method = type.enumValuesMethod(api)
            try { return method.invoke(null, emptyArray())!! }
            catch (failure: StarProjectionInvocationException) { throw (failure.innerException ?: failure) }
        }
    }
    // GetValues supplies a native enum array, not its Kotlin ordering. Overwrite every projected slot below.
    val nativeValues = enumRuntimeValues(type)
    val fields = type.getFields(EnumRuntimeBindingFlags.DECLARED_STATIC_PUBLIC_NON_PUBLIC)
    val explicit = type.hasExplicitOrder()
    var count = 0
    for (field in fields) if (field.isProjectedEntry(explicit)) count++
    val values = if (nativeValues.length == count) nativeValues else enumRuntimeArray(type, count)
    var ordinal = 0
    for (field in fields) {
        if (!field.isProjectedEntry(explicit)) continue
        val index = if (explicit) field.declarationOrdinal(type.assembly) else ordinal
        values.setValue(field.getValue(null), index)
        ordinal++
    }
    return values
}

@PublishedApi
internal fun kotlinEnumValueOf(typeToken: Any, name: String): Any {
    val type = typeToken as EnumRuntimeType
    if (type.assembly.isCompilerAssembly()) {
        val attributes = type.getCustomAttributesData()
        for (index in 0 until attributes.count) {
            val attribute = attributes[index]
            if (attribute.isCompilerCarrier(RICH_ENUM_API, type.assembly)) {
                val method = type.enumStaticMethod(attribute.constructorArguments[1].value as String, true)
                try { return method.invoke(null, arrayOf<Any?>(name))!! }
                catch (failure: StarProjectionInvocationException) { throw (failure.innerException ?: failure) }
            }
            if (!attribute.isCompilerCarrier(BASIC_ENUM, type.assembly)) continue
            // The compiler pairs each source entry with its exact literal FieldDef
            // and stamps its declaration ordinal there, independently of its numeric value.
            for (field in type.getFields(EnumRuntimeBindingFlags.DECLARED_STATIC_PUBLIC_NON_PUBLIC)) {
                if (field.isProjectedEntry(true) && field.name == name && field.declarationOrdinal(type.assembly) >= 0)
                    return kotlinEnumBox(field.getValue(null), type as StarProjectionType)!!
            }
            throw IllegalArgumentException("No enum constant ${type.fullName}.$name")
        }
        error("Missing enum declaration metadata")
    }
    // A native CLR enum's literal declarations are the facts projected by dll2klib, not Enum.Parse's grammar.
    for (field in type.getFields(EnumRuntimeBindingFlags.DECLARED_STATIC_PUBLIC_NON_PUBLIC)) {
        if (field.isProjectedEntry(false) && field.name == name) return field.getValue(null)!!
    }
    throw IllegalArgumentException("No enum constant ${type.fullName}.$name")
}

private fun EnumRuntimeType.enumValuesMethod(api: String): EnumRuntimeMethod = enumStaticMethod(api, false)

private fun EnumRuntimeType.enumStaticMethod(api: String, valueOf: Boolean): EnumRuntimeMethod {
    val resultType = if (valueOf) this else makeArrayType()
    val markerType = EnumCarrierMarker::class as EnumRuntimeType
    var selected: EnumRuntimeMethod? = null
    for (method in getMethods(EnumRuntimeBindingFlags.DECLARED_STATIC_PUBLIC)) {
        if (method.name != api || method.returnType != resultType || method.isGenericMethod) continue
        val parameters = method.getParameters()
        if (parameters.size != (if (valueOf) 1 else 0)) continue
        if (valueOf && parameters[0].parameterType != (String::class as StarProjectionType)) continue
        val attributes = method.getCustomAttributesData()
        for (index in 0 until attributes.count) {
            if (attributes[index].attributeType != markerType) continue
            check(selected == null)
            selected = method
            break
        }
    }
    return selected!!
}

private fun EnumRuntimeField.isProjectedEntry(explicit: Boolean): Boolean =
    isStatic && isLiteral && (explicit || !name.startsWith("<")) && (isPublic || isFamily || isFamilyOrAssembly)

private fun EnumRuntimeType.hasExplicitOrder(): Boolean {
    val attributes = getCustomAttributesData()
    for (index in 0 until attributes.count)
        if (attributes[index].isCompilerCarrier(BASIC_ENUM, assembly) && assembly.isCompilerAssembly()) return true
    return false
}

private fun EnumRuntimeField.declarationOrdinal(owner: EnumRuntimeAssembly): Int {
    val attributes = getCustomAttributesData()
    for (index in 0 until attributes.count) {
        val attribute = attributes[index]
        if (attribute.isCompilerCarrier(BASIC_ENUM_ORDINAL, owner))
            return attribute.constructorArguments[0].value as Int
    }
    return -1
}

internal fun readClassifierIdentity(token: StarProjectionType): KotlinClassifierIdentity? {
    val type = token as EnumRuntimeType
    val name = "DotKt.Runtime.CompilerServices.KotlinClassifierIdentityAttribute"
    if (type.assembly.findType(name) == null) return null
    val attributes = type.getCustomAttributesData()
    for (index in 0 until attributes.count) {
        val attr = attributes[index]
        if (!attr.isCompilerCarrier(name, type.assembly)) continue
        if (!type.assembly.isCompilerAssembly()) return null
        val args = attr.constructorArguments
        return KotlinClassifierIdentity(args[0].value as StarProjectionType, args[1].value as StarProjectionType,
            args[2].value as String, args[3].value as Boolean)
    }
    return null
}

internal fun readCompanionInstance(declaration: StarProjectionType): Any? {
    val type = declaration as EnumRuntimeType
    aliasedCompanions[type]?.let { return it.companionSingleton() }
    val name = "DotKt.Runtime.CompilerServices.KotlinCompanionInstanceAttribute"
    if (type.assembly.findType(name) == null) return null
    val attributes = type.getCustomAttributesData()
    for (index in 0 until attributes.count) {
        val attr = attributes[index]
        if (!attr.isCompilerCarrier(name, type.assembly)) continue
        if (!type.assembly.isCompilerAssembly()) return null
        val carrier = attr.constructorArguments[0].value as EnumRuntimeType
        // The producer links the closed carrier; its singleton field is a compiler-owned slot.
        return carrier.companionSingleton()
    }
    return null
}

private fun EnumRuntimeType.companionSingleton(): Any =
    getField("\$INSTANCE", EnumRuntimeBindingFlags.DECLARED_STATIC_PUBLIC)!!.getValue(null)!!

// Only the compiler's stdlib can bind a Kotlin declaration to a foreign CLR type.
// Index its declared links once without running any companion initializer.
private val aliasedCompanions: Map<EnumRuntimeType, EnumRuntimeType> by lazy {
    val assembly = (KotlinClassifierIdentity::class as EnumRuntimeType).assembly
    val name = "DotKt.Runtime.CompilerServices.KotlinAliasedCompanionInstanceAttribute"
    val rows = assembly.getCustomAttributesData()
    val links = mutableMapOf<EnumRuntimeType, EnumRuntimeType>()
    for (i in 0 until rows.count) {
        val row = rows[i]
        if (row.isCompilerCarrier(name, assembly)) {
            val args = row.constructorArguments
            links[args[0].value as EnumRuntimeType] = args[1].value as EnumRuntimeType
        }
    }
    links
}

private fun EnumRuntimeAttribute.isCompilerCarrier(name: String, owner: EnumRuntimeAssembly): Boolean {
    val type = attributeType
    if (type.fullName != name || type.assembly != owner) return false
    val attributes = type.getCustomAttributesData()
    val markerType = EnumCarrierMarker::class as EnumRuntimeType
    for (index in 0 until attributes.count)
        if (attributes[index].attributeType == markerType) return true
    return false
}

private fun EnumRuntimeAssembly.isCompilerAssembly(): Boolean {
    val attributes = getCustomAttributesData()
    val markerType = EnumAssemblyMarker::class as EnumRuntimeType
    for (index in 0 until attributes.count) {
        val attribute = attributes[index]
        if (attribute.attributeType != markerType) continue
        val arguments = attribute.constructorArguments
        if (arguments.count == 2 && arguments[0].value == "DotKt.Compiler" && arguments[1].value == "metadata-v1") return true
    }
    return false
}

internal fun isCompilerType(type: StarProjectionType): Boolean =
    (type as EnumRuntimeType).assembly.isCompilerAssembly()

// A slot-stable virtual entry only has the caller's ordinary CLR type.
// Native arrays, delegates and foreign generic classes keep that witness;
// a constructed Kotlin reference can carry a different instantiation.
@PublishedApi
internal fun kotlinNeedsErasedListElement(token: Any, nullable: Boolean): Boolean {
    val type = token as StarProjectionType
    if (type.isValueType) return nullable
    return type.isGenericType && (token as EnumRuntimeType).assembly.isCompilerAssembly()
}
