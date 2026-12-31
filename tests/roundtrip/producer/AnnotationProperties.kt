package roundtrip.annotationproperties

import kotlin.reflect.KClass

annotation class ImportedLabel(val value: String = "default", val code: Int = 11)
@ImportedLabel(code = 17) class ProducerDefaultLabel
annotation class ImportedArrays(val names: Array<String>, val counts: IntArray)
annotation class ImportedTags(vararg val tags: String)
annotation class ImportedTypes(val nested: ImportedLabel, val kind: DeprecationLevel)

private class ScopeTags { @DslMarker annotation class LayoutScope(val label: ImportedLabel) }
@DslMarker @Retention(AnnotationRetention.SOURCE) annotation class SourceOnlyLayout
@SourceOnlyLayout
@ScopeTags.LayoutScope(ImportedLabel("outer")) object OuterLayout { fun String.decorate() = this + "!" }
@ScopeTags.LayoutScope(ImportedLabel("inner")) object InnerLayout
fun outerLayout(body: OuterLayout.() -> Unit) = OuterLayout.body()
fun innerLayout(body: InnerLayout.() -> Unit) = InnerLayout.body()

@Target(AnnotationTarget.TYPE, AnnotationTarget.TYPE_PARAMETER, AnnotationTarget.FUNCTION)
annotation class CallbackMarker

@RequiresOptIn(message = "Preview API", level = RequiresOptIn.Level.ERROR)
@Target(AnnotationTarget.CLASS, AnnotationTarget.FUNCTION)
@DeclarationSite("preview marker")
annotation class PreviewMarker

@RequiresOptIn(level = RequiresOptIn.Level.WARNING)
annotation class PreviewWarning

@Deprecated("Old library API", level = DeprecationLevel.ERROR)
fun oldApi() {}

@PreviewMarker
fun riskyApi() {}

@RequiresOptIn(message = "Private opt-in required")
private annotation class PrivatePreview

@PrivatePreview
fun privatePreviewApi() {}

class AnnotationHost

@Deprecated("Old field-backed companion property", level = DeprecationLevel.ERROR)
companion val AnnotationHost.legacy: Int = 1

@Retention(AnnotationRetention.BINARY)
@Target(AnnotationTarget.ANNOTATION_CLASS)
annotation class SerializationContract(val name: String)

@SerializationContract("from declaration")
@Target(AnnotationTarget.PROPERTY)
annotation class ImportedSerialTag

@Retention(AnnotationRetention.BINARY)
@Target(AnnotationTarget.CLASS, AnnotationTarget.CONSTRUCTOR, AnnotationTarget.FUNCTION, AnnotationTarget.PROPERTY,
    AnnotationTarget.FIELD, AnnotationTarget.PROPERTY_GETTER, AnnotationTarget.PROPERTY_SETTER,
    AnnotationTarget.VALUE_PARAMETER, AnnotationTarget.TYPE_PARAMETER, AnnotationTarget.ANNOTATION_CLASS)
@Repeatable
annotation class DeclarationSite(val value: String)

class GenericAnnotationHost<T>

@field:DeclarationSite("relocated ordinary storage")
@field:ImportedTypes(ImportedLabel("relocated source-only value"), DeprecationLevel.WARNING)
@field:System.Diagnostics.DebuggerBrowsableAttribute(System.Diagnostics.DebuggerBrowsableState.Never)
@field:DeclarationSite("relocated last storage")
companion val AnnotationHost.annotatedStorage: String = "ordinary"

@field:DeclarationSite("relocated generic storage")
companion var GenericAnnotationHost.annotatedStorage: Int = 1

@field:DeclarationSite("relocated const storage")
companion const val AnnotationHost.annotatedConstStorage: Int = 23

@field:DeclarationSite("relocated lateinit storage")
companion lateinit var AnnotationHost.annotatedLateinitStorage: String

context(@DeclarationSite("context parameter") prefix: CharSequence)
fun @receiver:DeclarationSite("extension receiver") String.annotatedExtension(): String = prefix.toString() + this

@DeclarationSite("first native class")
@DeclarationSite("second native class")
class NativeAnnotationSite

@ImportedArrays(["native array"], intArrayOf(7, 9))
class NativeArrayAnnotationSite

enum class AnnotationChoice { FIRST, SECOND }

fun String.defaultMetadata(
    tag: String = "tag",
    fraction: Float = 1.25f,
    absent: String? = null,
    choice: AnnotationChoice = AnnotationChoice.SECOND,
    computed: String = tag + "!"
): String = "$this:$tag:$fraction:${absent ?: "absent"}:$choice:$computed"

annotation class ImportedChoices(val single: AnnotationChoice, val many: Array<AnnotationChoice>)

@ImportedChoices(AnnotationChoice.SECOND, [AnnotationChoice.FIRST, AnnotationChoice.SECOND])
class NativeEnumAnnotationSite

annotation class ImportedClassTokens(val single: KClass<*>, val many: Array<KClass<*>>)

class GenericToken<T>
class GenericTokenOuter<T> {
    class Nested<U>
    inner class Captured<U>
}

@ImportedClassTokens(NestedAnnotationOwner.NestedTarget::class,
    [AnnotationChoice::class, String::class, Array<NestedAnnotationOwner.NestedTarget>::class, IntArray::class,
        GenericToken::class, GenericTokenOuter.Nested::class, GenericTokenOuter.Captured::class])
class NativeClassTokenAnnotationSite

@ImportedClassTokens(kotlin.collections.List::class,
    [System.Collections.Generic.List::class, InheritedGenericOwners.GenericBridge::class])
class UnlinkedClassTokenAnnotationSite

@ImportedClassTokens(System.Globalization.CultureInfo::class,
    [System.Environment.SpecialFolder::class, Array<System.Uri>::class])
class ExternalClassTokenAnnotationSite

@DeclarationSite("before external")
@System.CLSCompliantAttribute(true)
@System.ObsoleteAttribute(DiagnosticId = "ANNOTATION0001")
@DeclarationSite("after external")
class ExternalAnnotationSite

@OptIn(ExperimentalUnsignedTypes::class)
@RoundtripPropertyInterop.NativeAnnotationArgumentsAttribute(RoundtripPropertyInterop.AnnotationChoice.Unique, Bytes = [])
class NativeNamedEmptyArrayAnnotationSite

@OptIn(ExperimentalUnsignedTypes::class)
@RoundtripPropertyInterop.NativeAnnotationArgumentsAttribute(RoundtripPropertyInterop.AnnotationChoice.Unique, Bytes = [7u])
class NativeNamedSingleByteAnnotationSite

@OptIn(ExperimentalUnsignedTypes::class)
@RoundtripPropertyInterop.NativeAnnotationArgumentsAttribute(Bytes = [7u], choice = RoundtripPropertyInterop.AnnotationChoice.Unique)
class ReversedNativeNamedAnnotationSite

@RoundtripPropertyInterop.NativeAnnotationArgumentsAttribute(RoundtripPropertyInterop.AnnotationChoice.Unique,
    Mode = RoundtripPropertyInterop.AnnotationChoice.Other,
    Modes = [RoundtripPropertyInterop.AnnotationChoice.Unique, RoundtripPropertyInterop.AnnotationChoice.Other])
class NativeNamedEnumAnnotationSite

@Repeatable
annotation class OrderedOperands(val first: Int, val second: Int, val third: Int)

@OrderedOperands(10, 20, 30)
class OrderedLocalAnnotationSite

@OrderedOperands(third = 30, first = 10, second = 20)
@OrderedOperands(40, 50, 60)
class ReversedLocalAnnotationSite

@ImportedTypes(ImportedLabel("source operand before native row"), DeprecationLevel.WARNING)
@OrderedOperands(third = 30, first = 10, second = 20)
fun reorderedAnnotationOperands() {}

@System.Diagnostics.Tracing.EventAttribute(17, Level = System.Diagnostics.Tracing.EventLevel.Warning)
fun namedEnumAnnotation() {}

private const val MARSHALER_TYPE = "RoundtripPropertyInterop.NativeAnnotationMarshaler, RoundtripPropertySlot"

@System.SerializableAttribute
class NativePseudoSite {
    @field:System.NonSerializedAttribute
    @field:System.Runtime.InteropServices.FieldOffsetAttribute(4)
    @get:System.Runtime.CompilerServices.SpecialNameAttribute
    var data: String = ""

    @field:System.Runtime.InteropServices.MarshalAsAttribute(System.Runtime.InteropServices.UnmanagedType.CustomMarshaler,
        MarshalType = MARSHALER_TYPE, MarshalCookie = "記号🙂")
    var customStorage: String = ""

    @System.Runtime.CompilerServices.MethodImplParameterless
    fun annotate(
        @System.Runtime.InteropServices.InAttribute
        @System.Runtime.InteropServices.MarshalAsAttribute(System.Runtime.InteropServices.UnmanagedType.LPWStr) input: String
    ): String = input

    fun annotateArray(
        @System.Runtime.InteropServices.MarshalAsAttribute(System.Runtime.InteropServices.UnmanagedType.LPArray) input: ByteArray
    ): Int = input.size

    fun annotateSizedArray(
        @System.Runtime.InteropServices.MarshalAsAttribute(System.Runtime.InteropServices.UnmanagedType.LPArray,
            ArraySubType = System.Runtime.InteropServices.UnmanagedType.U1, SizeConst = 4, SizeParamIndex = 1) input: ByteArray,
        count: Int,
        @System.Runtime.InteropServices.MarshalAsAttribute(System.Runtime.InteropServices.UnmanagedType.LPArray,
            SizeConst = 4) fixedSize: ByteArray
    ): Int = input.size + count + fixedSize.size

    fun annotateCustomMarshaler(
        @System.Runtime.InteropServices.MarshalAsAttribute(System.Runtime.InteropServices.UnmanagedType.CustomMarshaler,
            MarshalType = MARSHALER_TYPE) absentCookie: String,
        @System.Runtime.InteropServices.MarshalAsAttribute(MarshalCookie = "",
            unmanagedType = System.Runtime.InteropServices.UnmanagedType.CustomMarshaler, MarshalType = MARSHALER_TYPE) emptyCookie: String
    ): String = absentCookie + emptyCookie
}

@System.Runtime.InteropServices.DllImportAttribute("annotation_probe")
external fun nativePseudoImport(
    @System.Runtime.InteropServices.InAttribute
    @System.Runtime.InteropServices.MarshalAsAttribute(System.Runtime.InteropServices.UnmanagedType.LPWStr) input: String
): Int

@DeclarationSite("before source-only")
@ImportedTypes(ImportedLabel("mixed nested"), DeprecationLevel.WARNING)
@DeclarationSite("after source-only")
class MixedAnnotationSite

class NestedAnnotationOwner {
    annotation class Tag(val value: String)

    @Tag("on nested class")
    class NestedTarget
}

class NestedGenericAnnotationOwner<T> {
    inner class NestedGenericTarget<@DeclarationSite("nested own type parameter") U>
}

@DeclarationSite("class")
class AnnotatedDeclaration<@DeclarationSite("class type parameter") T>
    @DeclarationSite("constructor") constructor(
        @param:DeclarationSite("constructor parameter")
        @property:DeclarationSite("property")
        @field:DeclarationSite("field")
        @get:DeclarationSite("getter")
        @set:DeclarationSite("setter")
        @setparam:DeclarationSite("setter parameter")
        var value: String
    ) {
    @DeclarationSite("function")
    fun <@DeclarationSite("function type parameter") U> get(@DeclarationSite("function parameter") x: U): U = x

    @delegate:DeclarationSite("delegated field")
    val delegated by lazy { "value" }
}

@property:DeclarationSite("field-backed property")
@field:DeclarationSite("static backing field")
@field:System.Diagnostics.DebuggerBrowsableAttribute(System.Diagnostics.DebuggerBrowsableState.Never)
const val FIELD_BACKED = 7

enum class AnnotatedEntry { @DeclarationSite("enum entry") MARKED, UNMARKED }

@SubclassOptInRequired(PreviewMarker::class)
interface PreviewApi { fun name(): String }

fun producedLabel(): ImportedLabel = ImportedLabel("producer", 17)
fun producedArrays(): ImportedArrays = ImportedArrays(arrayOf("one", "two"), intArrayOf(7, 9))
fun producedTags(): ImportedTags = ImportedTags("one", "two")
fun producedTypes(): ImportedTypes = ImportedTypes(ImportedLabel("nested"), DeprecationLevel.WARNING)
