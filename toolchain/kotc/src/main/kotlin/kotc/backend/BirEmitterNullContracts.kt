package kotc.backend

import kotc.bir.TypeNode
import kotc.bir.BirStatement
import kotc.bir.BirConstant
import kotc.bir.BirConditionalBranch
import kotc.bir.BirIf
import kotc.bir.BirNew
import kotc.bir.BirLiteral
import kotc.bir.BirLocal
import kotc.bir.BirObjectEquals
import kotc.bir.BirThrow
import kotc.bir.BirExpression
import kotc.bir.BirConditional
import kotc.bir.BirUnaryOperation
import kotc.bir.BirNullableHasValue
import kotc.bir.BirNullableValue
import kotc.bir.BirThrowExpression

import org.jetbrains.kotlin.descriptors.Visibilities
import org.jetbrains.kotlin.ir.declarations.IrDeclarationWithVisibility
import org.jetbrains.kotlin.ir.declarations.IrFunction
import org.jetbrains.kotlin.ir.declarations.IrParameterKind
import org.jetbrains.kotlin.ir.declarations.IrSimpleFunction
import org.jetbrains.kotlin.ir.symbols.IrClassSymbol
import org.jetbrains.kotlin.ir.symbols.IrTypeParameterSymbol
import org.jetbrains.kotlin.ir.types.IrSimpleType
import org.jetbrains.kotlin.ir.types.SimpleTypeNullability
import org.jetbrains.kotlin.ir.types.IrType
import org.jetbrains.kotlin.ir.types.classFqName
import org.jetbrains.kotlin.ir.types.classifierOrNull
import org.jetbrains.kotlin.ir.types.isMarkedNullable
import org.jetbrains.kotlin.ir.types.isNothing
import org.jetbrains.kotlin.ir.types.isUnit
import org.jetbrains.kotlin.ir.util.fqNameWhenAvailable
import org.jetbrains.kotlin.ir.util.parentClassOrNull

// Design-by-contract on the PUBLIC/PROTECTED surface (#6). JVM Kotlin inserts
// `Intrinsics.checkNotNullParameter(v,"name")` at public-function entry via
// `org.jetbrains.kotlin.backend.jvm.lower.JvmArgumentNullabilityAssertionsLowering` — a JVM-BACKEND lowering that
// is NOT part of the Configuration->FIR->Fir2Ir pipeline kotc runs, so the IR kotc sees carries NO such checks.
// We therefore SYNTHESIZE them as ordinary BIR at each body-emission site, reusing the same null-check/throw shape
// kotc already emits for `x!!` (CHECK_NOT_NULL, BirEmitterCalls.kt): a plain `kotlin.NullPointerException` throw that
// bir2cir's MemberCallSubstitution resolves (@ClrTypeAlias) to the BCL exception. This is a Kotlin-language contract
// (visibility + nullability, both frontend facts); kotc names NO CLR type here.
//
// Postconditions (a deliberate DotKt addition beyond JVM Kotlin, guarding a null leaking OUT via a platform/unsound
// return) live alongside in returnCheckMessage / postconditionReturns, wired at the IrReturn emission (see
// BirEmitterStatements.kt).

/**
 * A NON-NULL REFERENCE type that can meaningfully be null-checked. FALSE for:
 *  - a nullable `T?` (a null is legitimate),
 *  - a type parameter / non-class classifier (generics are REIFIED on the CLR — a bare `T` may instantiate to a
 *    value type, so a null-check would force a box and be semantically meaningless: `clr-all-type-args-reified`),
 *  - a primitive/unsigned (`kotlin.Int`/`kotlin.UInt`/… -> a CLR value type, never null),
 *  - the compiler's `ClrRef<T>` vocabulary (-> a CLR managed pointer, not a nullable object reference),
 *  - `Unit`/`Nothing`.
 * A Kotlin value class still has a non-null contract. Its physical representation is decided by bir2cir.
 */
private val CLR_NON_REFERENCE_INTRINSIC_CLASSES = setOf("kotlin.clr.ClrRef", "kotlin.clr.ClrPointer", "kotlin.clr.ClrFunctionPointer")

internal fun BirEmitter.needsNonNullCheck(t: IrType): Boolean {
	if (t.isMarkedNullable()) return false
	if (t.classifierOrNull !is IrClassSymbol) return false          // type parameter / other -> skip
	if (t.isPrimitiveOrUnsigned()) return false
	if (t.isUnit() || t.isNothing()) return false
	if (t.classFqName?.asString() in CLR_NON_REFERENCE_INTRINSIC_CLASSES) return false
	return true
}

/**
 * Is `fn`'s Kotlin visibility part of the PUBLIC surface a null may cross into from outside the module — PUBLIC,
 * PROTECTED, or `@PublishedApi internal` (the cross-assembly inline surface whose physical CLR access bir2cir widens)?
 * Gates on the RAW IR visibility, NOT `visOf`'s emitted string: `visOf` maps `Local` to "public" (a trap), so using
 * it would wrongly include local functions. PRIVATE/INTERNAL/LOCAL are trusted within the module -> no check.
 */
internal fun BirEmitter.isPublicSurface(fn: IrDeclarationWithVisibility): Boolean =
	when (fn.visibility.delegate) {
		Visibilities.Public, Visibilities.Protected -> true
		Visibilities.Internal -> {
			val host = (fn as? IrSimpleFunction)?.correspondingPropertySymbol?.owner ?: fn
			host.annotations.any { it.type.classFqName?.asString() == "kotlin.PublishedApi" }
		}
		else -> false
	}

/**
 * A genuine NAMED owner (top-level, or a real class/interface/object) — excludes members of anonymous objects
 * (`object : Iterator<T> {…}`, whose IrClass name is the special `<no name provided>`). Their members are public
 * overrides but synthetic; checking them is only noise/bloat, so skip.
 */
private fun BirEmitter.ownerIsNamed(fn: IrFunction): Boolean {
	val owner = fn.parentClassOrNull ?: return true
	return !owner.name.isSpecial
}

internal fun nullConstant(): BirConstant =
	BirConstant(TypeNode.Nullable(TypeNode.Fqn("kotlin.Nothing")), BirLiteral.NullLiteral)

// A mutable alias may supply null after a valid write. It is the selected
// value use (T & Any), not the formal binder T, that excludes null.
internal fun IrType.requiresDefinitelyNonNullRead(): Boolean =
	this is IrSimpleType && classifier is IrTypeParameterSymbol &&
		nullability == SimpleTypeNullability.DEFINITELY_NOT_NULL

internal fun BirEmitter.checkedRead(type: IrType, value: BirExpression, address: Boolean): BirExpression {
	if (!type.requiresDefinitelyNonNullRead()) return value
	// A location is not read when passed by reference. A call producing a
	// temporary, however, evaluates its result before taking the address.
	if (address && when (value) {
		is kotc.bir.BirLocal, is kotc.bir.BirArrayGet, is kotc.bir.BirStackGet,
		is kotc.bir.BirFieldGet, is kotc.bir.BirStaticFieldGet, is kotc.bir.BirByRefLoad -> true
		else -> false
	}) return value
	return wrapNonNullValue(value, type, "null in a definitely non-null value")
}

/** The already-bound value is read, never evaluated again, on either non-null path. */
internal fun nonNullResult(value: BirLocal, failure: BirExpression, nullableElement: TypeNode? = null): BirConditional =
	if (nullableElement != null) BirConditional(
		BirNullableHasValue(nullableElement, value), BirNullableValue(nullableElement, value), failure,
	) else BirConditional(BirUnaryOperation("!", BirObjectEquals(value, nullConstant())), value, failure)

/** `new <type>(msg?)` on the constructor [select] picks for its parameter vector: `(String?)` with a message, `()`
 *  without one. A null message selects the no-arg constructor, not a null string argument. */
internal fun exceptionConstruction(type: TypeNode.Fqn, message: String?, select: (List<TypeNode>) -> String): BirNew {
	val stringType = TypeNode.Fqn("kotlin.String")
	val parameterTypes = if (message == null) emptyList() else listOf(TypeNode.Nullable(stringType))
	return BirNew(
		type = type,
		argTypes = parameterTypes,
		args = if (message == null) emptyList() else listOf(BirConstant(stringType, BirLiteral.TextLiteral(message))),
		constructorDeclarationId = select(parameterTypes),
	)
}

/** `if (<ref> == null) throw NullPointerException(<msg>)` as a single `if`-branch BIR statement (no stack merge). */
internal fun BirEmitter.parameterNullCheck(parameter: BirLocalSlot, message: String): BirIf =
	parameterNullGuard(parameter, newExc("kotlin.NullPointerException", message))

internal fun parameterNullGuard(parameter: BirLocalSlot, exception: BirNew): BirIf {
	return BirIf(listOf(BirConditionalBranch(
		cond = BirObjectEquals(parameter.read(),
			BirConstant(TypeNode.Nullable(TypeNode.Fqn("kotlin.Nothing")), BirLiteral.NullLiteral)),
		body = listOf(BirThrow(exception)),
	)))
}

/**
 * Entry PRECONDITION statements for `fn`'s NON-NULL REFERENCE **value** parameters (a setter's `value` rides as a
 * Regular param). Returns the BIR `if`-throw statements to PREPEND to the body, or empty when `fn` is out of scope
 * (not public surface / anonymous owner / inline). Inline functions are excluded: `method()`'s emitted body IS the
 * `[KotlinInlineBody]` splice payload, so a check would appear only in cross-module splices while same-module splices
 * (spliceBodyWithReturns re-emits the IR independently) would NOT carry it — an inconsistency; and the inline lambda
 * param is the thing JVM explicitly skips anyway.
 *
 * RECEIVERS are NOT checked (only value parameters): the dispatch receiver can never be null (you cannot call a
 * member on null in Kotlin), and an EXTENSION receiver can be LEGITIMATELY null on the CLR — a Kotlin extension on a
 * companion object (`fun String.Companion.format(...)`) lowers to a static method whose `__self` is a null singleton
 * (companion-object elision), so a receiver null-check there fires spuriously (the il-fmt regression). JVM asserts
 * the extension receiver, but that is a JVM-ism the CLR companion representation makes unsound — a deliberate DotKt
 * deviation (docs/dotkt-semantics.md).
 */
internal fun BirEmitter.preconditionChecks(fn: IrFunction): List<BirStatement> {
	if (!isPublicSurface(fn) || !ownerIsNamed(fn) || fn.isInline) return emptyList()
	val ownerMethod = fn.fqNameWhenAvailable?.asString() ?: fn.name.asString()
	val out = ArrayList<BirStatement>()
	for (p in fn.parameters) {
		if (p.kind != IrParameterKind.Regular) continue             // receivers/context params -> skip (see kdoc)
		if (!needsNonNullCheck(p.type)) continue
		val msg = "Parameter specified as non-null is null: $ownerMethod, parameter ${p.name.asString()}"
		out.add(parameterNullCheck(localBinding(p), msg))
	}
	return out
}

/**
 * The plain NPE message text for `fn`'s NON-NULL REFERENCE return POSTCONDITION, or null when `fn` is out of scope. A
 * postcondition is a deliberate DotKt addition beyond JVM Kotlin — it guards a null leaking OUT of a public member via
 * a platform type / an unsound generic. Registered on `fn`'s return-target symbol around body emission (see
 * `withReturnPostcondition`); `stmt(IrReturn)` then wraps a genuine return value in a bind-check-throw valueBlock.
 * SUSPEND functions are excluded: kotc emits their body plainly and bir2cir builds the Continuation state machine, so
 * wrapping the return value would collide with the shape that lowering rewrites. Inline is excluded for the same
 * splice-inconsistency reason as preconditions.
 */
internal fun BirEmitter.returnCheckMessage(fn: IrSimpleFunction): String? {
	if (!isPublicSurface(fn) || !ownerIsNamed(fn) || fn.isInline || fn.isSuspend) return null
	if (!needsNonNullCheck(fn.returnType)) return null
	val ownerMethod = fn.fqNameWhenAvailable?.asString() ?: fn.name.asString()
	return "$ownerMethod, non-null return value is null"
}

/** Registers `fn`'s return postcondition (if any) for the duration of `emit`, then removes it. */
internal fun <T> BirEmitter.withReturnPostcondition(fn: IrSimpleFunction, emit: () -> T): T {
	val msg = returnCheckMessage(fn) ?: return emit()
	postconditionReturns[fn.symbol] = msg
	try { return emit() } finally { postconditionReturns.remove(fn.symbol) }
}

/**
 * Enforce a Kotlin non-null value contract: bind once, yield the non-null value, or throw Kotlin NPE.
 * Used by explicit checked casts and public return postconditions. The compiler-only name cannot alias a source
 * parameter; source locals already use their declaration-owned slots.
 */
internal fun BirEmitter.wrapNonNullValue(value: kotc.bir.BirExpression, valueType: IrType, message: String): kotc.bir.BirValueBlock {
	val nv = BirLocalSlot("dotkt\$nonNullValue${scopeCounter++}")
	val nvLoc = nv.read()
	val throwNpe = BirThrowExpression(newExc("kotlin.NullPointerException", message))
	return sourceValueBlock(
		stmts = listOf(nv.variable(birType(valueType), init = kotc.bir.BirField.Value(value))),
		result = nonNullResult(nvLoc, throwNpe),
	)
}
