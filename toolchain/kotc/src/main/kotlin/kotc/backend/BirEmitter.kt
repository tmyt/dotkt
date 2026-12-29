package kotc.backend

import kotc.bir.BirArrayGet
import kotc.bir.BirArraySet
import kotc.bir.BirCast
import kotc.bir.TypeNode
import kotc.bir.BirExpression
import kotc.bir.BirPrimitiveOperation
import kotc.bir.BirNew
import kotc.bir.BirField
import kotc.bir.BirFieldDeclaration
import kotc.bir.BirConstant
import kotc.bir.BirLiteral
import kotc.bir.BirSourcePoint
import kotc.bir.BirSourceSpan
import org.jetbrains.kotlin.backend.common.collectTailRecursionCalls
import org.jetbrains.kotlin.descriptors.ClassKind
import org.jetbrains.kotlin.descriptors.Modality
import org.jetbrains.kotlin.descriptors.Visibilities
import org.jetbrains.kotlin.ir.declarations.IrDeclarationWithVisibility
import org.jetbrains.kotlin.ir.declarations.IrDeclarationWithName
import org.jetbrains.kotlin.ir.declarations.IrDeclaration
import org.jetbrains.kotlin.ir.declarations.IrDeclarationOrigin
import org.jetbrains.kotlin.ir.declarations.IrFunction
import org.jetbrains.kotlin.ir.declarations.IrAnonymousInitializer
import org.jetbrains.kotlin.ir.declarations.IrClass
import org.jetbrains.kotlin.ir.declarations.IrConstructor
import org.jetbrains.kotlin.ir.declarations.IrFile
import org.jetbrains.kotlin.ir.declarations.IrPackageFragment
import org.jetbrains.kotlin.ir.declarations.IrField
import org.jetbrains.kotlin.ir.declarations.IrModuleFragment
import org.jetbrains.kotlin.ir.declarations.IrParameterKind
import org.jetbrains.kotlin.ir.declarations.IrProperty
import org.jetbrains.kotlin.ir.declarations.IrSimpleFunction
import org.jetbrains.kotlin.ir.declarations.IrVariable
import org.jetbrains.kotlin.ir.expressions.IrBlock
import org.jetbrains.kotlin.ir.expressions.IrBlockBody
import org.jetbrains.kotlin.ir.expressions.IrCall
import org.jetbrains.kotlin.ir.expressions.IrConst
import org.jetbrains.kotlin.ir.expressions.IrConstructorCall
import org.jetbrains.kotlin.ir.expressions.IrDelegatingConstructorCall
import org.jetbrains.kotlin.ir.expressions.IrClassReference
import org.jetbrains.kotlin.ir.expressions.IrEnumConstructorCall
import org.jetbrains.kotlin.ir.expressions.IrExpressionBody
import org.jetbrains.kotlin.ir.expressions.IrExpression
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
import org.jetbrains.kotlin.ir.expressions.IrPropertyReference
import org.jetbrains.kotlin.ir.expressions.IrFunctionExpression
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
import org.jetbrains.kotlin.ir.expressions.IrWhileLoop
import org.jetbrains.kotlin.ir.expressions.IrBreak
import org.jetbrains.kotlin.ir.expressions.IrContinue
import org.jetbrains.kotlin.ir.expressions.IrStatementOrigin
import org.jetbrains.kotlin.ir.util.classId
import org.jetbrains.kotlin.ir.util.fqNameWhenAvailable
import org.jetbrains.kotlin.ir.util.getPackageFragment
import org.jetbrains.kotlin.ir.util.isAnonymousObject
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
import org.jetbrains.kotlin.ir.util.defaultType
import org.jetbrains.kotlin.ir.types.makeNotNull
import org.jetbrains.kotlin.ir.util.fqNameWhenAvailable
import org.jetbrains.kotlin.ir.IrFileEntry
import org.jetbrains.kotlin.cli.common.messages.MessageCollector
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageLocation
import org.jetbrains.kotlin.ir.IrBuiltIns
import org.jetbrains.kotlin.name.ClassId
import java.io.File
import java.security.MessageDigest

/**
 * D1.1 — Backend IR (BIR) emitter.
 *
 * Serializes a file to a compact JSON (BIR) that the `tools/ilemit` tool consumes to emit CIL directly.
 * This IR walk renders a structured AST as JSON; stack lowering is deferred to ilemit.
 *
 * Scope (M0): top-level functions; const/local/binop/unop/call/concat/ternary; var/set/return/
 * while/if. Classes & interop are later milestones (D1.4+).
 */
@OptIn(UnsafeDuringIrConstructionAPI::class)
// [irBuiltIns] is the module's IrBuiltIns (from Fir2IrActualizedResult) — needed by the type system to compute an
// inherited member inline fn's owning-class instantiation for F2A (correspondingSupertypeInstantiation). Nullable
// so a bare `BirEmitter()` still constructs; the F2A supertype path no-ops (falls back to the status-quo omit) when null.
private val CLR_COMPILE_TIME_INTRINSIC_FUNCTIONS = setOf(
	"kotlin.clr.byref",
	"kotlin.clr.expr",
)

internal val CLR_COMPILE_TIME_INTRINSIC_CLASSES = setOf(
	"kotlin.clr.ClrRef",
	"kotlin.clr.ClrPointer",
	"kotlin.clr.ClrFunctionPointer",
	"kotlin.clr.StackBuffer",
	"kotlin.clr.Span",
) + setOf("Managed", "Cdecl", "Stdcall", "Thiscall", "Fastcall", "Unmanaged", "Required", "Optional", "Value")
	.map { "kotlin.clr.signature.$it" } + (1..32).map { "kotlin.clr.signature.Array$it" }

private val primitiveOperations = setOf(
	"plus", "minus", "times", "div", "rem", "and", "or", "xor", "shl", "shr", "ushr",
	"unaryMinus", "unaryPlus", "not", "inv", "inc", "dec", "rangeTo", "rangeUntil", "compareTo",
)

class BirEmitter(internal val messageCollector: MessageCollector? = null, internal val irBuiltIns: IrBuiltIns? = null,
	private val sourceFragments: Set<IrPackageFragment> = emptySet(),
	private val declarationModule: String? = null, private val compilerStdlibSource: Boolean = false) {

	internal var stdlibBuiltInRoles: StdlibBuiltInRoles? = null

	private val arrayOwners by lazy { irBuiltIns?.arrays.orEmpty().toSet() }

	internal inner class ArrayOperator(private val owner: IrClass, private val write: Boolean) {
		fun project(receiverType: IrType, receiver: BirExpression, args: List<BirExpression>,
			paths: List<kotc.frontend.SelectedCallDeclarations.SelectedOwner>): BirExpression {
			// A type-variable receiver can select an array member through its bound. Retain the selected
			// Kotlin receiver application on the operand; the array node itself has no member signature.
			val array = if (receiverType.classifierOrNull == owner.symbol) receiver
				else BirCast(selectedMemberOwner(owner, receiverType, paths), receiver)
			return if (write) BirArraySet(array, args[0], args[1]) else BirArrayGet(array, args.single())
		}
	}

	// Classify the declaration already selected by FIR/IR, not the receiver's type.
	// The IR built-in owner identities include the generic, primitive and unsigned arrays.
	internal fun selectedArrayOperator(fn: IrSimpleFunction): ArrayOperator? {
		if (!fn.isOperator || fn.isFakeOverride) return null
		val owner = fn.parent as? IrClass ?: return null
		if (owner.symbol !in arrayOwners) return null
		val params = fn.parameters
		if (params.firstOrNull()?.kind != IrParameterKind.DispatchReceiver ||
			params.getOrNull(1)?.type?.classifierOrNull != irBuiltIns?.intClass ||
			params.drop(1).any { it.kind != IrParameterKind.Regular }) return null
		return when (fn.name.asString()) {
			"get" -> if (params.size == 2) ArrayOperator(owner, write = false) else null
			"set" -> if (params.size == 3 && fn.returnType.isUnit()) ArrayOperator(owner, write = true) else null
			else -> null
		}
	}

	internal val irOperations by lazy {
		buildMap {
			val builtins = irBuiltIns ?: return@buildMap
			put(builtins.eqeqSymbol, "EQEQ")
			put(builtins.eqeqeqSymbol, "EQEQEQ")
			put(builtins.noWhenBranchMatchedExceptionSymbol, "noWhenBranchMatchedException")
			put(builtins.dataClassArrayMemberToStringSymbol, "dataClassArrayMemberToString")
			put(builtins.dataClassArrayMemberHashCodeSymbol, "dataClassArrayMemberHashCode")
			builtins.ieee754equalsFunByOperandType.values.forEach { put(it, "ieee754equals") }
			builtins.lessFunByOperandType.values.forEach { put(it, "less") }
			builtins.lessOrEqualFunByOperandType.values.forEach { put(it, "lessOrEqual") }
			builtins.greaterFunByOperandType.values.forEach { put(it, "greater") }
			builtins.greaterOrEqualFunByOperandType.values.forEach { put(it, "greaterOrEqual") }
		}
	}

	internal var constructedOverrides: kotc.frontend.FirOverrideConstructions? = null
	internal var classifierIds: kotc.pipeline.ClrFirClassifierIds? = null
	// Assigned by the FIR serializer only to the IR class it selected.
	internal val classDefinitions = mutableMapOf<IrClass, String>()
	internal fun compilerStdlibType(name: String, args: List<TypeNode>? = null): TypeNode.Fqn =
		TypeNode.Fqn(name, args,
			kotlinAssembly = if (compilerStdlibSource) null else kotc.pipeline.ClrKlibScopeCodec.STDLIB_AUTHORITY)
	/** The Kotlin constructor a compiler recipe selects on a stdlib class that keeps its own CLR representation.
	 *  In the stdlib build it is the source declaration; in every other build it is the same declaration read from
	 *  the stdlib frontend KLIB, so the construction carries the identity a source call to it would carry. */
	@OptIn(org.jetbrains.kotlin.ir.InternalSymbolFinderAPI::class)
	internal fun stdlibConstructorId(name: String, parameters: List<TypeNode>): String {
		val owner = if (compilerStdlibSource) checkNotNull(sourceClassifiers[name]) { "Missing compiler stdlib classifier '$name'" }
			else checkNotNull(irBuiltIns?.symbolFinder?.findClass(
				org.jetbrains.kotlin.name.ClassId.topLevel(org.jetbrains.kotlin.name.FqName(name)))?.owner) {
				"Missing stdlib classifier '$name' in the frontend KLIB"
			}
		return stdlibConstructorId(owner, parameters)
	}

	private fun stdlibConstructorId(owner: IrClass, parameters: List<TypeNode>): String {
		val selected = owner.declarations.filterIsInstance<IrConstructor>().single { constructor ->
			regularParams(constructor).map(::birValueParameterType) == parameters
		}
		return checkNotNull(declarationIdForPhysicalAllocation(selected)) {
			"Missing stdlib constructor identity for '${owner.fqNameWhenAvailable}'"
		}
	}

	/** Frontend-authoritative callable identity. The JVM-oriented FIR2IR pipeline does not populate IdSignature for
	 * every source declaration, so kotc authors an equivalent stable fingerprint from the PRE-CLR Kotlin declaration
	 * itself. Calls read the selected IrSymbol through this identity map; bir2cir never reconstructs it after erasure. */
	private val declarationIds = java.util.IdentityHashMap<org.jetbrains.kotlin.ir.declarations.IrFunction, String>()
	internal val versionTargets = java.util.IdentityHashMap<IrFunction, IrFunction>()
	private val sourceFieldIds = java.util.IdentityHashMap<IrField, String>()
	private val enumEntryStorageIds = java.util.IdentityHashMap<IrEnumEntry, String>()
	private val objectStorageIds = java.util.IdentityHashMap<IrClass, String>()
	private val captureStorageIds = java.util.IdentityHashMap<IrClass, MutableMap<String, java.util.IdentityHashMap<IrValueDeclaration, String>>>()
	private var nextStorageId = 0

	internal fun allocateSourceStorageId(): String = buildString {
		appendDeclarationModule(declarationModule)
		append(nextStorageId++)
	}

	// Exact source storage is independent of the published identity of a property's CLR surface.
	internal fun sourceFieldId(field: IrField?): String? {
		if (field == null || field.getPackageFragment() !in sourceFragments) return null
		return sourceFieldIds.getOrPut(field) {
			allocateSourceStorageId().also { editOrigins?.recordStorage(field, it) }
		}
	}

	internal fun enumEntryStorageId(entry: IrEnumEntry): String? =
		if (entry.getPackageFragment() in sourceFragments)
			enumEntryStorageIds.getOrPut(entry, ::allocateSourceStorageId) else null

	internal fun objectStorageId(owner: IrClass): String? =
		if (owner.getPackageFragment() in sourceFragments)
			objectStorageIds.getOrPut(owner, ::allocateSourceStorageId) else null

	// The producer can materialize the same local IrClass more than once. Its
	// fresh type allocation separates those occurrences; the capture key is
	// the selected IR value, not its field spelling in the generated class.
	internal fun captureStorageId(owner: IrClass, capture: IrValueDeclaration): String? {
		if (owner.getPackageFragment() !in sourceFragments) return null
		return captureStorageIds.getOrPut(owner) { HashMap() }
			.getOrPut(typeName(owner)) { java.util.IdentityHashMap() }
			.getOrPut(capture, ::allocateSourceStorageId)
	}

	// The selected KLIB supplies provenance independently of its CLR row binding.
	internal fun isStdlibCallable(fn: IrSimpleFunction): Boolean {
		if (ownsSourceCallable(fn)) return compilerStdlibSource
		val fir = (fn as? org.jetbrains.kotlin.fir.lazy.Fir2IrLazySimpleFunction)?.fir
			?: (fn.metadata as? org.jetbrains.kotlin.fir.backend.FirMetadataSource.Function)?.fir
			?: fn.correspondingPropertySymbol?.owner?.let { property ->
				(property as? org.jetbrains.kotlin.fir.lazy.Fir2IrLazyProperty)?.fir
					?: (property.metadata as? org.jetbrains.kotlin.fir.backend.FirMetadataSource.Property)?.fir
			}
		return fir?.containerSource?.let { classifierIds?.isStdlibSource(it) } == true
	}

	internal fun isStdlibClassifier(klass: IrClass, role: ClassId): Boolean {
		if (klass.getPackageFragment() in sourceFragments)
			return compilerStdlibSource && klass.classId == role
		return selectedClassifierIdentity(klass)?.let {
			it.logical == role && it.assembly == kotc.pipeline.ClrKlibScopeCodec.STDLIB_AUTHORITY
		} == true
	}

	internal fun isStackBufferAllocation(fn: IrSimpleFunction): Boolean =
		fn.fqNameWhenAvailable?.asString() == "kotlin.clr.stackBuffer" && isStdlibCallable(fn)

	internal fun ownsSourceCallable(fn: org.jetbrains.kotlin.ir.declarations.IrFunction): Boolean =
		fn.getPackageFragment() in sourceFragments && (fn !is IrSimpleFunction || !isInheritedSynthetic(fn))
	internal fun hasCompilerSuppliedOverrideBody(fn: IrSimpleFunction): Boolean =
		ownsSourceCallable(fn) && fn.body == null && !fn.isExternal && fn.modality != Modality.ABSTRACT &&
			(fn.overriddenSymbols.isNotEmpty() || !constructedOverrides?.forMethod(fn).isNullOrEmpty())
	internal fun ownsInheritedAbstractDeclaration(fn: org.jetbrains.kotlin.ir.declarations.IrFunction): Boolean =
		fn is IrSimpleFunction && fn.modality == Modality.ABSTRACT && isInheritedSynthetic(fn) && fn.getPackageFragment() in sourceFragments &&
			(fn.parent as? IrClass)?.let { it.kind != ClassKind.INTERFACE && !isExternalNetType(it) } == true

	internal fun declarationId(fn: org.jetbrains.kotlin.ir.declarations.IrFunction): String =
		declarationIds.getOrPut(fn) {
			// Each version group strictly increases arity. Tie the entry to its original
			// declaration, not to a possibly identical, separately authored signature.
			versionTargets[fn]?.let { return@getOrPut declarationId(it) + "|version:" + fn.parameters.size }
			(if (ownsInheritedAbstractDeclaration(fn)) null else carriedDeclarationId(fn)) ?: inMemberDeclarationFrame(fn) {
				// Cache the declaration's signature, never its first caller's substituted view.
				computeDeclarationId(fn, companionReceiverType(fn)
					?: companionExtensionReceiverType(fn)?.let { birType(it) })
			}
		}

	internal var importedBinding: (org.jetbrains.kotlin.ir.declarations.IrDeclaration, String) -> ByteArray? = { _, _ -> null }
	internal var editOrigins: EditOrigins? = null

	internal fun recordEditDeclaration(fn: IrSimpleFunction, id: String?) {
		if (id != null) editOrigins?.record(fn, "declaration", id)
	}

	internal fun carriedDeclarationId(fn: org.jetbrains.kotlin.ir.declarations.IrFunction): String? {
		// FIR copies plugin data onto fake overrides. Only the actual declaration
		// owns that row; an inherited view must follow its selected edges.
		if (ownsSourceCallable(fn) || fn is IrSimpleFunction && fn.isFakeOverride) return null
		val property = (fn as? IrSimpleFunction)?.correspondingPropertySymbol?.owner
		val role = if (property?.setter === fn) "dotkt.mutator" else "dotkt.method"
		return importedBinding(property ?: fn, role)?.decodeToString()
	}

	/** Semantic identity for a Kotlin declaration, independent of its eventual CLR representation.
	 * Identity is independent of modality: bir2cir needs the selected declaration's frame even for virtual calls.
	 * Whether a CLR name can change independently of an override chain is a separate bir2cir allocation decision.
	 * Projected CLR members participate only through their trusted identity carrier. */
	internal fun declarationIdForPhysicalAllocation(
		fn: org.jetbrains.kotlin.ir.declarations.IrFunction,
	): String? {
		val projectedClrOwner = clrExternalOwner(fn) ?: (fn.parent as? IrClass)?.let { clrExternalOwner(it) }
		if (fn.parent is org.jetbrains.kotlin.ir.declarations.IrPackageFragment) {
			val carried = carriedDeclarationId(fn)
			// Projected CLR declarations have no local source key. Only an explicit KLIB binding can name a MethodDef.
			if (projectedClrOwner != null) return carried
			return carried ?: declarationId(fn)
		}
		if (fn is IrConstructor) return carriedDeclarationId(fn)
			?: if (projectedClrOwner == null) declarationId(fn) else null
		if (fn !is IrSimpleFunction) return null
		val owner = fn.parent as? IrClass ?: return null
		// Compiler-provided compile-time handles are vocabulary, not ordinary callable declarations.
		// Native array member declarations remain Kotlin facts; bir2cir owns their storage/helper allocation.
		if (owner.fqNameWhenAvailable?.asString() in CLR_COMPILE_TIME_INTRINSIC_CLASSES) return null
		// A dll2klib-projected Kotlin member can be virtual because its already allocated MethodDef participates in an
		// interface/override slot. Its trusted metadata identity is nevertheless the exact FIR-selected declaration and
		// must survive at every call site; rejecting it on modality sends the backend back to erased-signature overload
		// resolution. Native Kotlin declarations likewise retain their identity independently of override allocation.
		// A new local abstract obligation can inherit the producer's identity through a fake override.
		// That binding still names the ancestor; this declaration owns its own Kotlin parent/signature instead.
		if (ownsInheritedAbstractDeclaration(fn)) return declarationId(fn)
		if (projectedClrOwner == null && ownsInheritedOrdinaryGetter(fn)) return declarationId(fn)
		val carried = carriedDeclarationId(fn)
		if (carried != null) return carried
		if (projectedClrOwner != null) return null
		// Concrete inherited views resolve to the selected implementation. Retained abstract class obligations
		// instead own a declaration signature, including its generic frame and any overload discriminator.
		if (fn.isFakeOverride) return null
		// Preserve the authored override's identity even if its body is
		// compiler-supplied. Other bodyless primitive operations are vocabulary.
		if (owner.defaultType.isPrimitiveType() && fn.body == null && !fn.isExternal
			&& fn.modality != Modality.ABSTRACT && !hasCompilerSuppliedOverrideBody(fn)) return null
		return declarationId(fn)
	}

	internal fun selectPrimitiveOperation(fn: IrSimpleFunction): SelectedPrimitiveOperation? {
		val owner = fn.parent as? IrClass ?: return null
		// A metadata-only KLIB has no bodies. Use the same built-in operation
		// contract for its selected primitive members and for the stdlib source.
		if (!owner.defaultType.isPrimitiveType() || fn.isFakeOverride || fn.isExternal ||
			fn.modality == Modality.ABSTRACT || fn.name.asString() !in primitiveOperations ||
			!isStdlibCallable(fn)) return null
		return SelectedPrimitiveOperation(fn.name.asString(), TypeNode.Fn(
			false, birType(fn.returnType), overloadSignature(fn), recv = birType(owner.defaultType)))
	}

	internal fun primitiveOperation(fn: IrSimpleFunction, recv: BirExpression, args: List<BirExpression>): BirPrimitiveOperation? =
		selectPrimitiveOperation(fn)?.invoke(recv, args)

	private fun computeDeclarationId(
		fn: org.jetbrains.kotlin.ir.declarations.IrFunction,
		companionReceiver: TypeNode?,
	): String {
			// Built-in function interfaces have no defining DLL. Their canonical
			// invocation protocol is identified by the selected kind and arity.
			if (fn is IrSimpleFunction) functionProtocolOwner(fn)?.let {
				return "invoke:" + it.fqNameWhenAvailable!!.asString()
			}
			val owner = when (val parent = fn.parent) {
				is IrClass -> typeName(parent)
				// A private callable belongs to its Kotlin source file, not the potentially shared CLR facade.
				// Use the selected declaration's parent file even when its body is emitted in a different file.
				is IrFile -> if (visOf(fn) == "private")
					parent.packageFqName.asString() + "|file:" + str(parent.fileEntry.name)
					else parent.packageFqName.asString()
				is org.jetbrains.kotlin.ir.declarations.IrPackageFragment -> parent.packageFqName.asString()
				else -> semanticOwnerName(fn)
			}
			// Only local source and the compiler's own stdlib KLIB synthesize source
			// IDs here. An imported DotKt declaration carries the producer's ID;
			// neither its caller's module nor its eventual CLR name can replace it.
			val module = declarationModule?.takeIf { fn.getPackageFragment() in sourceFragments }
			val authority = module ?: kotc.pipeline.ClrKlibScopeCodec.STDLIB_AUTHORITY
			fun relativeType(type: TypeNode): TypeNode = when (type) {
				is TypeNode.Fqn -> type.copy(args = type.args?.map(::relativeType),
					kotlinAssembly = type.kotlinAssembly?.takeUnless { it == authority })
				is TypeNode.Projection -> type.copy(of = relativeType(type.of))
				is TypeNode.Fn -> type.copy(ret = relativeType(type.ret), params = type.params.map(::relativeType),
					recv = type.recv?.let(::relativeType))
				is TypeNode.Nullable -> type.copy(of = relativeType(type.of))
				is TypeNode.Oblivious -> type.copy(of = relativeType(type.of))
				is TypeNode.Array -> type.copy(elem = relativeType(type.elem))
				is TypeNode.ByRef -> type.copy(of = relativeType(type.of))
				is TypeNode.Tv, TypeNode.Star -> type
			}
			val declaration = buildString {
				append("dotkt-declaration-v1|")
				appendDeclarationModule(module)
				append(owner).append('|').append(fn.name.asString())
				// fir2ir removes a companion extension's receiver parameter. Its frontend-captured receiver fact is
				// therefore part of the declaration identity just as an ordinary extension-receiver parameter is.
				// A declaration's own scope is implicit in the declaration key, regardless of whether
				// its signature was read from source or the canonical KLIB. Foreign scopes remain distinct.
				companionReceiver?.let { append("|companionReceiver:"); relativeType(it).writeJson(this) }
				append('|').append(typeParamsJson(fn.typeParameters, ::relativeType))
				for (parameter in fn.parameters) {
					// FIR2IR can copy the ancestor's dispatch receiver onto an inherited abstract
					// declaration; KLIB reconstructs it with the declaring class as receiver.
					val type = if (parameter.kind == IrParameterKind.DispatchReceiver && ownsInheritedAbstractDeclaration(fn))
						birType((fn.parent as IrClass).defaultType)
					else birValueParameterType(parameter)
					append('|').append(parameter.kind.name).append(':').append(relativeType(type).toJson())
				}
				append("|ret:").append(relativeType(birType(fn.returnType)).toJson())
			}
			val digest = MessageDigest.getInstance("SHA-256").digest(declaration.toByteArray(Charsets.UTF_8))
			return "dotkt-declaration-v1:" + digest.joinToString("") { "%02x".format(it) }
	}

	private fun StringBuilder.appendDeclarationModule(module: String?) {
		if (module == null) append("stdlib|")
		else append("module:").append(module.length).append(':').append(module).append('|')
	}

	internal fun storageDeclarationId(declaration: IrDeclarationWithName, role: String): String {
		val owner = when (val parent = declaration.parent) {
			is IrClass -> typeName(parent)
			is IrPackageFragment -> parent.packageFqName.asString()
			else -> semanticOwnerName(declaration)
		}
		val declarationKey = buildString {
			appendDeclarationModule(declarationModule)
			for (part in listOf(role, owner, declaration.name.asString())) append(part.length).append(':').append(part)
		}
		return "dotkt-storage-v1:" + MessageDigest.getInstance("SHA-256").digest(declarationKey.toByteArray(Charsets.UTF_8)).toHexString()
	}

	internal fun executableStorageId(field: IrField): String {
		// Private top-level properties with the same name can coexist in
		// different files. Use the source file, not its allocated CLR facade.
		val role = (field.parent as? IrFile)?.let { file ->
			val (_, name) = liftSourceName(file)
			"executable-field:${name.length}:$name:${liftSourceDisambiguators[file] ?: 0}"
		} ?: "executable-field"
		return storageDeclarationId(field, role)
	}

	// An authored file coordinate is distinct from the facade allocated for it.
	// Two files can share a package and entry name; only those need a tie-breaker.
	private fun liftSourceName(file: IrFile): Pair<String, String> =
		file.packageFqName.asString() to File(file.fileEntry.name).name
	private val liftSourceDisambiguators by lazy {
		sourceFragments.filterIsInstance<IrFile>().groupBy(::liftSourceName).values.asSequence()
			.filter { it.size > 1 }.flatMap { files ->
				files.sortedBy { File(it.fileEntry.name).invariantSeparatorsPath }.mapIndexed { index, file -> file to index }
			}.toMap()
	}
	private fun liftSourceCoordinate(file: IrFile): String {
		val (pkg, source) = liftSourceName(file)
		return "${pkg.length}:$pkg|${source.length}:$source|${liftSourceDisambiguators[file] ?: 0}"
	}
	private var liftSource = ""
	private var liftOrdinal = 0
	private val liftedNameOrdinals = mutableMapOf<String, Int>()
	internal data class LiftedCallable(val name: String, val declarationId: String)
	// `:` cannot appear in a Kotlin identifier, so the spelling only has to separate CLR helpers.
	// Unrelated helper kinds do not consume one another's names. These ordinals do not bind references.
	internal fun allocateLiftedCallable(kind: String): LiftedCallable {
		val ordinal = liftedNameOrdinals.getOrDefault(kind, 0)
		liftedNameOrdinals[kind] = ordinal + 1
		return LiftedCallable("dotkt:$kind:$ordinal", allocateLiftedDeclarationId())
	}

	internal fun allocateLiftedDeclarationId(): String = liftedDeclarationIdentity(liftSource, liftOrdinal++)

	internal fun liftedDeclarationIdentity(source: String, ordinal: Int): String =
		"dotkt-lifted-v1:" + liftedDeclarationDigest(source, ordinal)

	private fun liftedDeclarationDigest(source: String, ordinal: Int, domain: String = ""): String {
		val key = buildString {
			append(domain)
			appendDeclarationModule(declarationModule)
			append(source.length).append(':').append(source).append('|').append(ordinal)
		}
		return MessageDigest.getInstance("SHA-256").digest(key.toByteArray(Charsets.UTF_8)).toHexString()
	}

	/** Explicit source-authored CLR MethodDef name. kotc supplies annotation and override facts;
	 * bir2cir allocates the physical name and validates CLR signature collisions. */
internal fun hasExplicitClrNameAnnotation(fn: org.jetbrains.kotlin.ir.declarations.IrFunction): Boolean {
	val fqns = setOf("kotlin.clr.ClrName", "kotlin.jvm.JvmName")
	return fn.annotations.any { it.type.classFqName?.asString() in fqns }
}

	internal fun explicitClrNameValue(fn: org.jetbrains.kotlin.ir.declarations.IrFunction): String? {
		// IR copies the selected member's annotations onto a delegation body.
		// That body's CLR name follows the slot; the copy is not a new annotation.
		if (fn is IrSimpleFunction && (isInheritedSynthetic(fn) || fn.origin == IrDeclarationOrigin.DELEGATED_MEMBER)) return null
		fun values(annotationFqn: String): List<String?> = fn.annotations
			.filter { it.type.classFqName?.asString() == annotationFqn }
			.map { annotation ->
				(regularArgs(annotation).singleOrNull() as? IrConst)?.value as? String
			}

		val clrValues = values("kotlin.clr.ClrName")
		val jvmValues = values("kotlin.jvm.JvmName")
		if ((clrValues + jvmValues).any { it == null }) {
			hadError = true
			messageCollector?.report(CompilerMessageSeverity.ERROR,
				"@ClrName/@JvmName requires exactly one constant String argument", locationOf(fn))
			return null
		}
		val distinct = (clrValues + jvmValues).filterNotNull().distinct()
		if (distinct.isNotEmpty() && fn is IrSimpleFunction &&
			(fn.overriddenSymbols.isNotEmpty() || !constructedOverrides?.forMethod(fn).isNullOrEmpty() ||
				fn.correspondingPropertySymbol?.owner?.overriddenSymbols?.isNotEmpty() == true)) {
			hadError = true
			messageCollector?.report(CompilerMessageSeverity.ERROR,
				"@ClrName/@JvmName on overriding declaration '${fn.name}': only the declaration introducing the slot may name it",
				locationOf(fn))
			return null
		}
		if (distinct.size > 1) {
			hadError = true
			messageCollector?.report(CompilerMessageSeverity.ERROR,
				"conflicting @ClrName/@JvmName values on '${fn.name}': " +
					distinct.joinToString { "'$it'" }, locationOf(fn))
			return null
		}
		if (distinct.singleOrNull()?.let { !Charsets.UTF_8.newEncoder().canEncode(it) } == true) {
			hadError = true
			messageCollector?.report(CompilerMessageSeverity.ERROR,
				"malformed @ClrName/@JvmName: the CLR method name must be valid Unicode", locationOf(fn))
			return null
		}
		return distinct.singleOrNull()
	}

	// Diagnostics: a construct the .NET backend can't lower yet is a COMPILE-TIME error with source location
	// (file:line:col) — never a silent BIR node that crashes ilemit later. `hadError` fails the build.
	var hadError = false; internal set
	internal var fileEntry: IrFileEntry? = null

	internal fun locationOf(node: IrElement?): CompilerMessageLocation? {
		val fe = fileEntry ?: return null
		val off = node?.startOffset ?: return CompilerMessageLocation.create(fe.name)
		if (off < 0) return CompilerMessageLocation.create(fe.name)
		val lc = fe.getLineAndColumnNumbers(off)
		if (lc.line < 0 || lc.column < 0) return CompilerMessageLocation.create(fe.name)
		return CompilerMessageLocation.create(fe.name, lc.line + 1, lc.column + 1, null)
	}

	/**
	 * #112 Phase 2: the DECL-level source position, emitted as an optional `,"pos":{"f":path,"l":line,"c":col}` on a
	 * declaration node (method/type). It carries the originating `File.kt:line` down BIR → CIR so an ilemit/bir2cir emit
	 * failure (or a shared IrSanity violation) points at the source declaration instead of a bare `Type.method`
	 * breadcrumb. OPTIONAL: absent = pre-#112 behavior (a synthetic decl with no source omits it). Values are NUMBERS
	 * (not a `"file:line:col"` string) so the schema validator's bare-string check is not tripped; `pos.f` is the one
	 * string, allow-listed in verify-schema.py STR_OK.
	 */
	internal fun sourcePosition(node: IrElement?): kotc.bir.BirDeclarationPosition? {
		val loc = locationOf(node) ?: return null
		// locationOf already normalizes IrFileEntry's zero-based coordinates for diagnostics.
		// Keep that same one-based position in BIR; file-only locations still omit coordinates.
		val line = loc.line
		return if (line >= 0) kotc.bir.BirDeclarationPosition(loc.path, line, loc.column)
			else kotc.bir.BirDeclarationPosition(loc.path)
	}

	// Statement provenance is independent of declaration diagnostics and survives moving the BIR body.
	internal var suppressSourcePoints = false
	internal val sourceLocalScopes = SourceLocalScopes()

	internal inline fun <T> withoutSourcePoints(render: () -> T): T {
		val saved = suppressSourcePoints
		suppressSourcePoints = true
		return try { render() } finally { suppressSourcePoints = saved }
	}

	internal fun sourcePoint(node: IrElement): BirSourcePoint? {
		if (suppressSourcePoints) return null
		when (activeSemanticOwnerDeclaration?.origin) {
			IrDeclarationOrigin.GENERATED_DATA_CLASS_MEMBER,
			IrDeclarationOrigin.GENERATED_INLINE_CLASS_MEMBER,
			IrDeclarationOrigin.GENERATED_FULL_VALUE_CLASS_MEMBER -> return null
		}
		val source = fileEntry?.takeIf { it.supportsDebugInfo } ?: return null
		val start = node.startOffset
		val end = node.endOffset
		if (start < 0 || end <= start || end > source.maxOffset) return null
		val a = source.getLineAndColumnNumbers(start)
		val b = source.getLineAndColumnNumbers(end)
		if (a.line < 0 || a.column < 0 || b.line < a.line || b.column < 0 ||
			(b.line == a.line && b.column <= a.column)) return null
		return BirSourcePoint(BirSourceSpan(source.name, a.line + 1, a.column + 1,
			b.line + 1, b.column + 1))
	}


	/**
	 * Report an unsupported Kotlin construct as a clear, source-located compile error and return a placeholder
	 * BIR node. The build fails (hadError), so this placeholder never reaches ilemit. `what` names the construct;
	 * `detail` is a plain-language explanation of why / what to do — NOT the word "deferred".
	 */
	// kotc emits ONE BIR independent of the ref/rt split. The ref/rt divergence (BCL substitution, the
	// kotlin.Comparable-bound + `in`-variance drops, the metadata strip) is entirely bir2cir's + ilemit's, keyed off the
	// `--build-stdlib=metadata|runtime` flag downstream. The stdlib REFERENCE build and the RUNTIME build produce
	// BIT-IDENTICAL BIR from a single kotc frontend run. docs/architecture.md.

	internal fun unsupported(node: IrElement?, what: String, detail: String): kotc.bir.BirUnsupportedExpression {
		hadError = true
		messageCollector?.report(CompilerMessageSeverity.ERROR,
			"the .NET backend does not support $what yet: $detail", locationOf(node))
		return kotc.bir.BirUnsupportedExpression("$what — $detail")
	}

	/**
	 * Report a BROKEN EMITTER INVARIANT as a source-located compile error and return a placeholder BIR node. Unlike
	 * [unsupported] this is never a statement about the language: the construct IS supported, and reaching here means
	 * the emitter's own bookkeeping is inconsistent, so the message must name the invariant rather than tell the user
	 * to rewrite working code. The build fails (hadError), so the placeholder never reaches ilemit.
	 */
	internal fun invariantBroken(node: IrElement?, invariant: String): kotc.bir.BirUnsupportedExpression {
		hadError = true
		messageCollector?.report(CompilerMessageSeverity.EXCEPTION,
			"kotc internal error: broken emitter invariant — $invariant", locationOf(node))
		return kotc.bir.BirUnsupportedExpression("broken emitter invariant — $invariant")
	}

	// Subject substitutions follow the resolved declaration, not its spelling in an enclosing scope.
	internal val valSubst = java.util.IdentityHashMap<IrValueDeclaration, kotc.bir.BirExpression>()
	// Subset of `valSubst` keys whose substitution ALREADY yields the bare non-null VALUE of a value-type-nullable
	// (`Int?`) — e.g. a `SAFE_CALL` receiver bound to `Nullable<T>.Value`. The value-nullable unwrap helpers
	// (coerceValue / argExpr) must NOT re-wrap such a read, else the `.Value` is unwrapped twice
	// (`n?.plus(1)` gave 1 instead of 8). Registered/cleared alongside the corresponding valSubst entry.
	internal val valSubstUnwrapped = java.util.Collections.newSetFromMap(java.util.IdentityHashMap<IrValueDeclaration, Boolean>())
	// While splicing an inline fun / inlined-lambda body: the SPLICED target's own `return`s must NOT emit as raw
	// method returns (the splice is a valueBlock INSIDE the caller). Maps the return target -> (result local or
	// null-for-unit, end label id); stmt(IrReturn) rewrites to `res = v; goto end`. See spliceBodyWithReturns.
	internal val inlineReturnSubst = HashMap<org.jetbrains.kotlin.ir.symbols.IrReturnTargetSymbol, Pair<BirLocalSlot?, Int>>()
	// #6 non-null RETURN POSTCONDITIONS: while emitting a public/protected fn whose non-null reference return is
	// contract-checked, its return-target symbol -> the plain NPE message text. stmt(IrReturn) wraps a genuine (non-spliced)
	// return VALUE targeting a registered symbol in a bind-check-throw valueBlock. A nested lambda's return targets its
	// OWN (unregistered) symbol; a non-local return targeting a registered caller is (correctly) checked. See
	// BirEmitterNullContracts.kt (returnCheckMessage) and BirEmitterStatements.kt (the IrReturn case).
	internal val postconditionReturns = HashMap<org.jetbrains.kotlin.ir.symbols.IrReturnTargetSymbol, String>()
	// Rebase or substitute a type parameter by declaration identity, never by its spelling.
	internal val typeArgSubst = HashMap<IrTypeParameter, TypeNode>()
	// FIR can copy a type-parameter symbol without changing the declaration that owns its slot.
	internal val liftedTypeArgSubst = HashMap<Pair<org.jetbrains.kotlin.ir.declarations.IrDeclarationParent, Int>, TypeNode>()

	// Lambda lifting: non-capturing lambdas become named static methods appended to the file class;
	// capturing lambdas become synthesized closure classes appended to the file's types.
	internal val liftedMethods = ArrayList<kotc.bir.BirFunctionDeclaration>()
	internal val liftedTypes = ArrayList<kotc.bir.BirTypeDeclaration>()
	// Building the stdlib ITSELF: emit kotlin.* REFERENCE types (List/Set/Map/Iterable/Iterator/Map.Entry) as their real
	// kotlin.* types, NOT lowered to the BCL — the BCL substitution is the consuming APP's emit-time job (driven by the
	// @Clr metadata). Value-type primitives (Int/Bool/Char/Unit/Nothing/String) stay compiler-intrinsic either way.
	internal var closureCounter = 0
	internal var samCounter = 0
	internal var propertyReferenceCounter = 0
	// CFG block-IR (E-0.5): file-global unique label ids (never reset) so ids never collide across methods/lambdas.
	internal var cfgLabelN = 0
	internal fun cfgFresh(): Int = cfgLabelN++
	internal var inlCounter = 0
	internal var scopeCounter = 0

	/** Give a generated receiver a clear metadata name. Binding identity does not depend on this name. */
	internal fun freshFrameName(prefix: String, scope: IrElement?): String {
		val taken = frameNames(scope)
		while (true) {
			val candidate = "$prefix${inlCounter++}"
			if (candidate !in taken) return candidate
		}
	}

	/** Reserve user-facing names, including the names of captured values. */
	private fun frameNames(scope: IrElement?): Set<String> {
		if (scope == null) return emptySet()
		val out = HashSet<String>()
		scope.acceptVoid(object : org.jetbrains.kotlin.ir.visitors.IrVisitorVoid() {
			override fun visitElement(element: org.jetbrains.kotlin.ir.IrElement) {
				when (element) {
					is org.jetbrains.kotlin.ir.declarations.IrVariable -> out.add(element.name.asString())
					is org.jetbrains.kotlin.ir.declarations.IrValueParameter -> out.add(element.name.asString())
					// A CAPTURE: read/written here, declared elsewhere, emitted into this frame.
					is org.jetbrains.kotlin.ir.expressions.IrGetValue -> out.add(element.symbol.owner.name.asString())
					is org.jetbrains.kotlin.ir.expressions.IrSetValue -> out.add(element.symbol.owner.name.asString())
					else -> {}
				}
				element.acceptChildrenVoid(this)
			}
		})
		return out
	}
	internal var fileClass = ""   // current file's static class name (for top-level property access)
	// Lexical Kotlin type currently having a body rendered. Expression nodes do not carry an IR parent, so synthetic
	// declarations created at an expression use site (property/function-reference adapters in particular) cannot derive
	// their owner from the referenced target declaration. Declaration emitters scope this value while rendering bodies;
	// top-level expressions fall back to the current file facade.
	internal var activeSemanticOwner: String? = null
	internal var activeSemanticOwnerDeclaration: IrDeclaration? = null
	// True only while serializing the compiler-generated default of a data-class `copy` parameter, either directly at
	// a call site or into its KotlinDefault carrier. The frontend has already proved the generated-copy declaration
	// shape; the field renderer preserves that exact fact for a downstream existential-receiver representation change.
	internal var activeDataClassCopyDefault: Boolean = false
	// True only while projecting a compiler-generated `equals` body for a data or value class. Its peer comparison
	// reads backing fields from a successful raw-classifier cast whose CLR representation may be existential.
	internal var activeGeneratedEqualsFieldRead: Boolean = false
	// The facade prefix is descriptive, not unique: several source files may share a facade.
	// Synthetic declarations use module-wide ordinals to distinguish them within the compilation.
	internal val synthScope: String get() = fileClass.replace(Regex("[^A-Za-z0-9]"), "_")
	private val sourceClassifiers: Map<String, IrClass> by lazy {
		buildMap {
			fun addClassifiers(declarations: List<IrDeclaration>) {
				for (declaration in declarations) {
					if (declaration !is IrClass || declaration.name.isSpecial) continue
					put(typeName(declaration), declaration)
					addClassifiers(declaration.declarations)
				}
			}
			sourceFragments.filterIsInstance<IrFile>().forEach { addClassifiers(it.declarations) }
		}
	}
	/** The `<File>Kt` class name of a top-level declaration's DEFINING file (so cross-file top-level property
	 *  access targets the owning file class, not whichever file is being emitted). */
	internal fun fileClassOf(decl: org.jetbrains.kotlin.ir.declarations.IrDeclaration): String {
		val f = decl.parent as? IrFile ?: return fileClass
		return fileClassName(f)
	}
	// #89: the owning .NET type name of a STATIC backing field — a top-level property's field lives on the file
	// class (parent is the IrFile, isStatic). Returns null for an instance backing field, including an `object` or
	// companion property accessed through its semantic receiver. Reached when a property's own custom accessor body
	// reads/writes `field` (an IrGet/SetField).
	internal fun staticBackingFieldOwner(fld: org.jetbrains.kotlin.ir.declarations.IrField): String? {
		val parent = fld.parent
		return when {
			parent is IrFile && fld.isStatic -> fileClassName(parent)
			// A `companion { }` property's storage is a static field of the DECLARING CLASS (Kotlin 2.4). Its accessors
			// are themselves receiverless, so a `field` read/write in one of them has no `this` to load from — the same
			// shape as the top-level case above, with the class in place of the file class.
			parent is IrClass && fld.isStatic -> typeName(parent)
			else -> null
		}
	}
	// The `<File>Kt` facade class name, qualified with the file's package as the .NET namespace (so top-level
	// declarations live in the package's namespace, and two same-named files in different packages don't collide).
	internal fun fileClassName(f: IrFile): String {
		var stem = File(f.fileEntry.name).name.removeSuffix(".kt")
		// Platform-actual files are named `<Common>Clr.kt` (e.g. _ComparisonsClr.kt); their `actual`s belong to the SAME
		// file class as the common expect (_ComparisonsKt) -- JVM merges expect/actual into one class. Strip the `Clr`
		// suffix so the actual lands in the common's class (ilemit then MERGES the two same-file-class inputs). Without
		// this, `actual inline fun maxOf(Int,Int)` lands in _ComparisonsClrKt while the call targets _ComparisonsKt.
		if (stem.endsWith("Clr")) stem = stem.dropLast(3)
		// A dotted MPP filename stem (`api.common.kt` → stem `api.common`) must NOT leak its dots into the file-class
		// name: ilemit's DefineType reads a dot as a namespace separator, so `Api.commonKt` would emit as
		// Namespace=<pkg>.Api / Name=commonKt and dll2klib would never surface its top-level funcs
		// (cross-module `unresolved reference`, #16). Sanitize non-identifier chars to `_` (stock Kotlin does the
		// same: `AtomicFU.common.kt` → `AtomicFU_commonKt`) BEFORE capitalize+"Kt". Mirrors `synthScope`.
		stem = stem.replace(Regex("[^A-Za-z0-9]"), "_")
		val base = stem.replaceFirstChar { it.uppercaseChar() } + "Kt"
		val pkg = f.packageFqName.asString()
		val nominal = if (pkg.isEmpty()) base else "$pkg.$base"
		if (nominal !in sourceClassifiers) return nominal
		// Tag this file-owner identity rather than name a CLR type. Shared
		// nominal facades keep their group; bir2cir chooses the emitted name.
		return "<file-facade>:$nominal"
	}
	// Local functions remain lexical BIR declarations. Calls/references carry this explicit declaration id; bir2cir
	// consumes the relation when it selects a CLR MethodDef owner. No file-class placement is encoded here.
	internal data class LocalFunctionFact(
		val id: String,
		val captures: List<IrValueDeclaration>,
		val typeParams: List<IrTypeParameter>,
	)
	internal val localFns = HashMap<org.jetbrains.kotlin.ir.declarations.IrFunction, LocalFunctionFact>()

	// Anonymous objects (`object : I { }`) are lifted to synthetic top-level classes. Their IR name is
	// "<no name provided>" (not a valid IL identifier), so map the IrClass identity -> its assigned name;
	// every self-reference (ownerType / `@<no name>` type) is routed through `typeName`.
	internal val anonNames = java.util.IdentityHashMap<IrClass, String>()
	// The declaration index assigns object identities without registering the class as lifted.
	private val anonymousObjectNames = java.util.IdentityHashMap<IrClass, String>()
	// Bindings installed when projecting a declaration in a different body or evaluation frame.
	internal val captureSubst = java.util.IdentityHashMap<IrValueDeclaration, SelectedValueBinding>()
	// A declaration that is an immutable alias of the current lexical dispatch receiver remains the exact enclosing
	// instance.  Declaration-site variance may change the physical representation of ordinary VALUE slots, but it must
	// never turn `this` (or `val owner = this`) into the declaration's existential carrier: inner construction and
	// member dispatch need the exact constructed owner.  This identity fact is transient BIR vocabulary consumed by
	// bir2cir; downstream must not infer it from a source spelling such as `__outer`.
	internal val exactOuterValues = java.util.IdentityHashMap<IrValueDeclaration, Boolean>()
	internal fun isExactOuterDeclaration(declaration: IrValueDeclaration): Boolean =
		isDispatchReceiverDeclaration(declaration) || exactOuterValues.containsKey(declaration)
	internal fun isExactOuterValue(expression: IrExpression?): Boolean {
		val declaration = (expression as? IrGetValue)?.symbol?.owner ?: return false
		return isExactOuterDeclaration(declaration)
	}
	private val extensionReceiverSlotNames = java.util.IdentityHashMap<org.jetbrains.kotlin.ir.declarations.IrFunction, String>()
	/** The physical leading slot for a declaration extension receiver. Keep the conventional spelling when it is free,
	 *  but allocate a collision-free name when a valid value parameter is itself named `__self`. Receiver meaning rides
	 *  `mods.extensionReceiver`; the physical spelling is never semantic. */
	internal fun extensionReceiverSlotName(fn: org.jetbrains.kotlin.ir.declarations.IrFunction): String =
		extensionReceiverSlotNames.getOrPut(fn) {
			if (fn.parameters.filter { isValueParameter(it) }.none { it.name.asString() == "__self" }) "__self"
			else freshFrameName("__self", fn)
		}
	private var localFrame = BirLocalFrame()

	internal inline fun <T> withLocalBindingFrame(emit: () -> T): T {
		val enclosing = localFrame
		localFrame = BirLocalFrame(enclosing)
		try { return emit() } finally { localFrame = enclosing }
	}

	internal fun declareLocal(declaration: IrVariable): BirLocalSlot =
		localFrame.declare(declaration, BirLocalSlot(declaration.name.asString()))

	internal fun bindLocalParameter(parameter: IrValueParameter, slotName: String = parameter.name.asString()): BirLocalSlot =
		localFrame.formal(parameter) { BirLocalSlot(slotName) }

	internal inline fun <T> withCallableBindings(fn: IrFunction, emit: (BirLocalSlot?) -> T): T =
		withLocalBindingFrame {
			fn.parameters.filter { isValueParameter(it) }.forEach { bindLocalParameter(it) }
			emit(extensionReceiverParam(fn)?.let { bindLocalParameter(it, extensionReceiverSlotName(fn)) })
		}

	internal fun bindSuspendParameters(parameters: List<IrValueParameter>) {
		for (parameter in parameters)
			bindLocalParameter(parameter)
	}

	internal fun selectedLocalBinding(declaration: IrValueDeclaration) = localFrame.select(declaration)

	internal fun localBinding(declaration: IrValueDeclaration): BirLocalSlot =
		checkNotNull(selectedLocalBinding(declaration)) { "Unbound value in BIR projection: ${declaration.name} (${declaration.parent})" }
	// A Property row must identify its exact accessor declarations even when Kotlin overloads two properties by
	// context/extension receiver. The token is file-local BIR identity only; it is neither a CLR name nor the general
	// cross-module declaration identity deferred to #395.
	internal val propertyAssociations = java.util.IdentityHashMap<IrProperty, String>()
	private var propertyAssociationCounter = 0
	internal fun propertyAssociation(property: IrProperty): String =
		propertyAssociations.getOrPut(property) { "p${propertyAssociationCounter++}" }
	// A call value BOUND by the enclosing call's evaluation plan (§2.7): the `bindRef` READ that renders it. Keyed by
	// the value EXPRESSION's identity, so every reader of that one IR node — the call's own receiver/argument slot, an
	// inner-class `new`'s enclosing-instance arg or a spliced default — reaches the ONE
	// binding through the ordinary `expr()`. Installed by [CallPlan.bindValue] and released with the plan's scope.
	internal val planReads = java.util.IdentityHashMap<org.jetbrains.kotlin.ir.expressions.IrExpression, kotc.bir.BirExpression>()
	// The evaluation plan of each call whose emission is in progress, keyed by the CALL node's identity — what
	// [filledArgs]/[filledExternalArgs] append their bindings to. Scoped by [withCallPlan]; a nested call installs its
	// own, so a plan never collects another call site's values.
	internal val callPlans = java.util.IdentityHashMap<org.jetbrains.kotlin.ir.expressions.IrExpression, CallPlan>()
	// The type-level half of the `$default` scope: while a CALLEE's default expression is rendered into a CALLER's
	// frame, this closes the callee's type parameters against the call site's instantiation. Consulted by [birType],
	// which every emitted type passes through; null everywhere else. Installed and restored around the one `expr(def)`
	// in [filledArgs] that renders a default reading the callee's own scope.
	//   A FUNCTION rather than a substitutor, because defaults NEST: a default may itself be a call that fills a
	// default of its own, and the inner frame closes against the OUTER's, which closes against the call site. Each
	// level COMPOSES (inner applied first, then whatever was already installed), so at any depth every open type
	// variable ends up closed against the outermost call site rather than against its immediate parent.
	internal var defaultTypeFrame = DefaultTypeFrame()
	internal val defaultTypeSubst: ((IrType) -> IrType)? get() = defaultTypeFrame.values
	// A captured/star owner argument has two faithful views while a default is spliced: as a VALUE type it erases to
	// its upper bound, but as a TYPE ARGUMENT it remains Kotlin's existential `star` (null at the root).
	internal val defaultTypeArgSubst: ((IrType) -> IrType?)? get() = defaultTypeFrame.arguments
	internal var defaultTypeArgumentDepth: Int = 0
	// Function-local classes lifted to top-level synthetic types: the outer locals they capture (prepended to the
	// ctor at construction sites). Keyed by the IrClass.
	internal val localClassCaptures = java.util.IdentityHashMap<IrClass, List<IrValueDeclaration>>()
	// A declaration's lexical frame may be needed before its initializer is rendered.
	internal val liftedClassFrames = java.util.IdentityHashMap<IrClass, LiftedClassFrame>()
	// Local accessors are projected at their call sites, including their lexical type dependencies.
	internal val localDelegates = java.util.IdentityHashMap<IrSimpleFunction, IrLocalDelegatedProperty>()
	// Unsubstituted captures are properties of the IR body, including when that body is projected at a default call site.
	internal val functionCaptures = java.util.IdentityHashMap<IrSimpleFunction, List<IrValueDeclaration>>()
	// The `buf` parameter of an active `stackBuffer { buf -> … }` block -> its stack allocation (ptr local + length
	// local + element type), so `buf[i]`/`buf[i]=v`/`buf.size` rewrite to stack ops while the block is spliced.
	internal class StackBufInfo(val pointer: BirLocalSlot, val length: BirLocalSlot, val elemT: TypeNode)
	internal val stackBufSubst = java.util.IdentityHashMap<IrValueDeclaration, StackBufInfo>()
	// A jump already identifies its loop, even across an inline lambda.
	internal val loopTargets = java.util.IdentityHashMap<org.jetbrains.kotlin.ir.expressions.IrLoop, LoopTargets>()
	/** Active `tailrec` self-tail-call rewrite for the function currently being emitted. `calls` = the set of
	 *  self-calls the frontend validated as tail-recursive (identity-keyed); `startLabel` = the CFG label at the
	 *  method's entry that a tail call jumps back to (see [tailrecJump]); `fn` = the function whose params are the
	 *  loop variables. Null unless inside a `tailrec` fn body that actually has a tail self-call. */
	internal class TailrecCtx(val calls: Set<IrCall>, val startLabel: Int, val fn: IrSimpleFunction)
	internal var tailrecCtx: TailrecCtx? = null
	// The Kotlin iterator protocol (`(Mutable)Iterator/Iterable<E>`) is NOT monomorphized: kotc emits the REAL
	// generic identity — `kotlin.collections.Iterator<E>` (a real emitted stdlib interface) / `Iterable<E>`
	// (@ClrTypeAlias'd by bir2cir to `System.Collections.Generic.IEnumerable<E>`, whose GetEnumerator ilemit's
	// reverse bridge synthesizes from the class's `iterator()`). A user `class R : Iterable<Int>` supertype, a
	// `for (x in r)`, and every `it.hasNext()`/`it.next()` all dispatch on that real generic — exactly as `by lazy`
	// dispatches on real `kotlin.Lazy<T>` (#57). The real generic interface is used (the BCL is full of them, ilemit
	// emits the stdlib's own, and `Lazy<T>` proves a value-type arg works).
	// A custom (non-lazy) delegated property passes a `KProperty<*>` to getValue/setValue. `kotlin.reflect.KProperty`
	// is now a REAL emitted stdlib interface (klib migration, #70) — the accessor's compiler-synthesized argument
	// materializes as `kotlin.reflect.ClrPropertyStub` (a real rt-stdlib name-only impl: `.name` + empty
	// `.annotations`, never get()/set()/invoke()), and a genuine `::prop` callable reference materializes a real
	// KProperty0/KMutableProperty0/KProperty1/KMutableProperty1 implementation (kotc's `propertyRef`, a lifted
	// class like `samConversion`'s). No more `dotkt$KProperty` synthetic identity.

	/** A user/anon class's emitted name (anon "<no name provided>" -> its synthetic lifted name). */
	// A user type's .NET name = its Kotlin package projected as the .NET namespace (`alpha.Box`), so classes with the
	// same simple name in different packages don't collide in the assembly (they did — they all flattened to the root
	// namespace). NESTED types stay simple-named (their outer carries the namespace); anon/synthetic names are already
	// unique. Root-package types are unchanged (fqName has no dot), so existing code is unaffected. birType references
	// user types through here, so the def name and every reference stay consistent.
	internal fun typeName(k: IrClass): String =
		// A companion keeps a deliberately non-CLR semantic identity in BIR. CompanionRepresentationLowering consumes
		// this name before CIR and chooses the physical owner/static or singleton representation.
		anonNames[k]
		?: (if (k.isAnonymousObject) anonymousObjectNames.getValue(k).also { anonNames[k] = it } else null)
		?: classifierIds?.identity(k.classId)?.logical?.asSingleFqName()?.asString()
		?: if (k.isCompanion && k.parent is IrClass)
			typeName(k.parent as IrClass) + ".<companion:" + k.name.asString() + ">"
		else if (k.parent is IrClass) {
			val p = k.parent as IrClass
			// A companion declaration has a separate value-owner identity. Its classifier children still
			// belong to its source ClassId (A.Named.D, not A.D or A.<companion:Named>.D).
			val owner = if (p.isCompanion && p.parent is IrClass)
				typeName(p.parent as IrClass) + "." + p.name.asString()
			else typeName(p)
			owner + "." + k.name.asString()
		}
		else (k.fqNameWhenAvailable?.asString() ?: k.name.asString())

	/** Kotlin lexical owner of a type declaration, without selecting a CLR representation. */
	internal fun semanticTypeOwner(k: IrClass): String? {
		if (k.isCompanion) return null // kotlinCompanion is the complete semantic association for this declaration.
		(k.parent as? IrClass)?.let { parent ->
			if (!isExternalNetType(parent)) return typeName(parent)
		}
		// Anonymous objects and function-local classes are declarations nested in a callable/block rather than direct
		// IrClass children. Walk to their nearest class; a top-level callable is owned by its Kotlin file facade.
		if (!anonNames.containsKey(k)) return null
		var parent: Any? = k.parent
		while (parent != null) {
			when (parent) {
				is IrClass -> return typeName(parent)
				is IrFile -> return fileClassName(parent)
				is IrDeclaration -> parent = parent.parent
				else -> return fileClass
			}
		}
		return fileClass
	}

	private fun isKotlinStaticLexicalDeclaration(declaration: IrDeclaration?): Boolean = when (declaration) {
		is IrSimpleFunction -> isKotlinStaticFunction(declaration) ||
			declaration.correspondingPropertySymbol?.owner?.let(::isKotlinStaticProperty) == true
		is IrProperty -> isKotlinStaticProperty(declaration)
		is IrField -> declaration.correspondingPropertySymbol?.owner?.let(::isKotlinStaticProperty) == true
		else -> false
	}

	/**
	 * A lifted local/anonymous type declared inside a Kotlin-static class member has the class as its semantic owner,
	 * but it cannot capture that class's type parameters. Carry that negative capture fact explicitly: bir2cir will
	 * choose the non-generic physical carrier when one is required, without kotc naming or inferring a CLR owner.
	 */
	internal fun staticSemanticTypeOwner(k: IrClass): String? {
		var parent: Any? = k.parent
		while (parent != null) {
			when (parent) {
				is IrClass, is IrFile -> return null
				is IrDeclaration -> {
					if (isKotlinStaticLexicalDeclaration(parent)) return semanticOwnerName(parent)
					parent = parent.parent
				}
				else -> return null
			}
		}
		return null
	}

	/** Nearest Kotlin type declaration containing a callable-generated declaration; top-level callables use the file facade. */
	internal fun semanticOwnerName(declaration: IrDeclaration): String {
		var parent: Any? = declaration.parent
		while (parent != null) {
			when (parent) {
				is IrClass -> return typeName(parent)
				is IrFile -> return fileClassName(parent)
				is IrDeclaration -> parent = parent.parent
				else -> return fileClass
			}
		}
		return fileClass
	}

	/** A copied default lambda still has the callee as its IR parent, but its lift belongs to the use site. */
	internal fun semanticUseSiteOwnerSpec(): TypeNode {
		val semanticName = activeSemanticOwner ?: fileClass
		val declaration = activeSemanticOwnerDeclaration
		// A receiverless Kotlin static member names a nominal owner, not an
		// application of that owner's generic frame. Its method arguments still
		// ride the selected lift's typeArgs, independently of that owner.
		if (isKotlinStaticLexicalDeclaration(declaration)) return TypeNode.Fqn(semanticName)
		var parent: Any? = if (declaration is IrClass) declaration else declaration?.parent
		while (parent != null) {
			when (parent) {
				is IrClass -> {
					return if (typeName(parent) == semanticName) ownerSpec(parent, null)
					else TypeNode.Fqn(semanticName)
				}
				is IrFile -> return TypeNode.Fqn(semanticName)
				is IrDeclaration -> parent = parent.parent
				else -> return TypeNode.Fqn(semanticName)
			}
		}
		return TypeNode.Fqn(semanticName)
	}

	/** The source companion declaration, without choosing any CLR representation. */
	internal fun semanticCompanion(klass: IrClass): IrClass? =
		klass.declarations.filterIsInstance<IrClass>().firstOrNull { it.isCompanion }

	// #70: `kotlin.reflect.KProperty*` is a REAL emitted stdlib interface (KPropertyClr.kt), not a kotc synthetic —
	// `kPropertyStub`/`propertyRef` below materialize real implementations of it directly (no bir2cir-synthesized
	// type; the interface + its impls all live in the stdlib jar/ref/rt like any other real Kotlin type).

	// kotlin.CharSequence has no faithful .NET equivalent (it's a read-only INDEXED polymorphic char view — neither
	// IEnumerable<char>, char[], nor IReadOnlyList<char> fits, and String doesn't implement any of them as a common
	// supertype). So a user `class S : CharSequence` gets a synthetic monomorphized interface `dotkt$CharSequence`
	// (length getter + get(i) operator + subSequence). To pass a .NET string API, call `.toString()`.
	// #52/#68 (kotc-purity): kotc emits ONLY the plain Kotlin identity `kotlin.CharSequence` at a use site (a supertype in
	// a `class S : CharSequence`, or a CharSequence-typed param/local/return) — NO CLR synthetic name, NO `<>` marker.
	// bir2cir SUBSTITUTES `kotlin.CharSequence` -> its synthesized `dotkt_CharSequence` interface (SharedSyntheticSynthesis
	// owns the fixed-shape TYPE definition), exactly as it substitutes `kotlin.String` -> `System.String`.
	// A `kotlin.properties.Read(Write)Property<T,V>`-typed delegate is NOT monomorphized: kotc emits the REAL
	// generic stdlib interface identity (like `by lazy`'s `kotlin.Lazy<T>`), so delegate field/local types,
	// the `Delegates.observable(…)` value, and the getValue/setValue dispatch owner share one type (ilverify-clean).

	// Captured local `var`s share storage so writes, including writes through a managed reference, remain visible
	// across the capture boundary. They are represented by `dotkt$Ref<T>{ var v }`; all
	// reads/writes of such a var go through `.v`. An inline argument carries deferred shared-location facts:
	// direct invocation reads the enclosing location; materialization requires shared storage.
	// Needing shared storage is a property of the VARIABLE — mutable and captured — not of
	// the frame that happens to be emitting it. So the set is computed ONCE for the whole module ([indexModule],
	// before any file is emitted) and is IDENTITY-keyed, which makes an entry for a declaration the tree at hand never
	// mentions inert. Every emission root therefore sees the same decision for the same variable — a method body, a
	// constructor / init block, a property or static-field initializer, a member or interface accessor, a default
	// interface method, an enum-entry argument, a `@KotlinDefault` carrier — including the paths that emit ONE
	// expression in TWO frames (a same-module omitted default is emitted both as the callee's carrier and inline at
	// the caller), where a per-frame set would disagree with itself.
	internal var refCellVars: Set<IrValueDeclaration> = emptySet()
		private set

	/** Index declaration facts once, before any file is emitted. */
	internal fun indexModule(module: IrModuleFragment) {
		refCellVars = computeRefCells(module, indexModuleDeclarations(module))
		sourceLocalScopes.index(module)
	}

	/** Shared by executable projection and declaration-only stdlib row binding. */
	internal fun indexModuleDeclarations(module: IrModuleFragment): Set<IrSimpleFunction> {
		val materializedFunctions = java.util.Collections.newSetFromMap(java.util.IdentityHashMap<IrSimpleFunction, Boolean>())
		for (file in module.files) {
			val source = liftSourceCoordinate(file)
			var objectOrdinal = 0
			file.acceptChildrenVoid(object : IrVisitorVoid() {
				override fun visitElement(element: IrElement) {
					when (element) {
						// Only the defining file's declaration order determines the ordinal, even when an IR
						// declaration is shared by multiple projections.
						is IrClass -> if (element.isAnonymousObject && element.getPackageFragment() === file) {
							anonymousObjectNames.getOrPut(element) {
								"dotkt\$obj" + liftedDeclarationDigest(source, objectOrdinal++, "dotkt-anonymous-object-v1|")
							}
						}
						is IrFunctionExpression -> materializedFunctions.add(element.function)
						is IrFunctionReference -> (element.symbol.owner as? IrSimpleFunction)?.let(materializedFunctions::add)
					}
					element.acceptChildrenVoid(this)
				}
			})
		}
		return materializedFunctions
	}

	internal data class RefTypeFact(
		val name: String,
		val elem: TypeNode,
		val capturedParameters: List<org.jetbrains.kotlin.ir.declarations.IrTypeParameter>,
		val capturedDeclarations: List<kotc.bir.TypeParameterDeclaration>,
		val storageId: String,
	)
	/** identity key -> ref-cell representation facts. One entry per DISTINCT cell shape in the file. */
	internal val refTypes = LinkedHashMap<String, RefTypeFact>()
	private lateinit var refCellSource: String
	private var nextRefCellId = 0
	private val refTypeByVariable = java.util.IdentityHashMap<IrValueDeclaration, RefTypeFact>()
	private val refTypeParameterIds = java.util.IdentityHashMap<org.jetbrains.kotlin.ir.declarations.IrTypeParameter, Int>()
	internal val localFunctionOwnerByVariable = java.util.IdentityHashMap<IrValueDeclaration, String>()
	internal val localFunctionIds = java.util.IdentityHashMap<IrSimpleFunction, String>()
	// Replaying an initializer or default clones its executable bindings, not
	// the authored declaration that callable references compare.
	private val lexicalDeclarations = java.util.IdentityHashMap<IrSimpleFunction, String>()
	internal fun lexicalDeclarationId(fn: IrSimpleFunction): String =
		lexicalDeclarations.getOrPut(fn) { allocateLiftedDeclarationId() }

	/**
	 * A variable keeps its selected cell class across projections, including a
	 * default argument rendered in multiple files. Only the defining file
	 * publishes the class. Distinct variables may still share a file-local shape.
	 *
	 * The element type ALONE does not identify a cell: a type variable prints as its positional `tv`, so `T` of one
	 * class and `T` of another in the same file print identically while carrying DIFFERENT bounds. Sharing one cell
	 * between them gives it one class's bounds and instantiates it with the other's argument — rejected downstream if
	 * the bounds conflict, and a bound the argument does not satisfy if they merely differ. So the key closes over the
	 * declaration identity and bounds of every variable the element mentions. Equal bounds do not make two lexical
	 * parameters interchangeable: they can occupy different slots when captured together in a lifted class.
	 */
	internal fun refTypeName(d: IrValueDeclaration): String {
		refTypeByVariable[d]?.let { return it.name }
		return withDefaultTypeFrame(DefaultTypeFrame()) { declareRefType(d) }
	}

	private fun declareRefType(d: IrValueDeclaration): String {
		val elem = birType(d.type)
		val elemJson = elem.toJson()
		// The declaration parent, not the frame that happens to request the type, owns this fact. localFns is registered
		// before a local body is rendered, so a var declared there names the localFun id even if a nested closure is the
		// first consumer; a captured outer var keeps no such owner.
		val declaringLocalFunctionId = localFunctionOwnerByVariable[d]
		val key = elemJson + "|" + typeVarIdentityAndBoundsKey(d.type) + "|local:" + (declaringLocalFunctionId ?: "")
		refTypes[key]?.let {
			refTypeByVariable[d] = it
			return it.name
		}
		// Inline publication can bring cells from another compilation into this file.
		// An ordinal alone could bind a producer's cell to an unrelated local element type.
		val shapeId = MessageDigest.getInstance("SHA-256").digest((refCellSource + '\u0000' + key).toByteArray()).toHexString()
		val name = "dotkt\$${synthScope}\$Ref\$$shapeId\$${nextRefCellId++}"
		val parameters = ArrayList<org.jetbrains.kotlin.ir.declarations.IrTypeParameter>()
		val seen = java.util.Collections.newSetFromMap(
			java.util.IdentityHashMap<org.jetbrains.kotlin.ir.declarations.IrTypeParameter, Boolean>())
		fun collect(type: IrType) {
			(type.classifierOrNull as? org.jetbrains.kotlin.ir.symbols.IrTypeParameterSymbol)?.let { symbol ->
				if (seen.add(symbol.owner)) {
					parameters.add(symbol.owner)
					symbol.owner.superTypes.forEach(::collect)
				}
				return
			}
			(type as? org.jetbrains.kotlin.ir.types.IrSimpleType)?.arguments?.forEach {
				(it as? org.jetbrains.kotlin.ir.types.IrTypeProjection)?.type?.let(::collect)
			}
		}
		collect(d.type)
		// The registry has its own semantic captured-parameter frame. Each use below supplies the corresponding
		// arguments in THAT use's lexical frame; a later lift can rewrite them as ordinary type occurrences.
		val savedSubst = typeArgSubst.toMap()
		val fact = try {
			parameters.forEachIndexed { index, parameter -> typeArgSubst[parameter] = TypeNode.Tv("type", index) }
			RefTypeFact(name, birType(d.type), parameters, typeParameterDeclarations(parameters), allocateSourceStorageId())
		} finally {
			typeArgSubst.clear()
			typeArgSubst.putAll(savedSubst)
		}
		refTypes[key] = fact
		editOrigins?.recordCell(d, fact.storageId)
		refTypeByVariable[d] = fact
		return name
	}

	internal fun refType(d: IrValueDeclaration): TypeNode {
		val name = refTypeName(d)
		val parameters = refTypeByVariable.getValue(d).capturedParameters
		return TypeNode.Fqn(name, parameters.takeIf { it.isNotEmpty() }?.map(::implicitTypeArgument))
	}

	internal fun refTypeParameters(d: IrValueDeclaration): List<kotc.bir.TypeParameterDeclaration> {
		refTypeName(d)
		return refTypeByVariable.getValue(d).capturedDeclarations
	}

	internal fun refStorageId(d: IrValueDeclaration): String {
		refTypeName(d)
		return refTypeByVariable.getValue(d).storageId
	}

	/** A key for the declaration identity and bounds of every type variable [t] mentions; empty for a closed type. */
	private fun typeVarIdentityAndBoundsKey(t: IrType): String {
		val seen = java.util.Collections.newSetFromMap(
			java.util.IdentityHashMap<org.jetbrains.kotlin.ir.declarations.IrTypeParameter, Boolean>())
		val parts = ArrayList<String>()
		fun walk(ty: IrType) {
			(ty.classifierOrNull as? org.jetbrains.kotlin.ir.symbols.IrTypeParameterSymbol)?.let { sym ->
				if (!seen.add(sym.owner)) return
				val identity = refTypeParameterIds.getOrPut(sym.owner) { refTypeParameterIds.size }
				parts.add("$identity:" + tvOf(sym.owner).toJson() + ":" + sym.owner.superTypes.joinToString(",") { birType(it).toJson() })
				sym.owner.superTypes.forEach(::walk)
				return
			}
			(ty as? org.jetbrains.kotlin.ir.types.IrSimpleType)?.arguments?.forEach {
				(it as? org.jetbrains.kotlin.ir.types.IrTypeProjection)?.type?.let(::walk)
			}
		}
		walk(t)
		return parts.sorted().joinToString(";")
	}
	// #52 (kotc-purity): the scoped generated heap cell `{ var v }` is a CLR-representation synthetic.
	// kotc emits ONLY the FACT — a file-level `refTypes` registry (each cell's name + element TYPE identity) plus the
	// use-site `new`/`field`/`setField` on the cell. bir2cir's SharedSyntheticSynthesis assembles the actual trivial class
	// (single `v` field + its init ctor) into the file `types` from this registry. The element type is unrecoverable
	// from the use-site nodes alone (a bare `field .v` read carries no type), so the registry is the required fact.
	internal fun refTypeDeclarations(): List<kotc.bir.BirRefTypeDeclaration> = refTypes.values.map { fact ->
		kotc.bir.BirRefTypeDeclaration(fact.name, fact.elem, fact.capturedDeclarations, sourceFieldId = fact.storageId)
	}

	internal fun isRefCell(d: IrValueDeclaration) = d in refCellVars
	/** A captured value's type as held in the closure: the Ref cell for a ref-cell var, else its plain type. */
	internal fun captureFieldType(d: IrValueDeclaration): TypeNode = if (isRefCell(d)) refType(d) else birType(d.type)

	/** Materialized captures of local `var`s need shared storage, even when writes occur only in the declaring
	 *  scope or through managed references rather than IrSetValue. Inline arguments and direct local-function
	 *  captures carry deferred shared-location facts: bir2cir promotes them if materialization requires it.
	 *  Inline writes retain the existing shared-location representation; directly called non-suspend functions
	 *  carry location facts that bir2cir represents as borrowed ref parameters unless a cell is required. The
	 *  boundaries are every class (an object expression or a local class) and every function — a lambda, whose
	 *  `IrSimpleFunction` is visited as the `IrFunctionExpression`'s child, or a LOCAL `fun`, which lifts to a static
	 *  method taking its captures as BY-VALUE params and would otherwise write its own parameter and lose the update.
	 *  A class or function that captures nothing (every top-level/member one) contributes nothing, so those arms are
	 *  inert for it — but note a local class's MEMBER is a function whose capture set is non-empty; it is redundant
	 *  rather than inert, being a subset of what the enclosing class arm already contributes. */
	private fun computeRefCells(node: IrElement, materializedFunctions: Set<IrSimpleFunction>): Set<IrValueDeclaration> {
		val out = java.util.Collections.newSetFromMap(java.util.IdentityHashMap<IrValueDeclaration, Boolean>())
		val inlineArguments = java.util.Collections.newSetFromMap(java.util.IdentityHashMap<IrSimpleFunction, Boolean>())
		node.acceptChildrenVoid(object : IrVisitorVoid() {
			override fun visitElement(element: IrElement) {
				// Only inline lambda carriers have deferred captures. The inherited dispatch view can substitute
				// a type parameter with a function type, so use the same declaration as argument emission.
				if (element is IrCall && element.arguments.any { it is IrFunctionExpression }) {
					val callee = selectedCallDeclaration(element)
					if (callee.isInline) {
						callee.parameters.forEachIndexed { index, parameter ->
							if (parameter.isInlineLambdaParameter()) {
								(element.arguments.getOrNull(index) as? IrFunctionExpression)?.function?.let(inlineArguments::add)
							}
						}
					}
				}
				val caps: List<IrValueDeclaration>? = when (element) {
					is IrClass -> capturedVarsForObject(element)
					is IrSimpleFunction -> scanFunctionCaptures(element)
					else -> null
				}
				if (caps != null) {
					val deferredWrites = when {
						element !is IrSimpleFunction -> null
						element in inlineArguments -> mutatedIn(element)
						element !in materializedFunctions && !element.isSuspend -> emptySet()
						else -> null
					}
					out.addAll(caps.filter { it is IrVariable && it.isVar && (deferredWrites == null || it in deferredWrites) })
				}
				element.acceptChildrenVoid(this)
			}
		})
		return out
	}

	// CLR-bound (@ClrTypeAlias) TYPE-STRIP is bir2cir's — kotc reads NEITHER @ClrTypeAlias NOR @ClrIntrinsic.
	// A @ClrTypeAlias class/interface/primitive (kotlin.Int, kotlin.collections.List, kotlin.text.StringBuilder, …) is
	// substituted to a BCL type at every use and must NOT be emitted as a real CLR type in the rt/app build. kotc emits
	// EVERY type as ordinary Kotlin, and bir2cir's AliasHelperHoist
	// (driven by the ref.dll @ClrTypeAlias index) DROPS the alias type def (hoisting a class's rule-3 members into the
	// dotkt$ClrH_* helper; an interface/object alias is dropped with no helper). The drop is a no-op in the REFERENCE
	// build (AliasHelperHoist is skipped there), so the ref assembly keeps the pure-Kotlin @ClrTypeAlias shapes verbatim.
	fun emitFile(file: IrFile, includeMetadata: Boolean = false): kotc.bir.BirFileDeclaration? {
		fileEntry = file.fileEntry
		validateClrFieldAnnotations(file)
		validateClrClassDeclarations(file)
		// Per-FILE lifted state. One BirEmitter instance processes every file in turn, so these MUST be reset here —
		// otherwise each file's BIR accumulates the previous files' lifted lambdas/types, duplicating them into every
		// file class (e.g. App.kt's `dotkt:lambda:<n>` reappearing in ControlsKt/DslKt/…). The `dotkt$*` types are
		// de-duplicated by ilemit, but lifted generated methods are file-class methods that are NOT — so the duplication is
		// real metadata bloat and a correctness hazard.
		liftedMethods.clear(); liftedTypes.clear(); refTypes.clear()
		refTypeParameterIds.clear()
		localFunctionOwnerByVariable.clear(); localFunctionIds.clear(); localDelegates.clear()
		functionCaptures.clear()
		propertyAssociations.clear(); propertyAssociationCounter = 0
		indexLocalFunctionOwnership(file)
		// FIR metadata can publish a callable implemented by a plugin in this file.
		// Its IR body or storage must travel with it; imported stubs belong to their producer.
		fun IrDeclaration.ownsTopLevelImplementation(): Boolean = origin == IrDeclarationOrigin.DEFINED ||
			origin == IrDeclarationOrigin.VERSION_OVERLOAD_WRAPPER ||
			(origin is IrDeclarationOrigin.GeneratedByPlugin && when (this) {
				is IrSimpleFunction -> body != null
				is IrProperty -> backingField != null || getter?.body != null || setter?.body != null
				else -> false
			})
		// Compile-time kotlin.clr intrinsics are consumed at their call sites and have no physical CLR method.
		val functions = file.declarations.filterIsInstance<IrSimpleFunction>()
			.filter {
				it.ownsTopLevelImplementation() &&
					!isExternalNetType(it) &&
					it.fqNameWhenAvailable?.asString() !in CLR_COMPILE_TIME_INTRINSIC_FUNCTIONS &&
					!isStackBufferAllocation(it) &&
					!(it.fqNameWhenAvailable?.asString() == "kotlin.clr.clrEvent" &&
						it.parameters.none(::isValueParameter))
			}
		// Compile-time kotlin.clr types are BIR vocabulary or handles and have no physical CLR class.
		// @ClrTypeAlias classes (collections/StringBuilder/unsigned/primitives/String/…) are emitted here as ORDINARY
		// types; bir2cir's AliasHelperHoist drops them (and hoists a class's rule-3 members). kotc no longer strips them.
		// dll2klib-projected external .NET types (a `import P.Calc`/`P.SpanOps` host type, an inherited/implemented .NET
		// base) enter FIR through a reference KLIB with a library origin. They are REFERENCED types, never ours to
		// emit — a re-emitted stub (empty ctor / a bogus `INSTANCE` singleton) collides with the referenced type and
		// crashes ilemit (Save "not created" / newobj on a ctor-less type). So filter every type bucket to origin
		// DEFINED, exactly as `functions`/`topProps` above already exclude the external top-level MEMBERS. (@ClrTypeAlias
		// stdlib types are origin DEFINED in the stdlib build and thus kept; in an app build they come from the -classpath
		// jar and are not re-declared here at all.)
		val userDefined: (IrClass) -> Boolean = { it.origin.toString() == "DEFINED" }
		// Keep native-array declarations and their Kotlin member bodies. Whether their receivers become CLR arrays
		// and how those bodies are represented are bir2cir decisions, just like the alias-class bodies above.
		val classes = file.declarations.filterIsInstance<IrClass>().filter {
			it.kind == ClassKind.CLASS &&
				userDefined(it) &&
				it.fqNameWhenAvailable?.asString() !in CLR_COMPILE_TIME_INTRINSIC_CLASSES
		}
		// `object Foo { ... }` (non-companion) -> a singleton class with a static `INSTANCE` field; `IrGetObjectValue`
		// loads it. The shared-state-via-`object` case (feedback item 10). Companion/anonymous objects are handled
		// elsewhere; projected .NET `object`s (Math, …) are static call sites, not user singletons.
		val objects = file.declarations.filterIsInstance<IrClass>().filter { it.kind == ClassKind.OBJECT && !it.isCompanion && userDefined(it) }
		// @ClrTypeAlias interfaces (Comparable/Iterable/Collection/List/…) are emitted as ordinary interfaces; bir2cir
		// drops them (no helper for a non-class kind). At use-sites BirTypeLowering substitutes them to the BCL interface.
		val interfaces = file.declarations.filterIsInstance<IrClass>().filter { it.kind == ClassKind.INTERFACE && userDefined(it) }
		val enums = file.declarations.filterIsInstance<IrClass>().filter { it.kind == ClassKind.ENUM_CLASS && userDefined(it) }
		val annClasses = file.declarations.filterIsInstance<IrClass>().filter { it.kind == ClassKind.ANNOTATION_CLASS && userDefined(it) }
		val topProps = file.declarations.filterIsInstance<IrProperty>().filter { it.ownsTopLevelImplementation() }
		for (property in topProps) if (clrEventDelegateCall(property) != null) {
			hadError = true
			messageCollector?.report(CompilerMessageSeverity.ERROR,
				"top-level CLR event declarations are not supported; " +
					"declare the event on an instance or companion object", locationOf(property))
		}
		// A source file containing only Kotlin alias declarations still owns a metadata surface.
		if (functions.isEmpty() && classes.isEmpty() && objects.isEmpty() && interfaces.isEmpty() && enums.isEmpty() && annClasses.isEmpty() && topProps.isEmpty() && !includeMetadata)
			return null
		val className = fileClassName(file)
		fileClass = className
		liftSource = liftSourceCoordinate(file)
		liftOrdinal = 0
		refCellSource = file.packageFqName.asString() + '\u0000' + File(file.fileEntry.name).name
		// Prefer the argv form over main() when both are present in the file.
		val entry = functions.filter { fn ->
			fn.origin != IrDeclarationOrigin.VERSION_OVERLOAD_WRAPPER &&
			fn.name.asString() == "main" && fn.typeParameters.isEmpty() && fn.returnType.isUnit() &&
				(fn.parameters.isEmpty() || fn.parameters.singleOrNull()?.let { p ->
					val array = p.type as? IrSimpleType
					val element = array?.arguments?.singleOrNull() as? IrTypeProjection
					array != null && array.isBoxedArray &&
						element != null && element.variance != org.jetbrains.kotlin.types.Variance.IN_VARIANCE &&
						element.type.classFqName?.asString() == "kotlin.String"
				} == true)
		}.maxByOrNull { it.parameters.size }
		// Top-level `val`/`var` -> static fields of the file class. Although the frontend inlines reads of a `const`,
		// its declaration must still cross a DLL/KLIB boundary; preserve the Kotlin const fact so bir2cir can select a
		// CLR Literal field and dll2klib can project the public declaration for another Kotlin module.
		val statFields = topProps.mapNotNull { p ->
			val bf = p.backingField ?: return@mapNotNull null
			val init = (bf.initializer as? IrExpressionBody)?.expression?.let {
				if (p.isConst) expr(it) else sourceMarkedValue(it)
			}
			val companionReceiver = companionReceiverType(p)
			val routed = accessorRoutedTopLevelProperty(p)
			val companionFieldSurface = companionReceiver != null && !routed
			// Default field-backed companion extensions have no emitted accessor declarations. Preserve their
			// annotations and identities as separate facts for bir2cir's synthesized accessors.
			val getterExplicitName = if (companionFieldSurface) p.getter?.let { explicitClrNameValue(it) } else null
			val setterExplicitName = if (companionFieldSurface) p.setter?.let { explicitClrNameValue(it) } else null
			val getterId = if (companionFieldSurface) p.getter?.let { declarationIdForPhysicalAllocation(it) } else null
			val setterId = if (companionFieldSurface) p.setter?.let { declarationIdForPhysicalAllocation(it) } else null
			// A val, or a var whose setter is more restricted than the property, has a read-only projected field
			// surface. An internal property's ordinary internal setter does not change its source mutability.
			val readOnly = true.takeIf { !p.isVar || (p.setter != null && visOf(p.setter!!) != visOf(p)) }
			// Delegated storage has the provider type, not the public value type. Its surface is the generated accessor.
			// Every other field retains the source declaration's visibility; omitting it means public in BIR/CIR and would
			// leak a private/internal top-level const into both the CLR surface and the reconstructed reference KLIB.
			// An accessor-owned top-level surface keeps its field as private implementation storage. Calls on both
			// accessor roles are routed through the complete method surface emitted below.
			val v = if (p.isDelegated || routed) "private" else visOf(p)
			val attrs = sourceAttributes(if (routed) bf.annotations else bf.annotations + propertyBindingAnnotations(p))
			val annotationGetter = annotatedBackingGetter(p, routed, attrs)
			val fieldDeclaration = if (!routed && !p.isDelegated && companionReceiver == null && v != "private") storageDeclarationId(p, "property") else null
			BirFieldDeclaration(bf.name.asString(), birType(bf.type), isStatic = true,
				sourceFieldId = sourceFieldId(bf),
				declarationId = fieldDeclaration,
				executableFieldId = if (fieldDeclaration == null) executableStorageId(bf) else null,
				init = init?.let { BirField.Value(it) } ?: BirField.Null, isConst = true.takeIf { p.isConst },
				vis = v.takeUnless { it == "public" }, readOnly = readOnly,
				isLateinit = true.takeIf { p.isLateinit }, lateinitDeclarationId = if (p.isLateinit) declarationId(p.getter!!) else null,
				isVolatile = true.takeIf { isVolatile(p) }, attrs = attrs,
				ctxFnType = fieldContextFunctionCount(p),
				annotationBackingGetter = annotationGetter,
				annotationBackingRole = annotationGetter?.let { if (p.isDelegated) "delegate" else "field" },
				companionReceiver = companionReceiver, companionMemberKind = companionReceiver?.let { if (routed) "storage" else "field" },
				companionSourceName = companionReceiver?.let { p.name.asString() },
				propertyAssociation = companionReceiver?.let { propertyAssociation(p) },
				companionPropertyMutable = p.isVar.takeIf { companionFieldSurface },
				companionStorageReadOnly = companionReceiver?.let { !p.isVar || p.isDelegated },
				companionSetterVisibility = if (companionFieldSurface && p.isVar) p.setter?.let { visOf(it) } ?: visOf(p) else null,
				companionGetterExplicitClrName = getterExplicitName, companionSetterExplicitClrName = setterExplicitName,
				companionGetterDeclarationId = getterId, companionSetterDeclarationId = setterId,
				companionPropertyAttrs = if (companionFieldSurface) sourceAttributes(p.annotations).takeIf { it.isNotEmpty() } else null)
		}
		// Preserve every companion as a separate semantic declaration. Must run BEFORE body emission so every value/type
		// use resolves to the same representation-neutral identity.
		val semanticCompanions = (classes + objects + interfaces + enums + annClasses)
			.flatMap { listOf(it) + nestedClasses(it) + nestedObjects(it) + nestedInterfaces(it) + nestedEnums(it) + nestedAnnotationClasses(it) }
			.mapNotNull { semanticCompanion(it) }.distinct()
		// Emit functions and types first (this lifts lambdas into liftedMethods/liftedTypes), then append them.
		val fnMethods = functions.map { fn ->
			val method = sourceMethod(fn, static = true)
			when {
				stdlibBuiltInRoles?.arrayFactories?.contains(fn.symbol) == true -> method.copy(stdlibFactory = "arrayOf")
				fn === entry -> method.copy(entryPoint = true)
				else -> method
			}
		}
		// A top-level property's get_/set_<name> as STATIC methods (the receiver, if any, rides `__self`) — emitted
			// for a NO-backing-field property (an EXTENSION property `val T.p`, or a computed `val p get() = …`) and for
			// every role of a backing-field property once EITHER role is custom. A partial custom `var` must expose both
			// get and set MethodSemantics so its mutability survives DLL -> KLIB projection; the default half is therefore
			// emitted as an accessor too, and all same-module uses route through this complete surface.
			val topPropAccessors = topProps.flatMap { p ->
				val accessorSurface = accessorRoutedTopLevelProperty(p)
				listOfNotNull(
					p.getter?.takeIf { accessorSurface }?.let { sourceTopLevelAccessor(it, p.name.asString(), true) },
					p.setter?.takeIf { accessorSurface }?.let { sourceTopLevelAccessor(it, p.name.asString(), false) })
			}
		// Every emitted top-level accessor has an explicit property association. The CLR Property row may be
		// getter-only or setter-only when the other access uses direct field storage; MethodSemantics, rather than the
		// accessor's eventual physical name, is the authoritative reverse-projection edge for dll2klib.
			val topPropRecords = topProps.filter { p -> accessorRoutedTopLevelProperty(p) }
				.map { p -> sourcePropertyDeclaration(p, p.setter != null) }
		// Basic enums -> real CLR enums (int-backed, for .NET interop); rich enums -> plain singleton classes.
		val (richEnums, basicEnums) = enums.partition { isRichEnum(it) }
		// Nested (non-inner) classes -> flattened to top-level synthetic types (they keep their real name, so
		// `new Nested(...)` and field ownerTypes resolve). `inner` classes need outer-`this` capture (deferred).
		val nestedParents = classes + interfaces + objects + enums + annClasses
		val nested = nestedParents.flatMap { nestedClasses(it) }
		val nestedObjects = nestedParents.flatMap { nestedObjects(it) }
		val nestedEnums = nestedParents.flatMap { nestedEnums(it) }
		val nestedAnnotations = nestedParents.flatMap { nestedAnnotationClasses(it) }
		val (nestedRichEnums, nestedBasicEnums) = nestedEnums.partition { isRichEnum(it) }
		// `inner class`es flatten to top-level types that capture the enclosing instance (`__outer`).
		val inners = nestedParents.flatMap { innerClasses(it) }
		// Nested interfaces (recursively, inside classes/interfaces/objects) -> real nested types so a `TimeSource.WithComparableMarks` supertype resolves.
		val nestedIfaces = nestedParents.flatMap { nestedInterfaces(it) }
		val typeDefs = (basicEnums + nestedBasicEnums).map { sourceEnumDefinition(it) } +
			(interfaces + nestedIfaces).map { iface ->
				val definition = sourceInterfaceDefinition(iface)
				stdlibBuiltInRoles?.classifiers?.get(iface.symbol)?.let { definition.copy(stdlibType = it) } ?: definition
			} +
			classes.map { klass ->
				val definition = sourceClassDefinition(klass)
				stdlibBuiltInRoles?.classifiers?.get(klass.symbol)?.let { definition.copy(stdlibType = it) } ?: definition
			} + (objects + nestedObjects).map { sourceClassDefinition(it, isObject = true) } +
			nested.map { sourceClassDefinition(it) } + inners.map { sourceInnerClassDefinition(it) } +
			semanticCompanions.map { sourceClassDefinition(it, isObject = true) } +
			(richEnums + nestedRichEnums).flatMap { sourceRichEnumDefinitions(it) } +
			(annClasses + nestedAnnotations).map { sourceAnnotationDefinition(it) }
		val methods = fnMethods + topPropAccessors + liftedMethods
		// #52 (kotc-purity): the CLR-representation synthetic TYPE definitions are no longer synthesized here — kotc emits
		// only the FACTS. bir2cir owns the type synthesis: SharedSyntheticSynthesis builds the fixed-shape
		// `dotkt$CharSequence` interface from its use-site identity and each generated ref cell from the `refTypes`
		// registry below; ClosureSynthesis builds each capturing
		// closure class from the `synthClass` fact on its `newClosure` node. The CLR-bound (@ClrTypeAlias) classes are
		// already in `typeDefs` (they flow through `classes` like any other type — kotc no longer strips them); bir2cir's
		// AliasHelperHoist drops each alias type def and, for a class, hoists its rule-3 members into the helper.
		// Anonymous classes are lifted once by IR declaration. Other generated
		// definitions can still repeat; only collapse structurally identical graphs.
		val types = (typeDefs + liftedTypes).distinct()
		return kotc.bir.BirFileDeclaration(className, statFields, methods, topPropRecords, types,
			refTypeDeclarations(), declarationAssembly = declarationModule)
	}

	/** Emit a flattened `inner class`: it captures the enclosing instance as a leading `__outer` ctor param/field. */
	/**
	 * The type parameters an `inner class` inherits from its enclosing class(es). A Kotlin `inner class` (e.g.
	 * `AbstractList<E>.IteratorImpl : Iterator<E>`) references the enclosing `E` but declares no own param. Reflection.Emit
	 * does NOT auto-inherit an enclosing type's generic params into a nested type, so emitting `IteratorImpl` with arity 0
	 * while its signatures reference the enclosing `E` (encoded as `VAR 0`) produces malformed metadata ("incorrect format",
	 * only caught at full-type-load batch validation). The Kotlin->CLR lowering is to RE-DECLARE the enclosing params on the
	 * inner class (own generic context) and reference it WITH those args — `IteratorImpl[gp:E]` — at every use site (the
	 * enclosing params are in scope wherever an inner class is referenced, since it captures the enclosing instance). This is
	 * a relationship-layer lowering (eventual home: bir2cir); it lives here for now alongside the other kotc-side
	 * lowerings (Unit->void, star-projection->object).
	 */




	/**
	 * A lambda -> a delegate. Non-capturing lambdas lift to a static method (`newDelegate`); capturing
	 * lambdas synthesize a closure class (fields = captured vars, instance `invoke` method) (`newClosure`).
	 */


	/** A `throw`-able exception construction node: a plain `new <KotlinExceptionFQN>(msg?)` on the PURE-KOTLIN
	 *  exception class (`kotlin.IllegalArgumentException` / `kotlin.IllegalStateException` / …). kotc names NO
	 *  `System.*` CLR exception type. In the stdlib source this producer selects the Kotlin declaration;
	 *  otherwise it names the stdlib classifier for bir2cir to realize the runtime construction.
	 *  A null [message] selects the no-arg constructor, not a null string argument. */
	internal fun newExc(type: String, message: String?): BirNew =
		exceptionConstruction(compilerStdlibType(type), message) { parameters -> stdlibConstructorId(type, parameters) }

	internal fun throwExpr(exc: kotc.bir.BirExpression): kotc.bir.BirExpression = kotc.bir.BirThrowExpression(value = exc)


	// kotc emits ONLY the faithful op + faithful operand expression nodes — no cast-stripped static-TYPE HINTS
	// (stripImplicit/stripCast); bir2cir recovers each operand's static type structurally from the emitted node
	// and selected declaration's type — the single uniform source for the
	// collection/float/toString/nullable Kotlin-semantic recognition (those helpers live in bir2cir).

}
