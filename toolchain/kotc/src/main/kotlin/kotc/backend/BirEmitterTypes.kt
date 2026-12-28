package kotc.backend

import kotc.bir.TypeNode
import org.jetbrains.kotlin.builtins.functions.FunctionTypeKind
import org.jetbrains.kotlin.builtins.functions.FunctionTypeKindExtractor
import org.jetbrains.kotlin.backend.common.collectTailRecursionCalls
import org.jetbrains.kotlin.descriptors.ClassKind
import org.jetbrains.kotlin.descriptors.Modality
import org.jetbrains.kotlin.descriptors.Visibilities
import org.jetbrains.kotlin.ir.declarations.IrDeclarationWithVisibility
import org.jetbrains.kotlin.ir.declarations.IrAnonymousInitializer
import org.jetbrains.kotlin.ir.declarations.IrClass
import org.jetbrains.kotlin.ir.declarations.IrConstructor
import org.jetbrains.kotlin.ir.declarations.IrFile
import org.jetbrains.kotlin.ir.declarations.IrFunction
import org.jetbrains.kotlin.ir.declarations.IrParameterKind
import org.jetbrains.kotlin.ir.declarations.IrProperty
import org.jetbrains.kotlin.ir.declarations.IrSimpleFunction
import org.jetbrains.kotlin.ir.declarations.IrVariable
import org.jetbrains.kotlin.ir.expressions.IrBlock
import org.jetbrains.kotlin.ir.expressions.IrBlockBody
import org.jetbrains.kotlin.ir.expressions.IrConst
import org.jetbrains.kotlin.ir.expressions.IrConstructorCall
import org.jetbrains.kotlin.ir.expressions.IrDelegatingConstructorCall
import org.jetbrains.kotlin.ir.expressions.IrClassReference
import org.jetbrains.kotlin.ir.expressions.IrEnumConstructorCall
import org.jetbrains.kotlin.ir.expressions.IrExpression
import org.jetbrains.kotlin.ir.expressions.IrExpressionBody
import org.jetbrains.kotlin.ir.declarations.IrEnumEntry
import org.jetbrains.kotlin.ir.expressions.IrGetEnumValue
import org.jetbrains.kotlin.ir.expressions.IrGetField
import org.jetbrains.kotlin.ir.expressions.IrGetObjectValue
import org.jetbrains.kotlin.ir.expressions.IrGetValue
import org.jetbrains.kotlin.ir.expressions.IrInstanceInitializerCall
import org.jetbrains.kotlin.ir.expressions.IrReturn
import org.jetbrains.kotlin.ir.expressions.IrSetField
import org.jetbrains.kotlin.ir.expressions.IrSetValue
import org.jetbrains.kotlin.ir.expressions.IrStringConcatenation
import org.jetbrains.kotlin.ir.expressions.IrThrow
import org.jetbrains.kotlin.ir.expressions.IrTry
import org.jetbrains.kotlin.ir.expressions.IrTypeOperatorCall
import org.jetbrains.kotlin.ir.expressions.IrTypeOperator
import org.jetbrains.kotlin.ir.expressions.IrWhen
import org.jetbrains.kotlin.ir.expressions.IrComposite
import org.jetbrains.kotlin.ir.expressions.IrDoWhileLoop
import org.jetbrains.kotlin.ir.expressions.IrVararg
import org.jetbrains.kotlin.ir.expressions.IrSpreadElement
import org.jetbrains.kotlin.ir.expressions.IrFunctionExpression
import org.jetbrains.kotlin.ir.expressions.IrPropertyReference
import org.jetbrains.kotlin.ir.expressions.IrFunctionReference
import org.jetbrains.kotlin.ir.expressions.IrGetClass
import org.jetbrains.kotlin.ir.declarations.IrLocalDelegatedProperty
import org.jetbrains.kotlin.ir.declarations.IrValueDeclaration
import org.jetbrains.kotlin.ir.declarations.IrValueParameter
import org.jetbrains.kotlin.ir.IrElement
import org.jetbrains.kotlin.ir.visitors.IrVisitorVoid
import org.jetbrains.kotlin.ir.visitors.acceptVoid
import org.jetbrains.kotlin.ir.visitors.acceptChildrenVoid
import org.jetbrains.kotlin.ir.types.IrSimpleType
import org.jetbrains.kotlin.ir.types.IrTypeProjection
import org.jetbrains.kotlin.ir.types.SimpleTypeNullability
import org.jetbrains.kotlin.ir.expressions.IrWhileLoop
import org.jetbrains.kotlin.ir.expressions.IrBreak
import org.jetbrains.kotlin.ir.expressions.IrContinue
import org.jetbrains.kotlin.ir.expressions.IrStatementOrigin
import org.jetbrains.kotlin.ir.util.classId
import org.jetbrains.kotlin.ir.util.fqNameWhenAvailable
import org.jetbrains.kotlin.ir.util.eraseTypeParameters
import org.jetbrains.kotlin.ir.util.collectRealOverrides
import org.jetbrains.kotlin.ir.util.resolveFakeOverride
import org.jetbrains.kotlin.ir.declarations.IrTypeParameter
import org.jetbrains.kotlin.ir.symbols.IrTypeParameterSymbol
import org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI
import org.jetbrains.kotlin.ir.types.IrType
import org.jetbrains.kotlin.ir.types.classFqName
import org.jetbrains.kotlin.ir.types.classifierOrNull
import org.jetbrains.kotlin.ir.types.isUnit
import org.jetbrains.kotlin.ir.types.isMarkedNullable
import org.jetbrains.kotlin.ir.types.isBoxedArray
import org.jetbrains.kotlin.ir.types.isPrimitiveType
import org.jetbrains.kotlin.ir.types.isUnsignedType
import org.jetbrains.kotlin.ir.util.isPrimitiveArray
import org.jetbrains.kotlin.ir.types.defaultType
import org.jetbrains.kotlin.ir.util.defaultType
import org.jetbrains.kotlin.ir.types.makeNotNull
import org.jetbrains.kotlin.ir.util.fqNameWhenAvailable
import org.jetbrains.kotlin.ir.IrFileEntry
import org.jetbrains.kotlin.cli.common.messages.MessageCollector
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageLocation
import java.io.File

private val standardFunctionClasses = FunctionTypeKindExtractor(listOf(
    FunctionTypeKind.Function, FunctionTypeKind.KFunction, FunctionTypeKind.SuspendFunction, FunctionTypeKind.KSuspendFunction,
))

private fun IrType.functionTypeKind(): FunctionTypeKind? =
	classFqName?.let { standardFunctionClasses.getFunctionalClassKind(it.parent(), it.shortName().asString()) }

/** Only a regular parameter with a declared non-null function type can be an inline lambda slot.
 *  Inspect the declaration directly: rendering its BIR type can substitute type arguments inside a default. */
internal fun IrValueParameter.isRegularFunctionParameter(): Boolean {
	val declared = type as? IrSimpleType ?: return false
	return kind == IrParameterKind.Regular && !declared.isMarkedNullable() &&
		declared.arguments.isNotEmpty() && declared.functionTypeKind() != null
}

internal fun BirEmitter.functionProtocolOwner(view: IrSimpleFunction): IrClass? {
    if (!view.isOperator || view.name != org.jetbrains.kotlin.util.OperatorNameConventions.INVOKE) return null
    val builtins = irBuiltIns ?: return null
    val owner = view.parent as? IrClass ?: return null
    val fqName = owner.fqNameWhenAvailable ?: return null
    val (kind, arity) = standardFunctionClasses.getFunctionalClassKindWithArity(fqName.parent(), fqName.shortName().asString()) ?: return null
    val canonical = when (kind) {
        FunctionTypeKind.Function -> builtins.functionN(arity)
        FunctionTypeKind.KFunction -> builtins.kFunctionN(arity)
        FunctionTypeKind.SuspendFunction -> builtins.suspendFunctionN(arity)
        FunctionTypeKind.KSuspendFunction -> builtins.kSuspendFunctionN(arity)
        else -> return null
    }
    if (owner.symbol != canonical.symbol) return null
    val operator = canonical.declarations.filterIsInstance<IrSimpleFunction>().single { it.name == view.name && it.isOperator }
    return canonical.takeIf { operator.symbol == view.symbol }
}

internal fun BirEmitter.selectedFunctionApplication(view: IrSimpleFunction, selected: IrSimpleFunction, receiverType: IrType?): TypeNode.Fn? {
    val canonical = functionProtocolOwner(view) ?: return null
    if (selected.symbol != view.symbol && view.overriddenSymbols.none { it == selected.symbol }) return null
    return birType(selectedMemberOwnerType(canonical, checkNotNull(receiverType))) as TypeNode.Fn
}

internal fun BirEmitter.functionClassifierOperand(type: IrType): TypeNode.Fn? {
    val fqName = type.classFqName ?: return null
    val (kind, arity) = standardFunctionClasses.getFunctionalClassKindWithArity(fqName.parent(), fqName.shortName().asString()) ?: return null
    return TypeNode.Fn(kind == FunctionTypeKind.SuspendFunction || kind == FunctionTypeKind.KSuspendFunction,
        TypeNode.Star, List(arity) { TypeNode.Star },
        reflective = true.takeIf { kind == FunctionTypeKind.KFunction || kind == FunctionTypeKind.KSuspendFunction })
}

// Kotlin's erased classifier application has no lexical type-variable slots,
// including those captured by an inner/local class.
internal fun BirEmitter.erasedTypeOperand(type: IrType): TypeNode? {
    // Array checks retain the declaration-site component bound, not the type
    // argument later substituted while copying an inline body.
    if (type.classFqName?.asString() == "kotlin.Array") {
        val argument = (type as? IrSimpleType)?.arguments?.singleOrNull() as? IrTypeProjection ?: return null
        val component = erasedTypeOperand(argument.type) ?: return null
        val variance = if (argument.variance == org.jetbrains.kotlin.types.Variance.IN_VARIANCE) "in" else "out"
        val array = TypeNode.Array(TypeNode.Projection(variance, component))
        return if (type.isMarkedNullable()) TypeNode.Nullable(array) else array
    }
    val parameter = (type.classifierOrNull as? org.jetbrains.kotlin.ir.symbols.IrTypeParameterSymbol)?.owner ?: return null
    if (parameter.isReified) return null
    val erased = type.eraseTypeParameters()
    val klass = (erased.classifierOrNull as? org.jetbrains.kotlin.ir.symbols.IrClassSymbol)?.owner
    val function = functionClassifierOperand(erased)
    val raw = when {
        function != null -> function
        klass != null && (klass.isInner || liftedCaptureArgs(klass).isNotEmpty()) ->
            sourceClassifierType(klass, List(klass.typeParameters.size + innerEnclosingTypeParams(klass).size
                + liftedCaptureArgs(klass).size) { TypeNode.Star })
        else -> return birType(erased)
    }
    return if (erased.isMarkedNullable()) TypeNode.Nullable(raw) else raw
}

internal fun BirEmitter.birType(t0: IrType): TypeNode {
	// A default expression is the CALLEE's IR, rendered into the CALLER's frame (see [filledArgs]).
	// Every type it mentions — a parameter type, a receiver's own type, the owner of a member
	// it reads — is written in the CALLEE's type-parameter frame, where a positional type VARIABLE names a slot the
	// caller's frame does not have. Closing them against THIS call site's instantiation is the type-level half of the
	// same substitution, and it belongs at this one chokepoint: every rendered type reaches the emitted BIR through
	// here, so no reader of a spliced default has to remember to ask. Identity outside a default (the field is null).
	val close = (if (defaultTypeArgumentDepth > 0) defaultTypeArgSubst else defaultTypeSubst)
		?: return renderClosedType(t0)
	// Substitution closes the whole tree. A recursive call can put the very
	// same symbol in the caller's argument (T -> List<T>); it is no longer
	// a callee variable when descending through that argument.
	val closed = close(t0) ?: return TypeNode.Star
	return withDefaultTypeFrame(defaultTypeFrame.closed) { renderClosedType(closed) }
}

private fun BirEmitter.renderClosedType(t: IrType): TypeNode {
	val parameter = (t.classifierOrNull as? IrTypeParameterSymbol)
		?.let { currentTypeParameter(it.owner) }
	// UNIFORM nullability: any `T?` -> `{t:nullable,of:<non-null core>}`, for VALUE, REFERENCE, and type-variable
	// types alike (spec §1). kotc stays CLR-free — it does NOT distinguish struct from ref; nullability rides the
	// type node only, and the decl-level `nullable`/`retNullable` flags are RETIRED. bir2cir DERIVES the CLR form
	// (value `Nullable<T>` vs reference NRT byte) from this node. Wrapping the non-null core makes every early-return
	// special case below (ClrRef/Span/array/fn/Comparator/charSeq/coroutine-fn/type-parameter) apply to the core.
	if (t.isMarkedNullable()) {
		// A platform/flexible type `T!` (`(T..T?)`) surfaces in IR as the nullable upper bound carrying the
		// `@kotlin.internal.ir.FlexibleNullability` marker (attached by Fir2Ir's specialAnnotationsProvider — see
		// ClrCliPipeline). It is a pure nullability ANNOTATION, not a genuine `T?`: emit `{t:oblivious}` so bir2cir
		// lowers a VALUE inner to the BARE `int32` (a dll2klib-projected `[MaybeNull]` `ThreadLocal<Int>.Value` reads
		// `0` when unset, NOT `Nullable<int32>` — #8) and a REFERENCE inner to an NRT-oblivious ref. A genuine user
		// `T?` has no marker and stays `{t:nullable}` (→ `Nullable<int32>` / a `?`-marked reference).
		// makeNotNull() manufactures a definitely-not-null use of a variable. For these
		// wrappers the core is just the selected variable, with no added use-site qualifier.
		val core = parameter ?: birType(t.makeNotNull())
		if (t.hasFlexibleNullability()) return TypeNode.Oblivious(core)
		return TypeNode.Nullable(core)
	}
	if (parameter != null) {
		// Qualify the selected application, not the binder or its declared bound.
		return if ((t as? IrSimpleType)?.nullability == SimpleTypeNullability.DEFINITELY_NOT_NULL)
			definitelyNotNullUse(parameter)
		else parameter
	}
	// The intrinsic `kotlin.clr.ClrRef<T>` -> `byRef T` (a managed reference).
	if (t.classFqName?.asString() == "kotlin.clr.ClrRef")
		return TypeNode.ByRef(argType(t, 0) ?: OBJ)
	// The intrinsic `kotlin.clr.Span<T>` -> the FAITHFUL `kotlin.clr.Span<T>` identity. Substituting it to the
	// real `System.Span<T>` is a CLR-representation decision (the last naked `System.*` name in kotc), so bir2cir
	// owns it (LowerType), exactly like every other @ClrTypeAlias / primitive substitution.
	if (t.classFqName?.asString() == "kotlin.clr.Span")
		return TypeNode.Fqn("kotlin.clr.Span", listOf(argType(t, 0) ?: OBJ))
	// A reference array `kotlin.Array<E>` -> `TypeNode.Array(<E>)` (the element rides its own faithful identity).
	if (t.isBoxedArray) return TypeNode.Array(arrayElemType(t))
	// A SIGNED primitive array (`kotlin.IntArray`/…) OR an unsigned specialized array (`kotlin.UByteArray`/…, #76)
	// -> the FAITHFUL FQN identity (the type's OWN FQN, read from the IR — not a kotlin.* table); deciding
	// "IntArray/UByteArray IS an array of Int/UByte" is a REPRESENTATION decision that belongs in bir2cir (it
	// decomposes this token to `Array(elem)`). The array intrinsics (arrayGet/arraySet/forArray) + the sized ctor
	// are likewise bir2cir-derived off it. Unsigned mirrors signed exactly, in ALL builds (no build-mode gate).
	if (t.isPrimitiveArray() || selectsUnsignedArray(t.classifierOrNull)) return TypeNode.Fqn(t.classFqName!!.asString())
	val fqp = t.classFqName?.asString()
	// kotlin.text.Regex stays its bare `kotlin.*` FQN here (falls through to the user-class `@kotlin.text.Regex`
	// path below); bir2cir substitutes it to System.Text.RegularExpressions.Regex off the stdlib's @ClrTypeAlias
	// on the Regex class (metadata-driven — layer purity, no CLR name in kotc).
	// NOTE: kotlin.text.MatchResult is a REAL emitted Kotlin interface (runtime/stdlib/.../MatchResult.kt) with a real
	// CLR realization (ClrMatchResult over a System...Match); it must NOT be aliased to System...Match here — doing so
	// made `ClrMatchResult : MatchResult` try to implement a CLASS as an interface (TypeLoadException). A MatchResult
	// reference resolves as a referenced stdlib type (ilemit's MapType referenced-type fallback).
	// Kotlin throwables stay their bare `kotlin.*` FQN here (emitted as `@kotlin.IllegalArgumentException`, etc. via
	// the user-class fall-through below); bir2cir lowers them to the BCL base off the stdlib's @ClrTypeAlias on each
	// exception class (metadata-driven). A custom `class E : Exception(msg)`
	// supertype rides the same path; `.message`/`.cause` are plain property reads that bir2cir substitutes to
	// clrPropGet System.Exception.Message/.InnerException off the @ClrProperty binding (no kotc BCL-name knowledge).
	// kotlin.AutoCloseable (and its jar typealias kotlin.io.Closeable) stays its bare `kotlin.*` FQN here (falls
	// through to the user-class `@kotlin.AutoCloseable` path below); bir2cir substitutes it to System.IDisposable off
	// the stdlib's @ClrTypeAlias binding (layer purity — no CLR type name in kotc). The `close()->Dispose` member
	// rename + the `use{}` finally call are likewise metadata-driven (@ClrIntrinsic("Dispose")).
	// kotlin.CharSequence stays its plain `kotlin.CharSequence` FQN identity (the general interface branch below emits
	// the same bare Fqn — it is non-generic with no clrName); bir2cir SUBSTITUTES it to the synthesized
	// `dotkt_CharSequence` interface (no faithful .NET equivalent), exactly as it substitutes `kotlin.String`.
	// Function applications retain every parameter and the result, even when a slot is a star.
	// The receiver remains distinct so metadata can restore an extension function in another module.
	val functionKind = t.functionTypeKind()
	if (functionKind != null && t is IrSimpleType && t.arguments.isNotEmpty()) {
		val args = t.arguments.map(::birTypeProjection)
		val params = args.dropLast(1)
		val suspend = functionKind == FunctionTypeKind.SuspendFunction || functionKind == FunctionTypeKind.KSuspendFunction
		// An unbound KFunction reference (e.g. Char::uppercaseChar) takes its
		// receiver as an ordinary first argument to the lifted reference target.
		val extension = functionKind != FunctionTypeKind.KFunction && params.isNotEmpty() &&
			t.annotations.any { it.type.classFqName?.asString() == "kotlin.ExtensionFunctionType" }
		return if (extension) TypeNode.Fn(suspend, args.last(), params.drop(1), params.first())
		else TypeNode.Fn(suspend, args.last(), params, reflective = true.takeIf {
			functionKind == FunctionTypeKind.KFunction || functionKind == FunctionTypeKind.KSuspendFunction })
	}
	// `by lazy` delegate: kotlin.Lazy<T> is a REAL emitted stdlib interface (its impl `UnsafeLazyImpl` is pure
	// Kotlin, produced by the stdlib `lazy()` function) — kotc emits the plain Kotlin type identity and falls
	// through to the user-class/interface branch below (`@kotlin.Lazy[…]`). It is NOT aliased to System.Lazy:
	// that CLR type is SEALED, so a Kotlin class could not implement it, and the alias was pure CLR knowledge
	// that must not live in kotc (layer purity — cf. coerce/isBlank pure-body migration).
	// kotlin.reflect.KProperty0/KMutableProperty0/KProperty1/KMutableProperty1 (a `::prop` callable reference's
	// type, and the compiler-synthesized KProperty argument of a delegate's getValue/setValue) are REAL emitted
	// stdlib interfaces (KPropertyClr.kt) — falls through to the user-class/interface branch below
	// (`kotlin.reflect.KProperty0[…]` etc.), the SAME real-generic-stdlib-interface path as `kotlin.Lazy<T>` above.
	// kotc's `propertyRef`/`kPropertyStub` materialize REAL implementations of these interfaces (#70) — no more
	// synthetic `dotkt$KProperty` name-bag identity here.
	// kotlin.properties.Read(Write)Property<T,V> is NOT monomorphized: it falls through to the
	// user-class/interface branch below (`@kotlin.properties.ReadWriteProperty[…]`), the REAL generic
	// stdlib interface — same as `by lazy`'s `kotlin.Lazy<T>`. A delegate field/local typed as this
	// interface, the value from `Delegates.observable(…)`, and the getValue/setValue dispatch owner then
	// all agree on one type identity (ilverify-clean). The real generic interface is used (as generic
	// `kotlin.Lazy<T>` works with a value V).
	// kotc emits the Kotlin FQN identity as-is for a SOURCE TYPE — it knows nothing about the CLR. bir2cir lowers
	// these (kotlin.Int -> System.Int32, kotlin.Unit -> System.Void, …). NO `int`/`void`/`System.Int32` here.
	t.classFqName?.asString()?.takeIf { it in scalarVocabulary }?.let { return TypeNode.Fqn(it) }
	// A (Mutable)Iterator<E>/Iterable<E> — for ANY element E, type-parameter (`gp:E`) or concrete (`int`) alike —
	// maps to the REAL generic identity via the FQN path below: `kotlin.collections.Iterator[E]` (a real emitted
	// stdlib interface) / `Iterable[E]` (bir2cir @ClrTypeAlias'd to `System.Collections.Generic.IEnumerable<E>`).
	// kotc produces no per-element monomorphized synthetic: the reverse GetEnumerator bridge in ilemit + the real
	// generic Iterator interface handle the IEnumerable<->Iterator read-as (roadmap step 3).
	val klass = t.classifierOrNull?.owner as? IrClass
	// A projected .NET type ("clr:System.Text.StringBuilder"); a constructed generic .NET type
	// (`Collection<Int>`) carries its concrete args as `clrg:<openName>[int]`.
	val clrTypeParams = klass?.typeParameters
	klass?.let(::importedTypeHead)?.let { head ->
		// A projected .NET / stdlib type identity: emit its Kotlin FQN (`netName`) as an `fqn`. bir2cir/ilemit
		// resolve whether it is a referenced .NET type / generic (the old `clr:`/`clrg:` decision). A nested
		// nullable type-parameter arg keeps its `nullable(tv)` marker (bir2cir erases it).
		val simple = t as? IrSimpleType
		val args = simple?.arguments?.map { arg ->
			if (simple.hasRawType()) TypeNode.Star
			else birTypeProjection(arg)
		}
		return when {
			!args.isNullOrEmpty() -> head.copy(args = args)
			// A generic external classifier referenced raw still needs its semantic arity. This is Kotlin's
			// existential `G<*>`, not a reified `G<Any>`; bir2cir chooses the CLR representation.
			!clrTypeParams.isNullOrEmpty() -> head.copy(args = clrTypeParams.map { TypeNode.Star })
			else -> head
		}
	}
	// Enums -> the real .NET enum type reference (package-qualified, like other user types).
	if (klass != null && klass.kind == ClassKind.ENUM_CLASS) return sourceClassifierType(klass)
	// Entry-specific bodies have their own already-projected Kotlin classifier. Preserve it in value slots
	// as well as member owners; capturing the entry's `this` must not erase its type to Any.
	if (klass?.kind == ClassKind.ENUM_ENTRY) anonNames[klass]?.let { return TypeNode.Fqn(it) }
	// A user-declared class/interface/object/annotation becomes a reference to that BIR type; a constructed user generic carries
	// concrete args. Object singleton types remain distinct classifiers at use sites (`value is Active` must not
	// collapse to `value is Any`), while anonymous objects resolve through `typeName`.
	if (klass != null && (klass.kind == ClassKind.CLASS || klass.kind == ClassKind.INTERFACE ||
		klass.kind == ClassKind.OBJECT || klass.kind == ClassKind.ANNOTATION_CLASS)) {
		// A LIFTED local class made generic over enclosing type params (liftLocalClass) is DENOTABLE — a `val l: L`
		// slot / member access `l.x` must name the CONSTRUCTED `L<T>`. Append the captured params (flattened LAST).
		// Empty for a non-generic local class and every other type. See liftedCaptureArgs.
		val liftedCaps = liftedCaptureArgs(klass, t)
		if (klass.isInner) {
			val arguments = (t as? IrSimpleType)?.arguments?.let { args ->
				if (t.hasRawType()) args.map { TypeNode.Star } else args.map(::birTypeProjection)
			}.orEmpty()
			// Erased IR types may carry only the inner class's own arguments. Their
			// absent outer arguments are projections, not variables of the use site.
			val arity = klass.typeParameters.size + innerSemanticEnclosingTypeParams(klass).size
			val complete = if (arguments.size >= arity) arguments else arguments + List(arity - arguments.size) { TypeNode.Star }
			val application = innerTypeArguments(klass, complete) + liftedCaps
			return sourceClassifierType(klass, application.takeIf { it.isNotEmpty() })
		}
		if (klass.typeParameters.isNotEmpty()) {
			val sargs = (t as? IrSimpleType)?.arguments
			if (!sargs.isNullOrEmpty()) {
				// Fir2Ir represents a RAW external generic using its lower-bound arguments (normally `Any`) plus the
				// synthetic `kotlin.internal.ir.RawType` annotation. Its IR renderer deliberately prints that shape as
				// `G<*>`, but reading only `IrTypeProjection.type` silently changes the Kotlin existential into `G<Any>`.
				// Preserve the frontend fact in BIR; bir2cir owns the physical existential/runtime representation.
				val semanticArgs = if (t.hasRawType()) sargs.map { TypeNode.Star }
				else sargs.map(::birTypeProjection)
				// A local classifier's IR may already include captured arguments, but their order need not match the
				// captured declaration segment emitted by sourceClassDefinition. Use that declaration's recorded correspondence.
				val all = if (liftedCaps.isEmpty()) semanticArgs else semanticArgs.take(klass.typeParameters.size) + liftedCaps
				return sourceClassifierType(klass, all)
			}
		}
		val head = liftedCaps
		return sourceClassifierType(klass, head.takeIf { it.isNotEmpty() })
	}
	return OBJ
}

private val scalarVocabulary = setOf(
	"kotlin.Unit", "kotlin.Nothing", "kotlin.Any", "kotlin.Int", "kotlin.Long", "kotlin.Short", "kotlin.Byte",
	"kotlin.Double", "kotlin.Float", "kotlin.Boolean", "kotlin.Char", "kotlin.String",
	"kotlin.UInt", "kotlin.ULong", "kotlin.UByte", "kotlin.UShort",
)

internal fun BirEmitter.classifierHead(klass: IrClass): TypeNode.Fqn = classifierApplication(klass, null)

// A singleton access selects storage on the actual object declaration. The
// value-type vocabulary may omit its scope; the field owner must retain it.
internal fun BirEmitter.objectStorageOwner(klass: IrClass): TypeNode.Fqn =
	importedTypeHead(klass) ?: sourceClassifierType(klass, preserveAuthority = true)

internal fun BirEmitter.classifierApplication(klass: IrClass, arguments: List<TypeNode>?): TypeNode.Fqn =
	importedTypeHead(klass)?.copy(args = arguments) ?: sourceClassifierType(klass, arguments)

private fun BirEmitter.sourceClassifierType(klass: IrClass, args: List<TypeNode>? = null, preserveAuthority: Boolean = false): TypeNode.Fqn {
	val name = typeName(klass)
	// Member owners of compiler vocabulary are the same semantic tokens used for
	// values. Only the canonical compiler declaration can supply these tokens.
	val scope = selectedClassifierIdentity(klass)?.assembly?.takeUnless {
		!preserveAuthority && it == kotc.pipeline.ClrKlibScopeCodec.STDLIB_AUTHORITY &&
			(name in scalarVocabulary || name in CLR_COMPILE_TIME_INTRINSIC_CLASSES || klass.defaultType.isBoxedArray ||
				klass.defaultType.isPrimitiveArray() || selectsUnsignedArray(klass.symbol))
	}
	return TypeNode.Fqn(name, args, sourceClassifier(klass, name),
		kotlinAssembly = scope)
}

internal fun BirEmitter.selectedClassifierIdentity(klass: IrClass): kotc.pipeline.ClrFirClassifierIds.Identity? {
	val ids = classifierIds ?: return null
	// Deserialized IR classes retain their originating FIR declaration. Consult that exact
	// symbol, not its ClassId: the canonical Kotlin spelling is not an assembly identity.
	val declaration = (klass as? org.jetbrains.kotlin.fir.lazy.Fir2IrLazyClass)?.fir
		?: (klass.metadata as? org.jetbrains.kotlin.fir.backend.FirMetadataSource.Class)?.fir
	return declaration?.let { ids.identity(it.symbol) }
}

private fun BirEmitter.sourceClassifier(klass: IrClass, bindingName: String, imported: Boolean = false): TypeNode.SourceClassifier? {
	// The IR ClassId owns the package/class boundary. Keep it separate from the spelling
	// used by the backend to bind the class; synthetic owners do not denote this ClassId.
	val raw = klass.classId?.takeUnless { it.isLocal } ?: return null
	val id = classifierIds?.logical(raw) ?: raw
	val sourceName = id.asSingleFqName().asString()
	val needsIdentity = if (sourceName == bindingName) id.isNestedClass else imported
	if (!needsIdentity) return null
	val path = id.relativeClassName.pathSegments().map { it.asString() }
	return TypeNode.SourceClassifier(id.packageFqName.asString(), path.dropLast(1), path.last())
}

/** birType of a type-argument at index [i], or null if absent/non-projection. */
private fun BirEmitter.argType(t: IrType, i: Int): TypeNode? =
	(t as? IrSimpleType)?.arguments?.getOrNull(i)?.let { argument ->
		(argument as? IrTypeProjection)?.let(::birTypeProjection)
	}

/** Render a generic argument under a spliced default's existential view. A captured owner slot is `star` here while
 * the same slot used as a value/parameter type remains its upper-bound erasure. */
internal fun BirEmitter.birTypeArgument(type: IrType): TypeNode {
	defaultTypeArgumentDepth++
	try { return birType(type) } finally { defaultTypeArgumentDepth-- }
}

/**
 * A type parameter -> a POSITIONAL, scope-tagged `tv` (spec §1). scope="method" (CLR `!!i`) when declared on
 * a function/constructor (i = its index in the method's own type params); scope="type" (CLR `!i`) when declared
 * on a class (i = the FLATTENED index over the enclosing-type nesting chain — enclosing params prepended, matching
 * the `enclArgs + ownArgs` construction order everywhere else). bir2cir/ilemit derive the CLR generic parameter.
 */
internal fun BirEmitter.tvOf(param: IrTypeParameter): TypeNode.Tv {
	val decl = param.parent
	return if (decl is IrClass) TypeNode.Tv("type", innerEnclosingTypeParams(decl).size + param.index)
	else TypeNode.Tv("method", param.index)
}

internal fun IrTypeParameter.declaringSlot() = parent to index

internal fun BirEmitter.currentTypeParameter(param: IrTypeParameter): TypeNode =
	typeArgSubst[param] ?: liftedTypeArgSubst[param.declaringSlot()] ?: tvOf(param)

private tailrec fun definitelyNotNullUse(type: TypeNode): TypeNode = when (type) {
	is TypeNode.Nullable -> definitelyNotNullUse(type.of)
	is TypeNode.Oblivious -> definitelyNotNullUse(type.of)
	is TypeNode.Tv -> type.copy(definitelyNotNull = true)
	else -> type
}

/** True if a structured type contains a type variable (`tv`) anywhere — replaces the `.contains("gp:")` scan.
 *  A non-generic synthetic (`dotkt_KProperty`) can't bake a `tv`, so this gates the fall-through. */
internal fun BirEmitter.hasTv(t: TypeNode): Boolean = when (t) {
	is TypeNode.Tv -> true
	TypeNode.Star -> false   // metadata/frontend-only; a defensive value cannot contain a type variable
	is TypeNode.Projection -> hasTv(t.of)
	is TypeNode.Fqn -> t.args?.any { hasTv(it) } == true
	is TypeNode.Fn -> hasTv(t.ret) || t.params.any { hasTv(it) } || (t.recv?.let { hasTv(it) } == true)
	is TypeNode.Nullable -> hasTv(t.of)
	is TypeNode.Oblivious -> hasTv(t.of)   // a flexible/platform `T!` (#8) — recurse into its inner like Nullable
	is TypeNode.Array -> hasTv(t.elem)
	is TypeNode.ByRef -> hasTv(t.of)
}

/** True if [t] is or contains a `tv` (an unresolved type variable). Used by the lifted-anon capture scan to
 *  decide whether an inline-substituted param resolves to an ENCLOSING generic param (must be captured) vs a
 *  concrete type (resolves fine). */
internal fun BirEmitter.containsTv(t: TypeNode): Boolean = when (t) {
	is TypeNode.Tv -> true
	TypeNode.Star -> false   // metadata/frontend-only; a defensive value cannot contain a type variable
	is TypeNode.Projection -> containsTv(t.of)
	is TypeNode.Fqn -> t.args?.any { containsTv(it) } == true
	is TypeNode.Fn -> containsTv(t.ret) || t.params.any { containsTv(it) } || (t.recv?.let { containsTv(it) } == true)
	is TypeNode.Nullable -> containsTv(t.of)
	is TypeNode.Oblivious -> containsTv(t.of)   // a flexible/platform `T!` (#8) — recurse into its inner like Nullable
	is TypeNode.Array -> containsTv(t.elem)
	is TypeNode.ByRef -> containsTv(t.of)
}

// The erased / star-projection / Any? fallback type identity. kotc emits the pure Kotlin FQN `kotlin.Any`;
// bir2cir/ilemit resolve it to System.Object. (Replaces the old bare-string `object` shorthand.)
internal val BirEmitter.OBJ: TypeNode get() = TypeNode.Fqn("kotlin.Any")

/** A type-argument's identity. `birType` now UNIFORMLY wraps any nullable core (incl. a nullable type-PARAMETER
 *  `Iterable<T?>` inner `T?`) as `{t:nullable,of:...}`, so this is just `birType`; kept as a named seam for the
 *  call sites that document the "preserve nullable type-arg" intent. bir2cir erases the marked arg. */
internal fun BirEmitter.argElemNullable(at: IrType): TypeNode = birType(at)

internal fun BirEmitter.constant(c: IrConst): kotc.bir.BirConstant =
	kotc.bir.BirConstant(birType(c.type), kotc.bir.BirLiteral.fromValue(c.value)).also { editOrigins?.recordConstant(c, it) }

/** Unsigned-array vocabulary denotes the selected Kotlin built-in only.
 *  Actualized source symbols can differ from the built-in symbol's expect view. */
private fun BirEmitter.selectsUnsignedArray(symbol: org.jetbrains.kotlin.ir.symbols.IrClassifierSymbol?): Boolean =
	symbol is org.jetbrains.kotlin.ir.symbols.IrClassSymbol &&
		(irBuiltIns?.unsignedTypesToUnsignedArrays?.values?.any { it === symbol } == true ||
			stdlibBuiltInRoles?.unsignedArrays?.any { it === symbol } == true)

/** True if `t` is an array kotc emits array initialization, length or iteration intrinsics for. */
internal fun BirEmitter.isArrayType(t: IrType): Boolean =
	t.isBoxedArray || t.isPrimitiveArray() || selectsUnsignedArray(t.classifierOrNull)

/** A value-type primitive OR an unsigned inline-class primitive (`kotlin.UInt`/…) — the set whose operators
 *  lower to raw CIL / whose receiver+args need value coercion. Read from the IR, not a FQN table. */
internal fun IrType.isPrimitiveOrUnsigned(): Boolean = makeNotNull().let { it.isPrimitiveType() || it.isUnsignedType() }

/** The element type of a REFERENCE `Array<T>`. NOT called for a signed OR unsigned specialized primitive array —
 *  bir2cir DERIVES that element off the faithful `kotlin.IntArray`/`kotlin.UByteArray`/… identity. */
internal fun BirEmitter.arrayElemType(t: IrType): TypeNode {
	val fq = t.classFqName?.asString()
	if (fq == "kotlin.Array")
		return (t as? IrSimpleType)?.arguments?.firstOrNull()?.let(::birTypeProjection) ?: OBJ
	return OBJ
}

/** A source `vararg E` has the physical declaration shape `E[]`; fir2ir exposes its read-only body view as
 * `Array<out E>`, but that compiler-added projection is not an authored array-projection ABI. The `vararg` modifier
 * is the faithful source fact and lets dll2klib restore the Kotlin declaration. */
internal fun BirEmitter.birValueParameterType(parameter: IrValueParameter): TypeNode =
	parameter.varargElementType?.takeIf { parameter.type.isBoxedArray }
		?.let { TypeNode.Array(birType(it)) } ?: birType(parameter.type)

/** Preserve a use-site `in`/`out` projection in semantic BIR. Declaration-site variance stays on the classifier's
 * type-parameter descriptor; bir2cir consumes this occurrence when selecting a reifiable CLR representation. */
internal fun BirEmitter.birTypeProjection(argument: org.jetbrains.kotlin.ir.types.IrTypeArgument): TypeNode {
	val projection = argument as? IrTypeProjection ?: return TypeNode.Star
	// Corresponding-supertype lookup captures projected arguments. A capture is not a classifier: retain the
	// source projection that introduced it rather than trying to name it or replacing it with its upper bound.
	val captured = projection.type as? org.jetbrains.kotlin.ir.types.impl.IrCapturedType
	if (captured != null) return birTypeProjection(captured.constructor.argument)
	return projectTypeArgument(projection.variance, birTypeArgument(projection.type))
}

private fun projectTypeArgument(variance: org.jetbrains.kotlin.types.Variance, type: TypeNode): TypeNode =
	when (variance) {
		org.jetbrains.kotlin.types.Variance.IN_VARIANCE -> TypeNode.Projection("in", type)
		org.jetbrains.kotlin.types.Variance.OUT_VARIANCE -> TypeNode.Projection("out", type)
		org.jetbrains.kotlin.types.Variance.INVARIANT -> type
	}

/** Kotlin nullable VALUE type (`Int?`/`Double?`… AND the unsigned inline-classes `UInt?`/`UByte?`/…) -> the value
 *  element identity (`kotlin.Int`, `kotlin.UInt`…), else null. Unsigned is a value type on the CLR (`Nullable<uint>`),
 *  so a `UInt?` needs the SAME HasValue/Value unwrap as a signed `Int?` — a bare pass-through leaves a `Nullable<uint>`
 *  STRUCT where the use site wants the bare value (#118). bir2cir lowers the `kotlin.UInt` elem to `System.UInt32`
 *  exactly as it does `kotlin.Int` -> `System.Int32` (#76 native-unsigned). */
internal fun BirEmitter.nullableElem(t: IrType): TypeNode? =
	// EXCLUDE a flexible-marked primitive (`Int!`, a `[MaybeNull]` platform value): birType emits it as `{t:oblivious}`
	// which bir2cir lowers to a BARE `int32` — there is no `Nullable<T>` STRUCT to unwrap, so emitting a `.get_Value`
	// read over it would be invalid IL (#8). Only a GENUINE `Int?` (`Nullable<int32>`) needs the HasValue/Value unwrap.
	if (t.isMarkedNullable() && !t.hasFlexibleNullability() && t.isPrimitiveOrUnsigned()) t.classFqName?.asString()?.let { TypeNode.Fqn(it) } else null

/** True if [t] is a platform/flexible type `T!` — its IR carries the `@kotlin.internal.ir.FlexibleNullability` marker
 *  that Fir2Ir attaches (only when a non-null specialAnnotationsProvider is installed — see ClrCliPipeline). It
 *  distinguishes an oblivious `T!` (a `[MaybeNull]`/platform nullable) from a GENUINE user `T?`: the former lowers to a
 *  bare value / NRT-oblivious reference (#8), the latter to `Nullable<T>` / a `?`-marked reference. Reads the type-node
 *  annotations the same way the ExtensionFunctionType check above does. */
internal fun IrType.hasFlexibleNullability(): Boolean =
	(this as? IrSimpleType)?.annotations?.any { it.type.classFqName?.asString() == "kotlin.internal.ir.FlexibleNullability" } == true

/** A raw external generic (`G<*>` in Kotlin) is represented by Fir2Ir as the lower-bound construction plus this
 *  synthetic annotation. The ordinary type arguments are therefore not semantic arguments and must never be emitted
 *  as `G<Any>`; callers that project a constructed classifier treat every slot as [TypeNode.Star]. */
internal fun IrType.hasRawType(): Boolean =
	(this as? IrSimpleType)?.annotations?.any { it.type.classFqName?.asString() == "kotlin.internal.ir.RawType" } == true

/** A value-type-nullable source (`Int?` = `Nullable<T>` on the CLR) narrowed/cast to its NON-null value
 *  (`Int`) must read `Nullable<T>.get_Value` — a bare load / `unbox.any` over a `Nullable<T>` STRUCT reads
 *  garbage or emits invalid IL (the C1 smart-cast miscompile). Given the SOURCE and required non-null USE/target
 *  type, returns the element to wrap in a `nullableValue` unwrap, else null. */
internal fun BirEmitter.nullableValueUnwrapElem(srcType: IrType, useType: IrType): TypeNode? {
	val elem = nullableElem(srcType) ?: return null          // source is Int?/Long?/Double?/UInt?…
	// Target still nullable -> no unwrap. EXCEPT a flexible/platform `Int!` target (a `[MaybeNull]` value setter slot,
	// #8): it lowers to a BARE `int32`, so a genuine `Int?` source assigned into it MUST be `.Value`-unwrapped exactly
	// like a bare-`Int` target — a raw `Nullable<Int32>` into a bare `int32` slot is InvalidProgram.
	if (useType.isMarkedNullable() && !useType.hasFlexibleNullability()) return null
	val tgt = useType.classFqName?.asString()?.takeIf { useType.isPrimitiveOrUnsigned() } ?: return null
	return if (elem is TypeNode.Fqn && tgt == elem.name) elem else null
}

/** Emit `node` coerced into a slot of the EXPECTED type: unwrap a value-type-nullable (`Int?`) to its
 *  non-null value (`Int`) when the slot demands the bare value — the CLR twin of the JVM backend's implicit
 *  `Integer.intValue()` coercion at an assignment / argument / return, which has NO IR cast node. */
internal fun BirEmitter.coerceValue(node: IrExpression, expected: IrType): kotc.bir.BirExpression =
	if (isPreUnwrappedRead(node)) expr(node)
	else nullableValueUnwrapElem(node.type, expected)?.let { elem -> kotc.bir.BirNullableValue(elem = elem, e = expr(node)) } ?: expr(node)

/** True if reading `o` already yields the bare non-null VALUE of a value-type-nullable — an IrGetValue whose
 *  `valSubst` substitution was pre-unwrapped to `Nullable<T>.Value` (a `SAFE_CALL` receiver). The unwrap helpers
 *  must then NOT wrap again, or the `.Value` is read twice (`n?.plus(1)` -> 1 instead of 8). */
internal fun BirEmitter.isPreUnwrappedRead(o: IrExpression): Boolean =
	o is IrGetValue && o.symbol.owner in valSubstUnwrapped

/** BIR visibility is the Kotlin declaration fact. PublishedApi remains a separate annotation; bir2cir owns
 *  the physical accessibility required by cross-module inline bodies. */
internal fun BirEmitter.visOf(d: IrDeclarationWithVisibility): String = sourceVisOf(d)

/** Kotlin source visibility without applying a CLR accessibility representation. */
internal fun BirEmitter.sourceVisOf(d: IrDeclarationWithVisibility): String = when (d.visibility.delegate) {
	Visibilities.Private, Visibilities.PrivateToThis -> "private"
	Visibilities.Internal -> "internal"
	Visibilities.Protected -> "protected"
	else -> "public"
}

/**
 * Owner-type spec for a member access / `new`: `Box[int]` when the receiver is a CONCRETE construction of a
 * user generic, else the bare `Box`. Inside the generic type's own methods the receiver is `Box<T>` (args are
 * the type's own parameters) -> bare name, so members resolve against the open FieldBuilder/MethodBuilder
 * directly (the correct `!0`-typed reference), not a self-instantiation.
 */
/** Append the selected enclosing arguments in declaration order at every lifted class use. */
internal fun BirEmitter.liftedCaptureArgs(klass: IrClass, application: IrType? = null): List<TypeNode> {
	val parameters = liftedTypeParameters(klass)
	if (parameters.isEmpty()) return emptyList()
	// IR can carry a selected enclosing application even on a classifier
	// with no declared parameters. Its order is not the order of the lift.
	val actuals = (application as? IrSimpleType)?.arguments.orEmpty()
	val formals = if (actuals.isEmpty()) emptyList() else klass.defaultType.arguments
	return parameters.map { parameter ->
		val index = formals.indexOfFirst { (it as? IrTypeProjection)?.type?.classifierOrNull == parameter.symbol }
		actuals.getOrNull(index)?.let(::birTypeProjection) ?: implicitTypeArgument(parameter)
	}
}

internal fun BirEmitter.implicitTypeArgument(parameter: IrTypeParameter): TypeNode =
	withDefaultTypeFrame(defaultTypeFrame.implicitArguments ?: defaultTypeFrame) { birTypeArgument(parameter.symbol.defaultType) }

internal fun BirEmitter.ownerSpec(klass: IrClass?, recvType: IrType?): TypeNode {
	klass ?: return TypeNode.Fqn("?")
	// A lifted generic-capturing local/object class: its captured enclosing params come LAST (the flattened order).
	fun projectedArgs(type: IrType?): List<TypeNode>? {
		val simple = type as? IrSimpleType ?: return null
		if (simple.hasRawType()) return simple.arguments.map { TypeNode.Star }
		// A boxed Array's use-site projection belongs to its value shape (`birType` emits `array(projection(...))`).
		// `ownerSpec` names only the selected Array declaration for member binding; repeating the projection here
		// would make the ordinary generic existential pass synthesize a nominal `Array$star` owner even though CLR
		// arrays are already handled by the dedicated array lowering.
		if (type.isBoxedArray) return simple.arguments.map { argument ->
			(argument as? IrTypeProjection)?.type?.let(::birTypeArgument) ?: TypeNode.Star
		}
		return simple.arguments.map(::birTypeProjection)
	}
	// Kotlin's constructed type for an inner classifier carries [own..., outer...]. Preserve it verbatim in BIR;
	// inventing enclosing `tv`s below is only the open/current-owner fallback. bir2cir owns physical reordering.
	// A selected base/interface declaration uses its corresponding Kotlin supertype arguments, not the
	// receiver classifier's argument list (Derived<A,B> : Base<B> must name Base<B>, never Base<A,B>).
	val selectedRecvType = recvType?.takeIf { it.classifierOrNull?.owner === klass }
		?: recvType?.let { correspondingSupertypeInstantiation(it, klass, allowCapturedArguments = true) }
	val recvArgs = projectedArgs(selectedRecvType)
	val liftedCaps = liftedCaptureArgs(klass, selectedRecvType)
	if (klass.isInner) {
		val all = innerTypeArguments(klass, recvArgs.orEmpty()) + liftedCaps
		return classifierApplication(klass, all.takeIf { it.isNotEmpty() })
	}
	if (klass.typeParameters.isEmpty()) {
		val head = liftedCaps
		return classifierApplication(klass, head.takeIf { it.isNotEmpty() })
	}
	// A type-parameter argument keeps its `tv` form (resolvable in the enclosing generic context), NOT the open type.
	// A `Unit` TYPE-ARG stays the real Unit identity; a STAR projection stays `star` for bir2cir.
	val args = recvArgs ?: klass.typeParameters.map { tvOf(it) }
	val all = if (liftedCaps.isEmpty()) args else args.take(klass.typeParameters.size) + liftedCaps
	return classifierApplication(klass, all.takeIf { it.isNotEmpty() })
}

/** The CLR owner projected by dll2klib onto a reference declaration. */
internal fun BirEmitter.clrName(decl: org.jetbrains.kotlin.ir.declarations.IrAnnotationContainer): String? {
	return clrExternalOwner(decl)
}

private fun BirEmitter.clrExternalAnnotation(
	decl: org.jetbrains.kotlin.ir.declarations.IrAnnotationContainer
): IrConstructorCall? {
	val host = (decl as? IrSimpleFunction)?.correspondingPropertySymbol?.owner ?: decl
	fun binding(container: org.jetbrains.kotlin.ir.declarations.IrAnnotationContainer) = container.annotations.firstOrNull {
		it.type.classFqName?.asString() == "kotlin.clr.ClrExternal"
	}
	return (binding(decl) ?: host.takeUnless { it === decl }?.let(::binding))?.takeUnless {
		val callable = (decl as? IrFunction) ?: (decl as? IrProperty)?.getter
		callable != null && ownsSourceCallable(callable)
	}
}

private fun BirEmitter.clrExternalArguments(
	decl: org.jetbrains.kotlin.ir.declarations.IrAnnotationContainer
): List<org.jetbrains.kotlin.ir.expressions.IrExpression>? = clrExternalAnnotation(decl)?.let { regularArgs(it) }

internal fun BirEmitter.nativeDeclarationKey(declaration: org.jetbrains.kotlin.ir.declarations.IrAnnotationContainer, field: String): String? {
	val annotation = clrExternalAnnotation(declaration) ?: return null
	val index = annotation.symbol.owner.parameters.indexOfFirst { isValueParameter(it) && it.name.asString() == field }
	return ((annotation.arguments.getOrNull(index) as? IrConst)?.value as? String)?.takeIf { it.isNotEmpty() }
}

internal fun BirEmitter.nativeConstructorKey(ctor: IrFunction) = nativeDeclarationKey(ctor, "constructorKey")

internal fun BirEmitter.hasFinalClassImplementation(declaration: IrSimpleFunction): Boolean {
	val annotation = clrExternalAnnotation(declaration) ?: return false
	val index = annotation.symbol.owner.parameters.indexOfFirst { isValueParameter(it) && it.name.asString() == "finalClassImplementation" }
	return (annotation.arguments.getOrNull(index) as? IrConst)?.value == true
}

internal fun BirEmitter.selectedClrEvent(property: IrProperty): Pair<IrProperty, kotc.bir.BirNativeEventBinding>? {
	fun binding(declaration: IrProperty): kotc.bir.BirNativeEventBinding? {
		val annotation = declaration.annotations.firstOrNull {
			it.type.classFqName?.asString() == "kotlin.clr.ClrEventDeclaration"
		} ?: return null
		fun argument(name: String): String? {
			val index = annotation.symbol.owner.parameters.indexOfFirst { isValueParameter(it) && it.name.asString() == name }
			return ((annotation.arguments.getOrNull(index) as? IrConst)?.value as? String)?.takeIf { it.isNotEmpty() }
		}
		return kotc.bir.BirNativeEventBinding(requireNotNull(argument("addKey")), requireNotNull(argument("removeKey")),
			raiseKey = argument("raiseKey"), declaringOwner = argument("declaringOwner"))
	}
	fun localEvent(declaration: IrProperty) = clrEventDelegateCall(declaration) != null ||
		declaration.origin == org.jetbrains.kotlin.ir.declarations.IrDeclarationOrigin.DELEGATED_MEMBER
	val original = property.takeIf { it.isFakeOverride }?.getter?.resolveFakeOverride()?.correspondingPropertySymbol?.owner
	// A source declaration or forwarding shell owns new local accessors even
	// when FIR copies annotations from the event that it implements.
	if (localEvent(property) || original?.let(::localEvent) == true) return null
	val projected = binding(property)
	if (projected != null) {
		// FIR can copy the event carrier onto a narrower inherited property.
		// Follow only override edges carrying that identical selection: the
		// declaration that supplied the carrier owns its generic frame.
		val origins = HashMap<IrProperty, IrProperty>()
		fun origin(view: IrProperty): IrProperty = origins.getOrPut(view) {
			val parents = view.overriddenSymbols.map { it.owner } +
				view.getter?.overriddenSymbols.orEmpty().mapNotNull { it.owner.correspondingPropertySymbol?.owner }
			val inherited = parents.distinctBy { it.symbol }.filter { binding(it) == projected }
				.map(::origin).distinctBy { it.symbol }
			check(inherited.size <= 1) { "Event selection for '${property.name}' has multiple declaring frames" }
			inherited.singleOrNull() ?: view
		}
		return origin(property) to projected
	}
	return original?.takeUnless { it === property }?.let { selectedClrEvent(it) }
}

internal fun BirEmitter.importedTypeHead(klass: IrClass): TypeNode.Fqn? =
	clrName(klass)?.let { TypeNode.Fqn(it, classifier = sourceClassifier(klass, it, imported = true),
		assembly = nativeDeclarationKey(klass, "declaringAssembly"),
		kotlinAssembly = nativeDeclarationKey(klass, "kotlinAssembly")) }

internal fun BirEmitter.companionValueType(owner: IrClass, companion: IrClass): kotc.bir.BirCompanionValue {
	// A companion value is singleton storage: its owner keeps the declaring scope even for compiler vocabulary.
	val parent = objectStorageOwner(owner)
	val selected = importedTypeHead(companion)?.takeIf { it.assembly != null || it.kotlinAssembly != null } ?: parent
	// The semantic companion name requests the representation association.
	// The selected class (or its own containing declaration) supplies the
	// reference scope; it is not inferred from that name.
	val semantic = TypeNode.Fqn(typeName(companion),
		assembly = selected.assembly, kotlinAssembly = selected.kotlinAssembly)
	return kotc.bir.BirCompanionValue(parent, semantic, companion.name.asString())
}

/** Exact projected declaration facts. No CLR lookup or frame substitution belongs in kotc. */
internal fun BirEmitter.clrExternalMember(
	decl: org.jetbrains.kotlin.ir.declarations.IrAnnotationContainer
): kotc.bir.BirExternalMemberBinding? {
	val annotation = clrExternalAnnotation(decl) ?: return null
	fun constant(name: String): Any? {
		val index = annotation.symbol.owner.parameters.indexOfFirst { isValueParameter(it) && it.name.asString() == name }
		return (annotation.arguments.getOrNull(index) as? IrConst)?.value
	}
	fun argument(name: String) = constant(name) as? String
	// Optional annotation arguments retain their constructor positions even
	// when an earlier one was not supplied; compacting them would change the target.
	val owner = argument("memberOwner") ?: return null
	val member = argument("memberName") ?: return null
	return if (owner.isEmpty() && member.isEmpty()) null else kotc.bir.BirExternalMemberBinding(
		owner, member, argument("pairedMethodKey")?.takeIf { it.isNotEmpty() },
		(constant("readonlyOperands") as? Int)?.takeIf { it != 0 },
		(constant("conversionTarget") as? Boolean)?.takeIf { it },
		argument("iteratorProtocol")?.takeIf { it.isNotEmpty() })
}

/** Select one declaration for identity, native witness, projection and open signature.
 * A substituted view may borrow the original's type frame only when every fact it
 * already carries agrees. A view that owns a Kotlin obligation is itself the target. */
internal fun BirEmitter.callableDeclaration(view: IrSimpleFunction): IrSimpleFunction {
	if (!view.isFakeOverride) return view
	// A projected enumeration protocol has no callable Kotlin body. A copied
	// projection on an abstract fake override still belongs to its applied
	// ancestor, not to the receiver's own abstract declaration frame.
	clrExternalMember(view)?.iteratorProtocol?.let { protocol ->
		view.collectRealOverrides().singleOrNull { clrExternalMember(it)?.iteratorProtocol == protocol }
			?.let { return it }
	}
	// resolveFakeOverride finds implementations. An abstract interface slot
	// has no implementation, but its unique native declaration still owns
	// the signature and the constructed interface on a lifted reference.
	val original = view.resolveFakeOverride()
		?: view.inheritedAbstractTarget()?.takeIf { nativeDeclarationKey(it, "methodKey") != null }
		?: return view
	val identity = declarationIdForPhysicalAllocation(view)
	if (identity != null && identity != declarationIdForPhysicalAllocation(original)) return view
	val key = nativeDeclarationKey(view, "methodKey")
	if (key != null && key != nativeDeclarationKey(original, "methodKey")) return view
	val projection = clrExternalMember(view)
	return if (projection == null || projection == clrExternalMember(original)) original else view
}

/** The selected Kotlin declaration's constructed frame, not its fake override's receiver frame. */
internal fun BirEmitter.externalMemberDeclarationOwner(declaration: IrSimpleFunction, receiver: IrType): TypeNode {
	val owner = declaration.parent as? IrClass ?: error("Selected external member has no declaration class")
	return selectedMemberOwner(owner, receiver)
}

/** A member belongs to a constructed classifier, not to the nullable type of the receiver expression. */
internal fun BirEmitter.selectedMemberOwner(owner: IrClass, receiver: IrType,
	paths: List<kotc.frontend.SelectedCallDeclarations.SelectedOwner> = emptyList()): TypeNode =
	birType(selectedMemberOwnerType(owner, receiver, paths))

/** The selected Kotlin owner application, before projecting it into BIR. */
internal fun BirEmitter.selectedMemberOwnerType(owner: IrClass, receiver: IrType,
	paths: List<kotc.frontend.SelectedCallDeclarations.SelectedOwner> = emptyList()): IrType {
	fun application(type: IrType, classifier: IrClass): IrType =
		correspondingSupertypeInstantiation(type, classifier, allowCapturedArguments = true, skipAmbiguous = true)
			?: error("Selected member declaration has no unique owner application for its receiver")
	if (paths.isEmpty()) return application(receiver, owner).makeNotNull()
	val sharedReceiver = if (paths.size > 1 && receiver is IrSimpleType)
		irBuiltIns?.let { org.jetbrains.kotlin.ir.types.IrTypeSystemContextImpl(it)
			.captureFromArguments(receiver, org.jetbrains.kotlin.types.model.CaptureStatus.FOR_SUBTYPING) } ?: receiver
	else receiver
	// A diamond can reach one declaration through different intermediate frames.
	// Only the applications closed over this receiver must agree.
	fun close(path: kotc.frontend.SelectedCallDeclarations.SelectedOwner): IrType {
		val frame = path.frame ?: return path.type
		val parameters = frame.typeParameters + innerSemanticEnclosingTypeParams(frame)
		if (parameters.isEmpty()) return path.type
		val arguments = (application(sharedReceiver, frame) as IrSimpleType).arguments
		check(arguments.size == parameters.size) { "Selected member receiver and owner frame disagree" }
		return org.jetbrains.kotlin.ir.types.IrTypeSubstitutor(parameters.map { it.symbol }, arguments, true)
			.substitute(path.type)
	}
	return paths.map { application(close(it), owner).makeNotNull() }.distinct().singleOrNull()
		?: error("Selected declaration on '${owner.name}' has different applications for its receiver")
}

/** The Kotlin-facing declaration owner written by dll2klib. This fact is kept distinct from the exact TypeDef name;
 *  an arity clash can rename a projected classifier (`Outer<T>` -> `Outer1`) without changing CLR metadata. */
internal fun BirEmitter.clrExternalSemanticOwner(
	decl: org.jetbrains.kotlin.ir.declarations.IrAnnotationContainer
): String? = (clrExternalArguments(decl)?.getOrNull(0) as? IrConst)?.value as? String

/** The exact CLR metadata owner written by dll2klib. Argument 1 retains every nested TypeDef segment's own `N suffix
 *  and is the current-format BIR transport identity. */
internal fun BirEmitter.clrExternalOwner(
	decl: org.jetbrains.kotlin.ir.declarations.IrAnnotationContainer
): String? = (clrExternalArguments(decl)?.getOrNull(1) as? IrConst)?.value as? String

internal fun BirEmitter.clrExternalOwnerType(
	decl: org.jetbrains.kotlin.ir.declarations.IrAnnotationContainer
): TypeNode.Fqn? = clrExternalOwner(decl)?.let {
	TypeNode.Fqn(it, assembly = nativeDeclarationKey(decl, "declaringAssembly"),
		kotlinAssembly = nativeDeclarationKey(decl, "kotlinAssembly"))
}

/** Boolean ORIGIN-GATE: is `decl` an external .NET/CLR type (vs a pure-Kotlin/stdlib type)? The truthiness
 *  half of [clrName] — call sites that only test "is this a .NET owner?" (routing a ctor to a plain `new`, a field to a
 *  plain `field`, excluding a .NET owner from a user-class path) use THIS; only sites that EMIT the .NET FQN identity
 *  keep [clrName] for its returned string. */
internal fun BirEmitter.isExternalNetType(decl: org.jetbrains.kotlin.ir.declarations.IrAnnotationContainer): Boolean =
	clrExternalSemanticOwner(decl) != null && clrExternalOwner(decl) != null

internal fun BirEmitter.str(s: String): String {
	val escaped = buildString(s.length + 2) {
		for (ch in s) {
			when (ch) {
				'\\' -> append("\\\\")
				'"' -> append("\\\"")
				'\n' -> append("\\n")
				'\r' -> append("\\r")
				'\t' -> append("\\t")
				'\b' -> append("\\b")
				'\u000C' -> append("\\f")
				else -> {
					if (ch.code < 0x20) {
						append("\\u")
						append(ch.code.toString(16).padStart(4, '0'))
					} else {
						append(ch)
					}
				}
			}
		}
	}
	return "\"$escaped\""
}
