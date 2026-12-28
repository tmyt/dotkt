// The @ClrIntrinsic binding annotation (the kotlin.clr-namespaced replacement for the now-removed legacy root-package binding): a MEMBER
// (function / property) of a CLR-bound class binds to the named .NET member. CLASS-level type aliasing is now
// @ClrTypeAlias's role — @ClrIntrinsic NO LONGER targets CLASS (the @Target below enforces the role split, so
// @ClrIntrinsic on a class is a compile error). bir2cir reads it from the REFERENCE assembly (NOT kotc) and
// substitutes the member call:
//  - on a MEMBER -> binds to the named .NET member (e.g. @ClrIntrinsic("Length") on a member of a
//    @ClrTypeAlias("System.String") class -> System.String.get_Length); an unannotated member rolls up to its own name.
//  - on a TOP-LEVEL fun -> a STATIC .NET method, splitting "Namespace.Type.Method" at the last '.'.
package kotlin.clr

// CLR owner provenance attached by dll2klib to a projected CLR class or top-level declaration. bir2cir remains the
// sole layer that interprets this owner and chooses a physical call/property/field/operator shape. Exact Kotlin
// declaration references travel separately as KLIB compiler plugin data.
// physicalOwner is a representation fact for bir2cir.
@Target(AnnotationTarget.CLASS, AnnotationTarget.FUNCTION, AnnotationTarget.PROPERTY, AnnotationTarget.CONSTRUCTOR)
@Retention(AnnotationRetention.BINARY)
public annotation class ClrExternal(
    val owner: String,
    val physicalOwner: String,
    // An additional source view may name an already-selected constructed CLR
    // declaration. Its owner uses the declaring class's type-parameter frame;
    // kotc forwards this compiler fact, and bir2cir alone applies that frame.
    val memberOwner: String = "",
    val memberName: String = "",
    // A comparison view represents two selected native declarations with the same operands.
    val pairedMethodKey: String = "",
    // Source-level role for Kotlin operator selection; not a physical method name.
    val operatorRole: String = "",
    // Bit i marks a value operand passed to the paired predicates' readonly reference slot.
    val readonlyOperands: Int = 0,
    // Exact open native constructor declaration, independent of its Kotlin parameter projection.
    val constructorKey: String = "",
    // Exact open native method when its Kotlin function parameter hides the CLR delegate declaration.
    val methodKey: String = "",
    // The projected conversion has an additional invariant target-selector
    // parameter. Its expression is evaluated, but is not a native operand.
    val conversionTarget: Boolean = false,
    // Reference scope of the native classifier selected during projection.
    val declaringAssembly: String = "",
    // An annotation application view accepts Kotlin class literals for CLR Type operands.
    val annotationOnly: Boolean = false,
    // Origin of an imported Kotlin classifier, before physical type lowering.
    val kotlinAssembly: String = "",
    val iteratorProtocol: String = "",
    // Exact open FieldDef of a projected CLR field, independent of its Kotlin property view.
    val fieldKey: String = "",
    // An explicitly projected Kotlin protocol view, scoped to its declaring assembly.
    val sourceView: kotlin.reflect.KClass<*> = Any::class,
    // External code may use this classifier but may not derive from it directly.
    val restrictsDirectDerivation: Boolean = false,
    // A borrowed interface view is currently implemented by a final class MethodDef.
    val finalClassImplementation: Boolean = false,
)

// A projected event declaration, as distinct from an ordinary property storing a ClrEvent value. dll2klib
// supplies the MethodSemantics pair and, for an inherited view, the selected declaring application.
@Target(AnnotationTarget.PROPERTY)
@Retention(AnnotationRetention.BINARY)
public annotation class ClrEventDeclaration(
    val addKey: String,
    val removeKey: String,
    val declaringOwner: String = "",
    val raiseKey: String = "",
)

// Marks a metadata-only suspend declaration synthesized by dll2klib beside a
// conforming CLR GetAwaiter pattern. `protocol` is the encoded selection of
// that pattern's members (GetAwaiter, the awaiter's IsCompleted/OnCompleted/
// GetResult and, for the capture-control overload, ConfigureAwait(bool) with
// its configured chain), each an exact scoped MethodDef key. kotc forwards it
// to BIR unread; bir2cir binds exactly those declarations and realizes the
// suspension. There is deliberately no CLR method with this name to emit.
@Target(AnnotationTarget.FUNCTION)
@Retention(AnnotationRetention.BINARY)
public annotation class ClrAwaitBridge(val protocol: String)

// Compiler-owned semantic role on metadata-only operations synthesized by dll2klib for an exact CLR [Flags] enum.
// The declaration has no corresponding MethodDef: kotc carries the selected role to BIR without interpreting its CLR
// representation, and bir2cir consumes it into explicit enum-width bit operations before CIR. User-authored use is
// undefined compiler metadata, just like ClrExternal.
@Target(AnnotationTarget.FUNCTION)
@Retention(AnnotationRetention.BINARY)
public annotation class ClrFlagsOperation(val role: String)

// Compiler-internal DLL -> KLIB transport for CLR custom-attribute named arguments. dll2klib appends a CLR
// attribute's writable public field/property to its selected annotation primary as an optional Kotlin
// parameter and marks that parameter with its original metadata role. kotc then keeps fixed constructor arguments
// and named field/property arguments distinct in BIR; bir2cir remains responsible for interpreting pseudo-custom
// attributes such as DllImportAttribute. User-authored use is undefined compiler metadata.
@Target(AnnotationTarget.VALUE_PARAMETER)
@Retention(AnnotationRetention.BINARY)
internal annotation class ClrAttributeNamedArgument(val kind: String, val name: String)

// A projected CLR FieldDef has no exact declaration form in Kotlin metadata:
// KLIB exposes it as a Kotlin property for frontend lookup, while this marker
// preserves the storage fact so kotc emits a BIR field access. bir2cir still
// resolves the actual CLR field and ilemit only emits the resulting CIR.
// This opt-out cannot be applied to lateinit or delegated properties, whose contracts require accessors.
@Target(AnnotationTarget.PROPERTY)
@Retention(AnnotationRetention.BINARY)
public annotation class ClrField

@Target(AnnotationTarget.FUNCTION, AnnotationTarget.PROPERTY)
public annotation class ClrIntrinsic(val name: String)

// Marks a primitive numeric CONVERSION function (`Int.toLong()`, `Double.toInt()`, `Char.toInt()`, ...): a call to it
// lowers to a CIL `conv` to the function's OWN declared return type (toLong -> kotlin.Long, toInt -> kotlin.Int, ...).
// bir2cir reads this marker off the REFERENCE assembly and emits `{k:conv, to:<callee return type>, e:<receiver>}` — the
// SAME node kotc used to synthesize from a `NUMBER_CONV[name]` name-heuristic. The genuine primitive IL op stays a
// lowering (ilemit selects conv.i4/conv.i8/conv.r8), but the RECOGNITION ("this call is a numeric conversion") is now
// metadata on the exact stdlib symbol, not a kotc name+receiver guess (which could misfire on any `toLong`-named member
// with a numeric receiver). NO argument: the conv target is always the callee's declared return type.
@Target(AnnotationTarget.FUNCTION)
public annotation class ClrConv

// ClrArrayFactory is declared in common so unsigned array factories can use it.

// Bitwise-combinable ACCESS flags for @ClrProperty. `READ` = a get accessor, `WRITE` = a set accessor; `READ or WRITE`
// (const-foldable) marks a get+set property. Int (not enum/Boolean) because an Int primitive attr arg encodes into the
// ref.dll reliably (an enum arg may not encode via ilemit), and `const val` inlines the literal at the use site.
public const val READ: Int = 1
public const val WRITE: Int = 2

// Explicitly binds a Kotlin property OR a standalone accessor FUNCTION to a .NET PROPERTY `name`: bir2cir reads it from
// the REFERENCE assembly (NOT kotc) and routes reads -> clrPropGet(name) [access has READ], writes -> clrPropSet(name)
// [access has WRITE] — the accessor role stated EXPLICITLY, replacing the fragile get_/set_ intrinsic STRING-PREFIX
// sniff. For the Kotlin idiom where a property's read/write is split across a read-only `val X` + a standalone
// `fun setX(v)` (e.g. StringBuilder.length + setLength()), each accessor carries @ClrProperty with the SAME `name`.
// Distinct from @ClrIntrinsic (which binds to a like-named .NET METHOD). Indexers (get_Item(i)/set_Item(i,v) — they take
// an index arg) are genuine methods and STAY @ClrIntrinsic. No default arg on `access` (cross-module default-arg values
// are dropped by the frontend KLIB); always pass both `access` and `name`.
@Target(AnnotationTarget.FUNCTION, AnnotationTarget.PROPERTY)
public annotation class ClrProperty(val access: Int, val name: String)

// Marks a PLAIN-typed stdlib method parameter as passed BY REFERENCE (`ref`/`out`) to the bound BCL member. Kotlin has
// no `ref`/`out` syntax, so the byref-ness is carried as binding METADATA on a normal parameter (a plain `Int`, NOT a
// CLR-interop `ClrRef<T>`): bir2cir reads it from the REFERENCE assembly and wraps that argument position `byref:` in
// the @ClrIntrinsic-substituted call, so ilemit resolves the `ref`/`out` overload and emits the address-load
// (ldloca for a local, ldflda for a field). This keeps the CLR stdlib ABI identical to the standard (JVM) Kotlin
// stdlib — the visible signature is unchanged — so user code stays source/ABI-compatible; `ClrRef<T>`/`byref` stay
// USER-code CLR-interop intrinsics only and never appear in stdlib source. A marker (no args): the position is the
// only datum. (kotc also reads it, but ONLY to shape the argument as an addressable lvalue — the backing FIELD of a
// property read rather than its getter call; the CLR call-substitution decision itself is bir2cir's.)
@Target(AnnotationTarget.VALUE_PARAMETER)
public annotation class ClrRefArgument

// Marks an exclusive-end parameter of an @ClrIntrinsic binding whose CLR target takes a count in the same slot.
// `startIndex` names the zero-based position in the Kotlin declaration's ordinary parameter list (the receiver is not
// counted) whose value must be subtracted from this one. bir2cir preserves Kotlin's receiver/argument evaluation order
// and evaluates both indices once while rewriting end -> end - start. Internal: this is compiler-provided stdlib
// binding vocabulary, not a user-facing interop annotation.
@Target(AnnotationTarget.VALUE_PARAMETER)
internal annotation class ClrCountFromExclusiveEnd(val startIndex: Int)

// The selected slot publishes arrays only when its virtual implementation is native.
@Target(AnnotationTarget.FUNCTION)
@Retention(AnnotationRetention.SOURCE)
internal annotation class ClrVirtualArrayPublication
