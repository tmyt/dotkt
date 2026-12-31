package kotc.backend

import kotc.bir.*
import org.jetbrains.kotlin.backend.common.collectTailRecursionCalls
import org.jetbrains.kotlin.descriptors.ClassKind
import org.jetbrains.kotlin.descriptors.Modality
import org.jetbrains.kotlin.descriptors.Visibilities
import org.jetbrains.kotlin.ir.declarations.IrDeclarationWithVisibility
import org.jetbrains.kotlin.ir.declarations.IrAnonymousInitializer
import org.jetbrains.kotlin.ir.declarations.IrClass
import org.jetbrains.kotlin.ir.declarations.IrDeclarationOrigin
import org.jetbrains.kotlin.ir.declarations.IrConstructor
import org.jetbrains.kotlin.ir.declarations.IrFile
import org.jetbrains.kotlin.ir.declarations.IrParameterKind
import org.jetbrains.kotlin.ir.declarations.IrField
import org.jetbrains.kotlin.ir.declarations.IrProperty
import org.jetbrains.kotlin.ir.declarations.IrSimpleFunction
import org.jetbrains.kotlin.ir.declarations.IrVariable
import org.jetbrains.kotlin.ir.expressions.IrBlock
import org.jetbrains.kotlin.ir.expressions.IrBlockBody
import org.jetbrains.kotlin.ir.expressions.IrCall
import org.jetbrains.kotlin.ir.expressions.IrConst
import org.jetbrains.kotlin.ir.expressions.IrConstructorCall
import org.jetbrains.kotlin.ir.expressions.IrFunctionAccessExpression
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
import org.jetbrains.kotlin.ir.expressions.IrWhileLoop
import org.jetbrains.kotlin.ir.expressions.IrBreak
import org.jetbrains.kotlin.ir.expressions.IrContinue
import org.jetbrains.kotlin.ir.expressions.IrStatementOrigin
import org.jetbrains.kotlin.ir.util.classId
import org.jetbrains.kotlin.ir.util.fqNameWhenAvailable
import org.jetbrains.kotlin.ir.util.isAnonymousObject
import org.jetbrains.kotlin.ir.declarations.IrTypeParameter
import org.jetbrains.kotlin.ir.symbols.IrClassSymbol
import org.jetbrains.kotlin.ir.symbols.IrTypeParameterSymbol
import org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI
import org.jetbrains.kotlin.ir.types.IrType
import org.jetbrains.kotlin.ir.types.classFqName
import org.jetbrains.kotlin.ir.types.classOrNull
import org.jetbrains.kotlin.ir.types.classifierOrNull
import org.jetbrains.kotlin.ir.types.defaultType
import org.jetbrains.kotlin.ir.types.isUnit
import org.jetbrains.kotlin.ir.types.isMarkedNullable
import org.jetbrains.kotlin.ir.types.isBoxedArray
import org.jetbrains.kotlin.ir.types.isPrimitiveType
import org.jetbrains.kotlin.ir.types.isUnsignedType
import org.jetbrains.kotlin.ir.util.isPrimitiveArray
import org.jetbrains.kotlin.ir.util.isUnsignedArray
import org.jetbrains.kotlin.ir.util.defaultType
import org.jetbrains.kotlin.ir.types.makeNotNull
import org.jetbrains.kotlin.ir.util.fqNameWhenAvailable
import org.jetbrains.kotlin.ir.IrFileEntry
import org.jetbrains.kotlin.cli.common.messages.MessageCollector
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageLocation
import org.jetbrains.kotlin.name.StandardClassIds
import java.io.File

// A lifted callable and its delegate belong to the lexical use site, even
// when no receiver is captured. Its body may access a private nested type.
private fun BirEmitter.liftedFunction(
	lift: BirEmitter.LiftedCallable, typeParameters: List<IrTypeParameter>, params: List<BirParameter>,
	ret: TypeNode, body: List<BirStatement>, semanticOwner: String = activeSemanticOwner ?: fileClass,
): BirFunctionDeclaration = BirFunctionDeclaration(name = lift.name, declarationId = lift.declarationId,
	generated = true, payloadLift = true, isStatic = true, isOverride = false, isVirtual = false,
	typeParams = typeParameterDeclarations(typeParameters).takeIf { typeParameters.isNotEmpty() },
	params = params, ret = ret, body = body, semanticOwner = semanticOwner)

private fun BirEmitter.liftedDelegate(
	lift: BirEmitter.LiftedCallable, functionType: TypeNode, typeArguments: List<TypeNode>?, owner: TypeNode = semanticUseSiteOwnerSpec(),
): BirNewDelegate = BirNewDelegate(lift.name, functionType, typeArgs = typeArguments,
	calleeOwner = owner, declarationId = lift.declarationId)

/**
 * Collect the lexical type parameters used by a lifted declaration's signatures, captures, and body operands.
 * A same-module default is rendered in its caller's type scope: collect dependencies after that substitution,
 * just as birType renders the body, so the declaration and its construction edge describe the same frame.
 */
internal fun BirEmitter.freeTypeParams(types: List<IrType>): List<IrTypeParameter> =
	typeParameterDependencies(types, defaultTypeFrame)

private fun typeParameterDependencies(types: List<IrType>, frame: DefaultTypeFrame): List<IrTypeParameter> {
	val acc = LinkedHashSet<org.jetbrains.kotlin.ir.declarations.IrTypeParameter>()
	fun walk(type: IrType, frame: DefaultTypeFrame) {
		fun walkClosed(t: IrType) {
			(t.classifierOrNull as? IrTypeParameterSymbol)?.let {
				// Bounds can introduce further dependencies, in the frame belonging to that declaration.
				if (acc.add(it.owner)) {
					val boundsFrame = frame.boundsFrame(it.owner)
					it.owner.superTypes.forEach { bound -> walk(bound, boundsFrame) }
				}
			}
			if (t is IrSimpleType) t.arguments.forEach { (it as? IrTypeProjection)?.type?.let(::walkClosed) }
		}
		walkClosed(frame.values?.invoke(type) ?: type)
	}
	types.forEach { walk(it, frame) }
	return acc.toList()
}

/** Type arguments supplied when a synthetic declaration is materialized in the current lexical frame. An enclosing
 * lift may already have rebound the source parameter into its own class/method frame; bypassing that substitution
 * resurrects the old lexical token and leaves the construction naming a generic parameter that is no longer in scope. */
internal fun BirEmitter.liftedTypeArguments(parameters: List<IrTypeParameter>): List<TypeNode>? =
	parameters.takeIf { it.isNotEmpty() }?.map { currentTypeParameter(it) }

/** Render a synthetic METHOD declaration in the fresh dense generic frame that declaration owns. The construction
 * edge is rendered before entering this helper via [liftedTypeArguments]; definition-side signatures, bodies, and
 * constraints must all be rendered inside it so no token from the enclosing type/method frame leaks into the lift. */
private inline fun <T> BirEmitter.withLiftedMethodFrame(
	parameters: List<IrTypeParameter>,
	block: () -> T,
): T {
	val saved = parameters.associateWith { typeArgSubst[it] }
	val origins = parameters.map { it.declaringSlot() }
	require(origins.distinct().size == origins.size) {
		"lifted method generic frame contains duplicate lexical type-parameter identities"
	}
	val savedOrigins = origins.associateWith { liftedTypeArgSubst[it] }
	parameters.forEachIndexed { index, parameter -> typeArgSubst[parameter] = TypeNode.Tv("method", index) }
	origins.forEachIndexed { index, origin -> liftedTypeArgSubst[origin] = TypeNode.Tv("method", index) }
	return try {
		block()
	} finally {
		parameters.forEach { parameter ->
			val previous = saved[parameter]
			if (previous != null) typeArgSubst[parameter] = previous else typeArgSubst.remove(parameter)
		}
		origins.forEach { origin ->
			val previous = savedOrigins[origin]
			if (previous != null) liftedTypeArgSubst[origin] = previous else liftedTypeArgSubst.remove(origin)
		}
	}
}

/** Close a lexical local declaration's re-declared type-parameter vector at one use site. Parameters owned by the
 * local function use the frontend-resolved type arguments from that call/reference; enclosing parameters retain
 * their current lexical substitution. The vector stays aligned with [BirEmitter.LocalFunctionFact.typeParams]. */
internal fun BirEmitter.localFunctionTypeArgs(
	fact: BirEmitter.LocalFunctionFact,
	function: IrSimpleFunction,
	resolved: List<IrType?>,
): List<TypeNode> = fact.typeParams.map { parameter ->
	val own = function.typeParameters.indexOfFirst { it === parameter }
	if (own >= 0) resolved.getOrNull(own)?.let { birType(it) }
		?: (typeArgSubst[parameter] ?: tvOf(parameter))
	else typeArgSubst[parameter] ?: tvOf(parameter)
}

/** Type operands used in a body, including the arguments needed to construct nested lambdas
 *  and call selected local declarations.
 *  Keep these in their authored IR frame until the caller applies [freeTypeParams]; a default's
 *  substitution can permute type variables and must apply only once. A local declaration's type
 *  alone is not an operand, but can be needed when constructing a lambda that captures that local. */
internal fun BirEmitter.bodyTypeOperands(fn: org.jetbrains.kotlin.ir.declarations.IrFunction): List<IrType> =
	bodyTypeOperands(fn, LocalOperandScan().also { it.active.add(fn) })

private class LocalOperandScan {
	val active = newCycleGuard()
	val lexicalOperands = java.util.IdentityHashMap<IrSimpleFunction, List<IrType>>()
	var cutEdges = 0
}

private fun BirEmitter.bodyTypeOperands(
	fn: org.jetbrains.kotlin.ir.declarations.IrFunction,
	scan: LocalOperandScan,
): List<IrType> {
	val out = ArrayList<IrType>()
	val scannedAccessors = newCycleGuard()
	val scannedLocals = newCycleGuard()
	fun collectLocalOperands(target: IrSimpleFunction?) {
		if (target == null || target === fn || !isLocalDeclaration(target) || !scannedLocals.add(target)) return
		scan.lexicalOperands[target]?.let { out.addAll(it); return }
		if (!scan.active.add(target)) {
			scan.cutEdges++
			return
		}
		val cutEdges = scan.cutEdges
		try {
			// The selected declaration's own parameters are supplied by the explicit IR type
			// arguments. Its lexical ones are extra arguments on the local call/reference edge.
			val operands = localFunctionTypeOperands(target, capturedVars(target), bodyTypeOperands(target, scan))
			val authored = typeParameterDependencies(operands, DefaultTypeFrame())
			val lexical = authored.filter { it.parent !== target }.map { it.symbol.defaultType }
			out.addAll(lexical)
			// A completed subgraph can be reused along multiple selected edges. Do not
			// memoize a partial result that omitted an ancestor currently being visited.
			if (cutEdges == scan.cutEdges) scan.lexicalOperands[target] = lexical
		} finally {
			scan.active.remove(target)
		}
	}
	fn.body?.acceptVoid(object : IrVisitorVoid() {
		override fun visitElement(element: org.jetbrains.kotlin.ir.IrElement) {
			if (element is IrFunctionExpression) {
				// The lambda owns its body, but its construction here must supply its free type arguments.
				val nested = element.function
				nested.parameters.mapTo(out) { it.type }
				out.add(nested.returnType)
				capturedVars(nested).mapTo(out) { it.type }
				nested.body?.acceptVoid(this)
				return
			}
			// Named functions have separate declaration and call-site operand frames.
			// Constructing a local class uses its captured type parameters even
			// when the enclosing lambda's signature and value captures do not.
			if (element is IrClass) {
				if (!scan.active.add(element)) { scan.cutEdges++; return }
				try {
					val frame = liftedClassFrame(element, capturedVarsForObject(element)) { bodyTypeOperands(it, scan) }
					frame.parameters.mapTo(out) { it.symbol.defaultType }
				} finally { scan.active.remove(element) }
				return
			}
			if (element is org.jetbrains.kotlin.ir.declarations.IrFunction) return
			when (element) {
				is IrTypeOperatorCall -> out.add(element.typeOperand)
				is IrClassReference -> out.add(element.classType)
				// The adapter can use a type argument absent from the containing lambda's signature and captures.
				is IrFunctionReference -> {
					out.add(element.type)
					val target = element.symbol.owner as? IrSimpleFunction
					if (target != null && isLocalDeclaration(target)) {
						out.addAll(element.typeArguments.filterNotNull())
						collectLocalOperands(target)
					}
				}
				is IrFunctionAccessExpression -> {
					out.addAll(element.typeArguments.filterNotNull())
					if (element is IrConstructorCall) element.constructedOwnerFrame()?.let(out::add)
					if (element is IrCall) {
						val accessor = element.symbol.owner
						if (accessor in localDelegates) {
							if (scannedAccessors.add(accessor)) {
								if (scan.active.add(accessor)) {
									try { accessor.body?.acceptVoid(this) }
									finally { scan.active.remove(accessor) }
								} else scan.cutEdges++
							}
						} else if (isLocalDeclaration(accessor)) {
							collectLocalOperands(accessor)
							// The call has no child for an omitted argument. Its selected
							// local declaration supplies that expression at the call site.
							accessor.parameters.forEachIndexed { index, parameter ->
								if (!isValueParameter(parameter) || element.arguments.getOrNull(index) != null)
									return@forEachIndexed
								val default = parameter.defaultValue?.expression ?: return@forEachIndexed
								if (!scan.active.add(default)) {
									scan.cutEdges++
									return@forEachIndexed
								}
								try {
									val first = out.size
									default.acceptVoid(this)
									if (out.size != first) {
										val substitution = callSiteSubstitutor(element, accessor, allowCapturedArguments = true)
										if (substitution != null)
											for (i in first until out.size) out[i] = substitution.substitute(out[i])
									}
								} finally {
									scan.active.remove(default)
								}
							}
						}
					}
				}
				else -> {}
			}
			element.acceptChildrenVoid(this)
		}
	})
	return out
}

private fun BirEmitter.localFunctionTypeOperands(
	fn: IrSimpleFunction, captures: List<IrValueDeclaration>, body: List<IrType>,
): List<IrType> = captures.map { it.type } + localFunctionOwnParams(fn).map { it.type } + fn.returnType + body

// A suspend literal evaluated as a value owns its selected extension receiver.
// Inline argument carriers have no such value, even if later represented by a
// callable. A reference or adapter forwards a call under the caller's protocol.
@OptIn(UnsafeDuringIrConstructionAPI::class)
private fun BirEmitter.restrictedSuspendLiteral(fn: IrSimpleFunction): Boolean? {
	val seen = java.util.Collections.newSetFromMap(java.util.IdentityHashMap<IrClassSymbol, Boolean>())
	fun restricted(type: IrType): Boolean {
		// Kotlin selects the receiver's class, not a type parameter's upper bounds.
		val classifier = type.classOrNull ?: return false
		if (!seen.add(classifier)) return false
		return classifier.owner.annotations.any { annotation ->
			annotation.type.classOrNull?.owner?.let {
				isStdlibClassifier(it, StandardClassIds.Annotations.RestrictsSuspension)
			} == true
		} || classifier.owner.superTypes.any(::restricted)
	}
	return true.takeIf { extensionReceiverParam(fn)?.type?.let(::restricted) == true }
}

/**
 * A suspend lambda literal or FIR callable-reference adapter -> `newSuspendLambda`.
 * Emits ONLY pure Kotlin facts — captures, own params, result type, enclosing type-param names, and the body EXACTLY
 * as a suspend-fun body (its suspend calls already carry `"suspendCall":true`). bir2cir builds the `ContinuationImpl`
 * state machine (create/invokeSuspend/resume) from these; kotc bakes no coroutine ABI. Emits the pure facts for
 * ANY arity N — bir2cir's SuspendLambda create() protocol covers 0/1 (fixed create() slots) and >= 2 (the general
 * create(args, completion) slot); kotc no longer gates on arity.
 * Restricted-suspension builder lambdas (`@RestrictsSuspension` on the extension-receiver scope, e.g.
 * `sequence { }`/`iterator { }`'s `SequenceScope`) flow through this path too — kotc records the
 * receiver's restriction, and bir2cir selects the physical base. kotc has no `sequence`/`yield` knowledge.
 * Each non-receiver capture declares an independent local binding in the resumed body. bir2cir maps that
 * binding to the state machine's selected field; the descriptor name is for the field, not local selection.
 * The positional `capValues` operands execute in the enclosing frame, which also supplies the construction's
 * type arguments independently of the state machine's declaration frame.
 */
private fun BirEmitter.suspendLambda(
	fn: IrSimpleFunction, functionType: TypeNode.Fn = funcTypeOf(fn),
	bound: Map<IrValueParameter, IrExpression> = emptyMap(),
	restrictedSuspension: Boolean? = null,
): BirNewSuspendLambda {
	// Own params in delegate order (contexts, extension receiver, then regulars) — matches lambdaParameters + bir2cir's
	// create() views (arity 0/1 = fixed create() slots, arity >= 2 = create(args, completion)). arity = the count.
	val ownParams = orderedLambdaParams(fn).filterNot { it in bound }
	// Evaluate actual capture operands in the enclosing projection, before
	// declaring any of the new state machine's own bindings.
	val captures = bound.keys.toList() + capturedVars(fn)
	val capValueSlots = captures.map { d ->
		(d as? IrValueParameter)?.let { bound[it] }?.let(::expr) ?: capValueExpr(d)
	}
	return withLocalBindingFrame {
		// Invoke slots are declarations, not source names. In particular, distinct discarded
		// parameters can have identical IR names but require different state-machine fields.
		bindSuspendParameters(ownParams)
		// A callable adapter's bound receivers are construction operands, not invoke
		// parameters. Its body may also use captures of the referenced local function.
		// Choose names for the eventual fields and independent binding handles
		// for the body. The receiver role is explicit, not a field spelling.
		val outerCapture = captures.firstOrNull {
			it is IrValueParameter && it !in bound && isDispatchReceiverDeclaration(it)
		}
		val capturePairs = uniqueCaptureNames(captures, ownParams.mapTo(HashSet()) { localBinding(it).displayName }, alwaysPrefix = true)
			.map { (declaration, name) -> declaration to BirLocalSlot(name) }
		val captureDescriptors = capturePairs.map { (d, slot) ->
			BirCaptureDescriptor(slot.displayName, captureFieldType(d),
				binding = slot.binding.takeUnless { d === outerCapture }, outer = true.takeIf { d === outerCapture })
		}
		// capValues executes in the enclosing frame. The descriptor declares
		// the independent handle selected by reads in the resumed body.
		val parameters = bindLambdaParameters(ownParams).map { it.lambdaParameter() }
		val resultType = birType(fn.returnType)
		// Enclosing generic type params referenced by the SM (captures/params/return/body operands) -> open SM
		// instantiation. Declaration facts and construction arguments remain distinct frames.
		val freeTps = freeTypeParams(captures.map { it.type } + fn.parameters.map { it.type } + listOf(fn.returnType) + bodyTypeOperands(fn))
			.sortedWith(compareBy<IrTypeParameter>(
				{ if (tvOf(it).scope == "type") 0 else 1 },
				{ tvOf(it).i },
			))
		// One declaration frame carries names, variance, reification and bounds together.
		// The construction's typeArgs below belongs to the enclosing use-site frame.
		val typeParameters = typeParameterDeclarations(freeTps)
		val typeArguments = liftedTypeArguments(freeTps)
		// The body selects each capture's new binding, or the dedicated this
		// operand for dispatch. Keep the enclosing operands out of this frame.
		val shadowCap = java.util.IdentityHashMap<IrValueDeclaration, SelectedValueBinding?>()
		for ((d, binding) in capturePairs) {
			shadowCap[d] = captureSubst[d]
			val isOuterReceiver = d === outerCapture
			captureSubst[d] = if (isOuterReceiver)
				// The body spelling is owner-relative, but its exact static type is already known here. Carry that frontend
				// fact on the value node so a later inline splice can move it into an array operation without asking
				// bir2cir to reconstruct which receiver frame the bare `this` originally denoted (#558).
				SelectedValueBinding.CaptureOrReceiver(kotc.bir.BirThis(sty = birType(d.type)))
			else
				SelectedValueBinding.CapturedLocal(binding)
		}
		// The extension receiver is already bound as an invoke parameter. A
		// bare this in the body can only denote the captured dispatch receiver.
		val body = try {
			withFreshLambdaLocalFunctionIds(fn) { sourceBodyStatements(fn.body) }
		} finally {
			shadowCap.forEach { (d, prev) -> if (prev != null) captureSubst[d] = prev else captureSubst.remove(d) }
		}
		BirNewSuspendLambda(arity = ownParams.size, restrictedSuspension = restrictedSuspension, captures = captureDescriptors,
			capValues = capValueSlots, params = parameters, suspendRet = resultType,
			typeParams = typeParameters, typeArgs = typeArguments, body = body, funcType = functionType)
	}
}

/** Every emitted lambda/adapter body is a distinct BIR declaration projection, even when the frontend reuses the
 * same IR function for a default carrier and its in-module executable form. Give local declarations in that body a
 * fresh identity as one atomic projection; callers still supply the surrounding capture/parameter substitutions. */
private inline fun <T> BirEmitter.withFreshLambdaLocalFunctionIds(fn: IrSimpleFunction, block: () -> T): T =
	fn.body?.let { withClonedLocalFunctionIds(it, block) } ?: block()

internal fun BirEmitter.lambda(node: IrFunctionExpression): BirExpression {
	val fn = node.function
	// A `suspend` lambda LITERAL -> a `newSuspendLambda` node: bir2cir turns it into a SuspendLambda state machine
	// (app-build only; the SM's create/resume protocol makes `blockOn { ... }` run). kotc emits only the pure FACTS
	// (captures/params/body-with-suspendCall-tags); the SM lowering is downstream. Any arity N flows through
	// suspendLambda now; restricted-suspension builders (sequence{}/iterator{}) go through it too — bir2cir gives
	// them the RestrictedSuspendLambda base.
	if (fn.isSuspend) return suspendLambda(fn, restrictedSuspension = restrictedSuspendLiteral(fn))
	val ftype = funcTypeOf(fn)
	val captures = capturedVars(fn)
	if (captures.isEmpty()) {
		val lift = allocateLiftedCallable("lambda")
		val freeTps = freeTypeParams(fn.parameters.map { it.type } + listOf(fn.returnType) + bodyTypeOperands(fn))
		val typeArgs = liftedTypeArguments(freeTps)
		val semanticOwner = activeSemanticOwner ?: fileClass
		val declaration = withLiftedMethodFrame(freeTps) { withLocalBindingFrame {
			bindLambdaReceiver(fn)
			val parameters = bindLambdaParameters(fn.parameters)
			val body = withFreshLambdaLocalFunctionIds(fn) {
				sourceBodyStatements(fn.body)
			}
			// The frontend may represent a non-capturing lambda as a file-level helper, but its declaration still belongs
			// to the surrounding Kotlin type. Preserve that owner explicitly: bir2cir decides whether/how it nests the
			// helper, and nested declarations created in this body retain the owner's generic frame and constraints.
			liftedFunction(lift, freeTps, parameters.map { it.methodParameter() },
				birType(fn.returnType), body, semanticOwner)
		} }
		liftedMethods.add(declaration)
		editOrigins?.recordLifted(fn, declaration.declarationId)
		return liftedDelegate(lift, ftype, typeArgs, semanticUseSiteOwnerSpec())
	}
	return capturingClosure(fn, ftype, captures, fn.parameters)
}

/** The same closure environment serves a lambda and the frontend's callable-reference adapter.
 * Bound operands are evaluated once at construction; lexical captures include any local callee's
 * dependencies and the free values of omitted defaults. Neither is an invoke parameter. */
private fun BirEmitter.capturingClosure(
	fn: IrSimpleFunction, ftype: TypeNode.Fn, captures: List<IrValueDeclaration>,
	invokeDecls: List<IrValueParameter>,
	bound: Map<IrValueParameter, IrExpression> = emptyMap(),
): BirNewClosure {
	val ret = birType(fn.returnType)
	val cname = "dotkt\$${synthScope}\$Closure${closureCounter++}"
	val capPairs = uniqueCaptureNames(captures)
	val freeTps = freeTypeParams(captures.map { it.type } + fn.parameters.map { it.type } + listOf(fn.returnType) + bodyTypeOperands(fn))
	val typeArgs = liftedTypeArguments(freeTps)
	val captureOwner = TypeNode.Fqn(cname, typeArgs)
	val fields = capPairs.map { (decl, name) ->
		closureCaptureStorage(name, captureFieldType(decl), outer = true.takeIf { decl !in bound && isExactOuterDeclaration(decl) })
	}
	// Save any prior substitution for each captured decl so the OUTER binding (e.g. an intrinsic block's `c`
	// bound to the coroutine's own continuation) is restored after the body — not blown away — so the capture
	// VALUE (capValueExpr below) is still evaluated correctly in the enclosing context.
	val savedSubst = capPairs.associate { (decl, _) -> decl to captureSubst[decl] }
	capPairs.zip(fields).forEach { (capture, field) ->
		captureSubst[capture.first] = SelectedValueBinding.CaptureOrReceiver(field.readClosureCapture(captureOwner))
	}
	val (invokeParams, body) = withLocalBindingFrame {
		if (extensionReceiverParam(fn) !in bound) bindLambdaReceiver(fn)
		val parameters = bindLambdaParameters(invokeDecls).map { it.lambdaParameter() }
		parameters to withFreshLambdaLocalFunctionIds(fn) {
			sourceBodyStatements(fn.body)
		}
	}
	capPairs.forEach { (decl, _) -> val prev = savedSubst[decl]; if (prev != null) captureSubst[decl] = prev else captureSubst.remove(decl) }
	// The closure must be GENERIC over any enclosing type parameters it captures (reified CLR generics — a `gp:T`
	// field is unresolved otherwise). Declare them on the class and pass them as type arguments at `newClosure`.
	// #52 (kotc-purity): kotc no longer SYNTHESIZES the closure CLASS (a CLR-representation type). It emits the raw
	// build-INGREDIENTS as a transient `synthClass` fact (capture fields=name+type, invoke params/ret/body, generic
	// type-param decls); bir2cir's ClosureSynthesis assembles the actual closure class (kind/base/interfaces wrapper +
	// the ctor field-init body) into the file `types`, then STRIPS `synthClass`, leaving the canonical CIR `newClosure`
	// contract (closureType + capture VALUE exprs + funcType + typeArgs) that ilemit consumes one-to-one.
	val synthClass = BirClosureDefinition(cname, fields, invokeParams, ret, body,
		typeParams = typeParameterDeclarations(freeTps).takeIf { freeTps.isNotEmpty() }, semanticOwner = activeSemanticOwner ?: fileClass)
	if (editOrigins != null) {
		fun callable(type: TypeNode): Boolean = when (type) {
			is TypeNode.Fn, is TypeNode.Star -> true
			is TypeNode.Nullable -> callable(type.of)
			is TypeNode.Oblivious -> callable(type.of)
			is TypeNode.Array -> callable(type.elem)
			is TypeNode.Projection -> callable(type.of)
			is TypeNode.Fqn -> type.name == "kotlin.Any" || type.args.orEmpty().any(::callable)
			else -> false
		}
		val storage = capPairs.zip(fields).map { (capture, field) ->
			when {
				isRefCell(capture.first) -> "cell"
				field.outer == true || capture.first in bound -> "receiver"
				else -> "value"
			}
		}
		editOrigins?.recordClosure(fn, fields.map { it.sourceFieldId }, capPairs.map { it.first },
			storage, capPairs.map { callable(birType(it.first.type)) })
	}
	// Capture values are evaluated in the enclosing context (the outer `this`, or an outer local).
	val capExprs = captures.map { decl -> bound[decl]?.let { expr(it) } ?: capValueExpr(decl) }
	return BirNewClosure(TypeNode.Fqn(cname), capExprs, "invoke", ftype, synthClass, typeArgs = typeArgs)
}

private fun BirEmitter.samOperandFunctionType(type: IrType, sam: IrSimpleFunction): TypeNode.Fn {
	// The conversion target determines which FunctionN view of a nominal operand is used.
	val arity = orderedLambdaParams(sam).size
	val visited = HashSet<org.jetbrains.kotlin.ir.symbols.IrClassifierSymbol>()
	fun find(current: IrType): TypeNode.Fn? {
		(birType(current.makeNotNull()) as? TypeNode.Fn)?.let {
			return it.takeIf { fn -> fn.suspend == sam.isSuspend && fn.params.size + (if (fn.recv == null) 0 else 1) == arity }
		}
		val classifier = current.classifierOrNull ?: return null
		if (!visited.add(classifier)) return null
		return when (val declaration = classifier.owner) {
			is IrTypeParameter -> declaration.superTypes.firstNotNullOfOrNull(::find)
			is IrClass -> {
				val actuals = (current as? IrSimpleType)?.arguments.orEmpty()
				val substitution = org.jetbrains.kotlin.ir.types.IrTypeSubstitutor(
					declaration.typeParameters.map { it.symbol }, actuals, true)
				declaration.superTypes.firstNotNullOfOrNull { find(substitution.substitute(it)) }
			}
			else -> null
		}
	}
	return find(type) ?: error("SAM operand has no Kotlin function supertype")
}

/**
 * Kotlin fun interfaces, including imported ones, require an implementation of the
 * selected method. A literal supplies its body directly; other operands are captured
 * and invoked. Only a native projection leaves the non-literal conversion to bir2cir.
 */
internal fun BirEmitter.samConversion(node: IrTypeOperatorCall): BirExpression {
	val funIface = node.typeOperand.makeNotNull()
	val ifaceClass = funIface.classifierOrNull?.owner as? IrClass ?: return expr(node.argument)
	val sam = ifaceClass.declarations.filterIsInstance<IrSimpleFunction>()
		.singleOrNull { it.modality == Modality.ABSTRACT } ?: return expr(node.argument)
	val fn = (node.argument as? IrFunctionExpression)?.function
	if (fn == null) {
		val value = expr(node.argument)
		val function = samOperandFunctionType(node.argument.type, sam)
		fun convert(operand: BirExpression): BirExpression {
			if (nativeDeclarationKey(ifaceClass, "declaringAssembly") != null)
				return BirSamConversion(birType(funIface), function, operand)
			return forwardingSam(funIface as IrSimpleType, ifaceClass, sam, node.argument.type, function, operand)
		}
		// A nullable SAM conversion maps null to null, not to an instance wrapping null.
		if (!node.typeOperand.isMarkedNullable()) return convert(value)
		val temp = BirLocalSlot("__samOperand${scopeCounter++}")
		val result = birType(node.typeOperand)
		return sourceValueBlock(
			listOf(temp.variable(birType(node.argument.type), init = BirField.Value(value))),
			BirConditional(BirObjectEquals(temp.read(), nullConstant()), nullConstant(), convert(temp.read()), type = result),
			type = result)
	}
	val ret = birType(fn.returnType)
	val captures = capturedVars(fn)
	val cname = "dotkt\$${synthScope}\$Sam${samCounter++}"
	val capPairs = uniqueCaptureNames(captures)
	val freeTps = freeTypeParams(listOf(funIface) + capPairs.map { it.first.type } + fn.parameters.map { it.type } + listOf(fn.returnType) + bodyTypeOperands(fn))
	val tArgs = liftedTypeArguments(freeTps)
	val captureOwner = TypeNode.Fqn(cname, tArgs)
	val fields = capPairs.map { (decl, name) ->
		BirFieldDeclaration(name, captureFieldType(decl), outer = true.takeIf { isExactOuterDeclaration(decl) },
			sourceFieldId = allocateSourceStorageId())
	}
	// (kotc reads NEITHER @ClrTypeAlias NOR @ClrIntrinsic — foundational invariant.) The stdlib no longer aliases any
	// `fun interface` to a NON-generic BCL interface (Comparator is a plain Kotlin fun interface), so there is no
	// object-param erasure / SAM-arg cast bridge to apply here; the SAM shim implements the Kotlin fun-interface
	// identity directly and bir2cir derives any CLR type off the ref.dll.
	val savedSubst = java.util.IdentityHashMap<IrValueDeclaration, SelectedValueBinding?>()
	capPairs.zip(fields).forEach { (capture, field) ->
		val decl = capture.first
		savedSubst[decl] = captureSubst[decl]
		captureSubst[decl] = SelectedValueBinding.CaptureOrReceiver(BirFieldGet(captureOwner, BirThis(), field.name, outer = field.outer,
			sourceFieldId = field.sourceFieldId))
	}
	val (samParams, body) = withLocalBindingFrame {
		if (sam.isSuspend) bindSuspendParameters(fn.parameters)
		val parameters = bindLambdaParameters(fn.parameters).map { it.methodParameter() }
		parameters to withFreshLambdaLocalFunctionIds(fn) { sourceBodyStatements(fn.body) }
	}
	savedSubst.forEach { (decl, prev) -> if (prev != null) captureSubst[decl] = prev else captureSubst.remove(decl) }
	return newSam(funIface, ifaceClass, sam, cname, freeTps, fields, captures.map { capValueExpr(it) }, samParams, ret, body)
}

// A function value is evaluated once at conversion, not on every SAM call.
// The implemented signature belongs to the interface, not the (possibly
// contravariant) function stored in the capture.
private fun BirEmitter.forwardingSam(target: IrSimpleType, owner: IrClass, sam: IrSimpleFunction,
	operandType: IrType, function: TypeNode.Fn, operand: BirExpression): BirExpression {
	val close = org.jetbrains.kotlin.ir.types.IrTypeSubstitutor(owner.typeParameters.map { it.symbol }, target.arguments, true)
	val types = orderedLambdaParams(sam).map { birType(close.substitute(it.type)) }
	val slots = types.indices.map { BirLocalSlot("arg$it") }
	val ret = birType(close.substitute(sam.returnType))
	val name = "dotkt\$${synthScope}\$Sam${samCounter++}"
	val free = freeTypeParams(listOf(target, operandType))
	val field = BirFieldDeclaration("function", function, sourceFieldId = allocateSourceStorageId())
	val receiver = BirFieldGet(TypeNode.Fqn(name, liftedTypeArguments(free)), BirThis(), field.name,
		sourceFieldId = field.sourceFieldId, sty = function)
	val call = BirFunctionInvoke(function, receiver, slots.arguments(), sty = function.ret)
	val statement = if (ret == TypeNode.Fqn("kotlin.Unit")) BirExpressionStatement(call) else BirReturn(call)
	return newSam(target, owner, sam, name, free, listOf(field), listOf(operand), slots.methodParameters(types), ret, listOf(statement))
}

private fun BirEmitter.newSam(
	funIface: IrType, ifaceClass: IrClass, sam: IrSimpleFunction, cname: String, freeTps: List<IrTypeParameter>,
	fields: List<BirFieldDeclaration>, capExprs: List<BirExpression>, samParams: List<BirParameter>,
	ret: TypeNode, body: List<BirStatement>
): BirExpression {
	val tArgs = liftedTypeArguments(freeTps)
	val captureOwner = TypeNode.Fqn(cname, tArgs)
	val samName = sam.name.asString()
	// A `suspend fun interface` (e.g. FlowCollector { emit(...) }) — the SAM method carries the pure suspend FACT via
	// `mods.suspend`, the discriminator bir2cir's SuspendColdLowering.IsMemberShapeEligible gates on. Without it a
	// suspend SAM `emit` body keeps its raw `suspendCall`-tagged nodes (never cold-transformed) — the whole flow
	// operator surface (the FlowCollector{} SAM emits: Combine/Merge/Transform/…) would dangle in ilemit. kotc reads
	// only `sam.isSuspend` (a pure Kotlin fact); the coroutine ABI lowering is entirely downstream.
	// `suspendRet` rides ALONGSIDE `mods.suspend` (the same pairing as every other declaration
	// emitter): the modifier is the FACT, the slot is the Kotlin RESULT TYPE, and bir2cir's cold registry reads the
	// slot — a declaration carrying the modifier without it has had its result type dropped, which cost the suspend
	// SAM's awaited values their type. Same value as `ret` here, since `ret` is the lambda's own Kotlin return type.
	val samMods = if (sam.isSuspend) BirModifiers(isSuspend = true) else null
	// Preserve a projected CLR classifier's exact TypeDef identity, including nested owners and arity collisions.
	// The CLR realization of the SAM is still decided by bir2cir.
	val ifaceSpec = if (isExternalNetType(ifaceClass)) birType(funIface)
		else ownerSpec(ifaceClass, funIface) ?: birType(funIface)
	// A SAM body implements the selected Kotlin declaration just like an authored override. Preserve that
	// relation independently of its substituted signature; bir2cir owns any physical slot adaptation.
	// Member declarations put the extension receiver before context parameters.
	// Keep the function invocation in IR order (contexts first), moving only the declaration slot.
	val receiver = orderedLambdaParams(sam).indexOfFirst { it.kind == IrParameterKind.ExtensionReceiver }
	val methodParams = if (receiver <= 0) samParams else samParams.toMutableList().apply { add(0, removeAt(receiver)) }
	val samMethod = BirFunctionDeclaration(name = samName, isStatic = false, isOverride = true, isVirtual = true,
		params = methodParams, ret = ret, mods = samMods, suspendRet = ret.takeIf { sam.isSuspend },
		overrides = liftedOverrideDeclarations(sam, funIface, ifaceSpec), body = body)
	val ctorSlots = fields.map { field -> BirLocalSlot(field.name) }
	val ctorParams = fields.zip(ctorSlots) { field, slot -> slot.parameter(field.type, outer = field.outer) }
	val ctorBody = fields.zip(ctorSlots) { field, slot ->
		BirSetField(captureOwner, BirThis(), field.name, slot.read(outer = field.outer), outer = field.outer,
			sourceFieldId = field.sourceFieldId)
	}
	// #52/#75: the SAM shim class travels as a `synthClass` FACT ON the `newSam` node — NOT `liftedTypes.add`'d as a
	// sibling type. A sibling type stays in the ORIGIN file; when this `newSam` rides in an inline fn's [KotlinInline]
	// payload and is spliced into a CONSUMING file (cross-module compareBy/comparator), only the fn body travels, so the
	// SAM class must be self-carried on the node. bir2cir's ClosureSynthesis assembles it into the consuming file (with
	// name-dedup) and strips `synthClass` — exactly as it does for `lambda()`'s `newClosure` synthClass. Same-file (no
	// splice): ClosureSynthesis synthesizes the SAME class into this file, so a non-spliced `newSam` is unchanged.
	val synthClass = BirClassDefinition(name = cname, generated = true, base = null, typeParams = typeParameterDeclarations(freeTps).takeIf { freeTps.isNotEmpty() },
		semanticOwner = activeSemanticOwner ?: fileClass, interfaces = listOf(ifaceSpec), fields = fields,
		ctors = listOf(BirConstructor(ctorParams, null, ctorBody)), methods = listOf(samMethod))
	return BirNewSam(TypeNode.Fqn(cname), capExprs, synthClass, typeArgs = tArgs)
}

/**
 * A callable reference `::foo` -> a delegate bound to a compiler-owned adapter for the referenced function. Handled:
 * a top-level/static function reference (no receiver — a lifted static forwarder), a
 * constructor reference (`::Ctor`/`::NetType` -> a lifted static factory; imported `outer::Inner` captures the outer), a bound-instance reference
 * (`obj::method` -> a receiver-capturing closure), an UNBOUND member reference (`Class::method` -> a lifted static
 * `__mref(self, args)`), a .NET method reference (bound/unbound), and — G8 — an UNBOUND top-level
 * EXTENSION-function reference (`String::isNotBlank`, `Type::extFn`): a lifted static forwarder whose BODY is the
 * faithful extension call (the `callStatic owner:null` shape the direct top-level ext-call path emits in `call()`),
 * bound as a delegate. The forwarder is
 * needed (not a bare `ldftn`) because a @ClrIntrinsic stdlib ext has no real rt.dll body (bir2cir substitutes it
 * to a BCL call) — the CALL node gives bir2cir something to substitute. (Plain @InlineOnly funs without @ClrIntrinsic
 * DO get real rt.dll bodies; @ClrIntrinsic is the body-removing discriminator.) Bound extension references capture
 * their eagerly evaluated receiver in an adapter rather than closing a static delegate. Suspend references do not
 * take any of these delegate paths:
 * [suspendFunctionRef] handles direct suspend targets; [adapterRef] emits FIR's adapter body via [suspendLambda].
 */
internal fun BirEmitter.functionRef(node: IrFunctionReference): BirExpression {
	val adapter = (node.symbol.owner as? IrSimpleFunction)?.takeIf(::isFunctionReferenceAdapter)
	val adaptation = adapter?.let(node::adaptedReferenceSelection)
	val selectionSite = adaptation?.reference ?: node
	val referenced = selectionSite.symbol.owner
	val selected = if (referenced is IrSimpleFunction && (adapter == null || adaptation != null))
		functionReferenceSelection(selectionSite, referenced) else null
	val operation: SelectedReferenceOperation? = selected?.declaration?.let { declaration ->
		selectEnumOperation(declaration) ?: clrFlagsOperation(declaration)?.let(::SelectedFlagsOperation)
			?: selectPrimitiveOperation(declaration)
	}
	val projection = selected?.declaration?.let(::clrExternalMember)
	val suspension = selected?.declaration?.let(::sourceCallSuspension) ?: SourceCallSuspension.None
	fun invocation() = functionReferenceInvocation(node, selected, operation, projection, suspension)
	val source = node.reflectionTarget?.owner ?: return invocation()
	val function = birType(node.type) as? TypeNode.Fn ?: return invocation()
	if (adapter != null && adaptation == null) return invocation()
	val declaration = selected?.declaration ?: source
	val dispatch = referenced.parameters.indexOfFirst { it.kind == IrParameterKind.DispatchReceiver }
	val local = (declaration as? IrSimpleFunction)?.let(localFns::get)
	val selectedOwner = declaration.parent as? IrClass
	val receiver = if (dispatch >= 0)
		selectionSite.arguments.getOrNull(dispatch)?.type ?: adaptation?.call?.arguments?.getOrNull(dispatch)?.type
			?: ((node.type as? IrSimpleType)?.arguments?.firstOrNull() as? IrTypeProjection)?.type
	else null
	val protocol = if (receiver != null && referenced is IrSimpleFunction && declaration is IrSimpleFunction)
		selectedFunctionApplication(referenced, declaration, receiver) else null
	val application = when {
		local != null -> null
		projection?.iteratorProtocol != null -> selectedMemberOwner(requireNotNull(selectedOwner),
			requireNotNull(receiver), selected?.paths.orEmpty())
		declaration is IrConstructor -> {
			val result = adaptation?.call?.type ?: ((node.type as? IrSimpleType)?.arguments?.lastOrNull() as? IrTypeProjection)?.type
			ownerSpec(selectedOwner, result)
		}
		selectedOwner != null && dispatch < 0 && referenced is IrSimpleFunction ->
			functionReferenceStaticOwner(selectionSite, referenced, selectedOwner)
		selectedOwner != null -> ownerSpec(selectedOwner, receiver?.let {
			// A receiver already typed as the selected owner supplies its actual
			// application; an inherited FIR path may still describe the open head.
			if (it.classifierOrNull?.owner === selectedOwner) it
			else selectedMemberOwnerType(selectedOwner, it, selected?.paths.orEmpty())
		})
		else -> calleeOwnerType(declaration)
	}
	val nativeKey = when (declaration) {
		is IrConstructor -> nativeConstructorKey(declaration)
		else -> nativeDeclarationKey(declaration, "methodKey")
	}
	val typeArgs = if (local != null && declaration is IrSimpleFunction)
		localFunctionTypeArgs(local, declaration, selectionSite.typeArguments)
	else selectionSite.typeArguments.takeIf { it.isNotEmpty() && it.all { arg -> arg != null } }?.filterNotNull()?.map(::birType)
	val contractReference = (declaration as? IrSimpleFunction)
		?.takeIf { !it.isFakeOverride && !ownsSourceCallable(it) && isStdlibCallable(it) }
		?.let { importedBinding(it, STDLIB_CONTRACT_REFERENCE_ROLE)?.decodeToString() }
	val (plan, reference) = withCallPlan(node) {
		val bound = selectionSite.arguments.mapIndexedNotNull { index, input ->
			input ?: return@mapIndexedNotNull null
			val receiver = referenced.parameters[index].kind in listOf(IrParameterKind.DispatchReceiver, IrParameterKind.ExtensionReceiver)
			BirCallableReferenceBinding(index, callPlan(node).bindValue(input, if (receiver) "recv" else "arg", "callable reference binding"))
		}
		val invoke = invocation()
		val target = when {
			protocol != null -> BirCallableReferenceTarget("functionInvoke", owner = protocol)
			operation is SelectedEnumOperation -> BirCallableReferenceTarget("enumOperation", owner = classifierHead(operation.owner),
				operationRole = operation.role.operation)
			operation is SelectedFlagsOperation -> BirCallableReferenceTarget("flagsOperation", owner = requireNotNull(application),
				operationRole = operation.role)
			operation is SelectedPrimitiveOperation -> BirCallableReferenceTarget("primitiveOperation", owner = operation.signature,
				operationRole = operation.role)
			projection?.iteratorProtocol != null -> BirCallableReferenceTarget("iterator", owner = requireNotNull(application),
				externalMember = projection)
			suspension.awaitProtocol != null -> BirCallableReferenceTarget("await", owner = application, typeArgs = typeArgs,
				awaitProtocol = suspension.awaitProtocol)
			local != null -> BirCallableReferenceTarget("local", local.id,
				lexicalOrigin = lexicalDeclarationId(declaration as IrSimpleFunction), typeArgs = typeArgs)
			nativeKey != null && source is IrConstructor ->
				BirCallableReferenceTarget("nativeConstructor", nativeKey = nativeKey, owner = requireNotNull(application), typeArgs = typeArgs)
			nativeKey != null -> BirCallableReferenceTarget("nativeMethod", nativeKey = nativeKey, owner = requireNotNull(application),
				typeArgs = typeArgs, externalMember = projection)
			source is IrConstructor -> BirCallableReferenceTarget("kotlinConstructor", declarationId(declaration),
				owner = requireNotNull(application), typeArgs = typeArgs)
			contractReference != null -> BirCallableReferenceTarget("stdlibContractMethod", contractReference, owner = application, typeArgs = typeArgs)
			dispatch < 0 -> BirCallableReferenceTarget("kotlinStaticMethod", declarationId(declaration),
				owner = application, typeArgs = typeArgs)
			else -> BirCallableReferenceTarget("kotlinMethod", declarationId(declaration),
				owner = application, typeArgs = typeArgs)
		}
		BirCallableReference(function, source.name.asString(), target, bound, invoke,
			adaptation = adaptation?.recipe,
			hasLexicalCaptures = true.takeIf {
				// Omitted defaults execute in the adapter, not in the target body.
				adapter?.let { capturedVars(it).isNotEmpty() } == true ||
				local?.captures?.isNotEmpty() == true ||
					source is IrConstructor && selectedOwner?.let { localClassCaptures[it]?.isNotEmpty() } == true
			})
	}
	return plan.wrap(reference, function)
}

private fun isFunctionReferenceAdapter(fn: IrSimpleFunction): Boolean = fn.body != null && when (fn.origin) {
	IrDeclarationOrigin.ADAPTER_FOR_CALLABLE_REFERENCE,
	IrDeclarationOrigin.ADAPTER_FOR_SUSPEND_CONVERSION,
	IrDeclarationOrigin.ADAPTER_FOR_FUN_INTERFACE_CONSTRUCTOR -> true
	else -> false
}

private fun BirEmitter.functionReferenceSelection(node: IrFunctionReference, fn: IrSimpleFunction):
	kotc.frontend.SelectedCallDeclarations.Selected {
	val selected = kotc.frontend.SelectedCallDeclarations.forReference(
		sourcePathOf(node), node.endOffset, fn.name.asString())?.target
	val semantic = selected?.declaration ?: (node.reflectionTarget?.owner as? IrSimpleFunction) ?: fn
	// A Kotlin companion-block reference may expose the semantic companion as
	// reflectionTarget. Its receiverless symbol owns the actual static selection.
	val receiverlessStatic = fn.parameters.none { it.kind == IrParameterKind.DispatchReceiver } && isKotlinStaticFunction(fn)
	val physical = callableDeclaration(if (receiverlessStatic) fn else semantic)
	return kotc.frontend.SelectedCallDeclarations.Selected(physical, selected?.paths.orEmpty())
}

private fun BirEmitter.functionReferenceStaticOwner(node: IrFunctionReference, fn: IrSimpleFunction, owner: IrClass): TypeNode =
	kotc.frontend.ClrStaticOwners.at(sourcePathOf(node), node.endOffset, fn.name.asString(), "call")
		?.let(::birType) ?: classifierHead(owner)

private fun BirEmitter.functionReferenceInvocation(
	node: IrFunctionReference,
	selection: kotc.frontend.SelectedCallDeclarations.Selected?,
	operation: SelectedReferenceOperation?,
	externalMember: BirExternalMemberBinding?,
	suspension: SourceCallSuspension,
): BirExpression {
	if (node.symbol.owner.isExpressionQuoteIntrinsic())
		return unsupported(node, "a callable reference to expr", "call expr with a literal lambda")
	// `::Ctor` (constructor reference) -> a lifted static factory `__ctorref_N(args) = new T(args)`, bound as a
	// delegate (delegates can't bind a ctor directly). `Func<…,UserType>` now resolves via DelegateCtor.
	(node.symbol.owner as? IrConstructor)?.let { ctor ->
		val klass = ctor.parent as? IrClass
			?: return unsupported(node, "this constructor reference", "the constructor's class could not be resolved")
		val external = isExternalNetType(klass)
		// Keep the caller's constructed owner separate from the constructor's open declaration signature.
		val ps = ctor.parameters.filter { it.kind == IrParameterKind.Regular }
		val result = ((node.type as? IrSimpleType)?.arguments?.lastOrNull() as? IrTypeProjection)?.type
		val function = birType(node.type) as? TypeNode.Fn
		val outerIndex = if (klass.isInner) ctor.parameters.indexOfFirst { it.kind == IrParameterKind.DispatchReceiver } else -1
		val outer = node.arguments.getOrNull(outerIndex)
		val unboundOuter = klass.isInner && outer == null
		val outerBinding = if (unboundOuter) BirLocalSlot(generateSequence("__ctorOuter") { "${it}_" }
			.first { name -> ps.none { it.name.asString() == name } }) else null
		val arguments = ps.map { BirLocalSlot(it.name.asString()) }
		val parameterBindings = listOfNotNull(outerBinding) + arguments
		if (result == null || result.classifierOrNull?.owner !== klass || function == null
			|| external && birType(result.makeNotNull()) !is TypeNode.Fqn
			|| function.recv != null || function.params.size != parameterBindings.size || (klass.isInner && outerIndex < 0)
			|| node.arguments.withIndex().any { (index, value) -> value != null && index != outerIndex })
			return unsupported(node, "this constructor reference",
				"the caller's constructed owner or parameter frame could not be resolved")
		val captures = if (external) emptyList() else localClassCaptures[klass].orEmpty()
		val ownerCaptures = if (external) emptyList() else liftedTypeParameters(klass).map { it.symbol.defaultType }
		val openSignature = inMemberDeclarationFrame(ctor) {
			listOfNotNull(ctor.parameters.getOrNull(outerIndex)?.let { birType(it.type) }) +
				captures.map(::captureFieldType) + ps.map { birType(it.type) }
		}
		val identity = declarationIdForPhysicalAllocation(ctor)
		val nativeKey = if (external) nativeConstructorKey(ctor) else null
		fun construct(argTypes: List<TypeNode>, args: List<BirExpression>) = memberVisibilityStamped(ctor,
			BirNew(type = if (external) birType(result.makeNotNull()) else ownerSpec(klass, result),
				argTypes = argTypes, args = args, memberSignature = openSignature,
				constructorDeclarationId = identity, constructorNativeKey = nativeKey))
		val freeTps = freeTypeParams(listOf(node.type) + captures.map { it.type } + ownerCaptures)
		val typeArgs = liftedTypeArguments(freeTps)
		val delegateType = function.copy(reflective = null)
		val badOuter = "the enclosing type application is incomplete"
		if (outer != null || captures.isNotEmpty()) {
			// Bind the outer and the local-class captures once without changing Kotlin's invocation signature.
			val outerSlot = if (klass.isInner) constructedInnerOuterSlot(klass, result)
				?: return unsupported(node, "this inner constructor reference", badOuter) else null
			val cname = "dotkt\$${synthScope}\$Closure${closureCounter++}"
			val outerField = "__ctorOuter"
			val fields = listOfNotNull(outerSlot?.takeIf { outer != null }?.let { closureCaptureStorage(outerField, it) }) +
				uniqueCaptureNames(captures, hashSetOf(outerField)).map { (decl, name) -> closureCaptureStorage(name, captureFieldType(decl)) }
			val captureOwner = TypeNode.Fqn(cname, typeArgs)
			val reads = fields.map { it.readClosureCapture(captureOwner, sty = it.type) }
			val unboundSlot = outerSlot?.takeIf { unboundOuter }
			val arity = if (unboundOuter) 1 else 0
			val call = construct(listOfNotNull(unboundSlot) + fields.map { it.type } + function.params.drop(arity),
				listOfNotNull(outerBinding?.read()) + reads + arguments.arguments())
			val parameters = parameterBindings.lambdaParameters(function.params)
			val closure = BirClosureDefinition(cname, fields, parameters, function.ret, listOf(BirReturn(call)),
				typeParams = typeParameterDeclarations(freeTps).takeIf { freeTps.isNotEmpty() }, semanticOwner = activeSemanticOwner ?: fileClass)
			return BirNewClosure(TypeNode.Fqn(cname), listOfNotNull(outer?.let(::expr)) + captures.map { capValueExpr(it) },
				"invoke", delegateType, closure, typeArgs = typeArgs)
		}
		val lift = allocateLiftedCallable("ctorref")
		val declaration = withLiftedMethodFrame(freeTps) {
			val lifted = birType(node.type) as TypeNode.Fn
			val parameters = parameterBindings.methodParameters(lifted.params)
			val argTypes = if (unboundOuter) {
				val slot = constructedInnerOuterSlot(klass, result)
					?: return unsupported(node, "this inner constructor reference", badOuter)
				listOf(slot) + lifted.params.drop(1)
			} else lifted.params
			val call = construct(argTypes, parameterBindings.arguments())
			liftedFunction(lift, freeTps, parameters, lifted.ret, listOf(BirReturn(call)))
		}
		liftedMethods.add(declaration)
		return liftedDelegate(lift, delegateType, typeArgs)
	}
	val fn = node.symbol.owner as? IrSimpleFunction
		?: return unsupported(node, "this function reference", "only references to plain (simple) functions are supported")
	// Forward the compiler's adapter body, including conversions and omitted arguments.
	if (isFunctionReferenceAdapter(fn)) return adapterRef(node, fn)
	val selected = checkNotNull(selection)
	val selectedApplication = selected.paths
	val referenceTypeArgs = functionReferenceTypeArgs(node, fn)
		?: return unsupported(node, "this generic function reference",
			"its FIR-resolved call-site type arguments are incomplete")
	val resolvedFuncType = birType(node.type) as? TypeNode.Fn
		?: return unsupported(node, "this function reference",
			"its FIR-resolved use-site type was not a function type")
	val dispatchIdx = fn.parameters.indexOfFirst { it.kind == IrParameterKind.DispatchReceiver }
	val hasExt = (extensionReceiverParam(fn) != null)
	val ownerClass = fn.parent as? IrClass
	// The reference's invocation and reflective identity share this selected
	// declaration; fn still supplies the substituted callable shape.
	val physicalIdentityDeclaration = selected.declaration
	// A suspend function reference (`::suspendFn`, typed KSuspendFunctionN) -> a `newSuspendLambda` ADAPTER: the
	// suspend lambda `{ args -> target(args) }` whose body is a suspendCall to the target. A plain `newDelegate`
	// cannot carry the cold-suspend protocol (bir2cir has no suspend-delegate lowering; it DOES build a SuspendLambda
	// SM from `newSuspendLambda`). kotc emits ONLY the pure suspend FACTS (the `sfunc:`/suspend-`fn` funcType +
	// `suspendCall:true` on the inner call); bir2cir owns the SM transform. Covers top-level, member, and extension
	// references, whether their declaration is local or restored from a referenced DotKt assembly.
	if (fn.isSuspend) return suspendFunctionRef(node, fn, dispatchIdx, selected, externalMember, suspension)
	val arrayOperator = selectedArrayOperator(physicalIdentityDeclaration)
	val memberDeclarationIdentity = declarationIdForPhysicalAllocation(physicalIdentityDeclaration)
	val flagsOperation = (operation as? SelectedFlagsOperation)?.role
	val enumOperation = operation as? SelectedEnumOperation
	val primitiveOperation = operation as? SelectedPrimitiveOperation
	val projectedMethodKey = nativeDeclarationKey(physicalIdentityDeclaration, "methodKey")
	// `::localFun` — a reference to a lexical declaration by its BIR id. Captures are explicit leading parameters;
	// bir2cir chooses the eventual static MethodDef owner and compiler-reserved name.
	localFns[fn]?.let { local ->
		return localFunctionRef(node, fn, local, resolvedFuncType)
	}
	// A STATIC member reference — `C::f` for a Kotlin 2.4 `companion { fun f() }`, or a direct static declaration
	// loaded from a CLR reference KLIB. Neither has a dispatch receiver, and neither is a top-level file-facade
	// function, so the plain `newDelegate` below would lose the declaring type entirely. Materialize an adapter
	// owned by the current Kotlin declaration: protected access depends on that lexical family. Its body carries
	// the target's declaring-owner identity and static fact; bir2cir selects both methods' physical owners.
	if (dispatchIdx < 0 && !hasExt && ownerClass != null &&
		(isExternalNetType(ownerClass) || isKotlinStaticFunction(fn))) {
		val clrOwner = (if (isExternalNetType(ownerClass)) clrName(ownerClass) else typeName(ownerClass))
			?: return unsupported(node, "this static function reference", "its declaring owner identity is missing")
		val regs = fn.parameters.filter { it.kind == IrParameterKind.Regular }
		if (regs.size != resolvedFuncType.params.size)
			return unsupported(node, "this static function reference",
				"its use-site function arity does not match the resolved declaration")
		val lift = allocateLiftedCallable("mref")
		val freeTps = freeTypeParams(listOf(node.type))
		val adapterTypeArgs = liftedTypeArguments(freeTps)
		val semanticOwner = activeSemanticOwner ?: fileClass
		val adapterOwner = semanticUseSiteOwnerSpec()
		val declaration = withLiftedMethodFrame(freeTps) {
			val liftedFuncType = birType(node.type) as TypeNode.Fn
			val bindings = regs.map { BirLocalSlot(it.name.asString()) }
			val parameters = bindings.methodParameters(liftedFuncType.params)
			val arguments = bindings.arguments()
			val argTypes = regs.map { birType(it.type) }
			val liftedReferenceTypeArgs = functionReferenceTypeArgs(node, fn)
				?: error("validated static function reference lost its type arguments in its lifted method frame")
			val ownerType = functionReferenceStaticOwner(node, fn, ownerClass)
			val callE = enumOperation?.let { enumApiInvocation(it) { arguments } }
				?: staticCall(physicalIdentityDeclaration, ownerType = ownerType, method = fn.name.asString(), sig = overloadSignature(fn),
				typeArgs = liftedReferenceTypeArgs.takeIf { it.isNotEmpty() }, argTypes = argTypes, ret = liftedFuncType.ret,
				args = arguments)
			val body = if (fn.returnType.isUnit()) BirExpressionStatement(callE) else BirReturn(callE)
			liftedFunction(lift, freeTps, parameters, liftedFuncType.ret, listOf(body), semanticOwner)
		}
		liftedMethods.add(declaration)
		return liftedDelegate(lift, resolvedFuncType, adapterTypeArgs, adapterOwner)
	}
	if (dispatchIdx < 0 && !hasExt) {
		val targetName = fn.name.asString()
		val companionReceiver = companionReceiverCallType(fn, node)
		val methodKey = projectedMethodKey
		// The companion receiver is an association fact, not overload identity. Keep both: bir2cir first uses the
		// association to choose the physical extension container, then uses the FIR-selected declaration identity to
		// bind the exact MethodDef when two overloads erase to the same CLR signature.
		val declarationIdentity = memberDeclarationIdentity
		val refFuncType = birType(node.type) as? TypeNode.Fn
			?: return unsupported(node, "this top-level function reference",
				"its FIR-resolved use-site type was not a function type")
		if (companionReceiver == null || fn.typeParameters.isNotEmpty() || methodKey != null) {
			// Bind an ordinary top-level reference through a compiler-owned adapter. The reference may later flow into an
			// open function slot whose nullable type variable is physically `object`; bir2cir can move this generated
			// target with the delegate without rewriting the referenced declaration. The same adapter closes a generic
			// target through an explicit MethodSpec on its inner call. A non-generic companion-associated reference keeps
			// the direct form below because CompanionRepresentationLowering owns that physical association.
			val valueParams = regularParams(fn)
			if (valueParams.size != refFuncType.params.size)
				return unsupported(node, "this top-level function reference",
					"its use-site function arity does not match the resolved declaration")
			val lift = allocateLiftedCallable("fnref")
			val freeTps = freeTypeParams(listOf(node.type))
			val adapterTypeArgs = liftedTypeArguments(freeTps)
			val declaration = withLiftedMethodFrame(freeTps) {
				val liftedFuncType = birType(node.type) as TypeNode.Fn
				val bindings = valueParams.map { BirLocalSlot(it.name.asString()) }
				val parameters = bindings.methodParameters(liftedFuncType.params)
				val arguments = bindings.arguments()
				val liftedRefTa = functionReferenceTypeArgs(node, fn)
					?: error("validated top-level function reference lost its type arguments in its lifted method frame")
				val call = enumOperation?.let { enumApiInvocation(it) { arguments } }
					?: staticCall(physicalIdentityDeclaration, owner = BirField.Null, method = targetName, sig = overloadSignature(fn),
						typeArgs = liftedRefTa.takeIf { it.isNotEmpty() }, args = arguments, ret = liftedFuncType.ret, companionReceiver = companionReceiver)
				val body = if (liftedFuncType.ret == TypeNode.Fqn("kotlin.Unit")) BirExpressionStatement(call) else BirReturn(call)
				liftedFunction(lift, freeTps, parameters, liftedFuncType.ret, listOf(body))
			}
			liftedMethods.add(declaration)
			editOrigins?.recordReferenceAdapter(node, lift.declarationId)
			return liftedDelegate(lift, refFuncType, adapterTypeArgs)
		}
		return BirNewDelegate(targetName, refFuncType, sig = overloadSignature(fn), calleeOwner = calleeOwnerType(fn),
			companionReceiver = companionReceiver, declarationId = declarationIdentity)
	}
	// `Type::extFn` — an EXTENSION-function reference (G8). The delegate's target is a lifted static forwarder whose
	// BODY is the faithful extension CALL — the SAME shape a DIRECT call to this callee would emit (`owner:null` for a
	// stdlib/this-module ext, `ownerType:fileClass` for a referenced-assembly facade ext), NOT a bare `ldftn` of the
	// stdlib fn: a @ClrIntrinsic stdlib ext (`isNotBlank`, …) has no real rt.dll body (bir2cir substitutes it), so bir2cir needs a
	// CALL node to substitute. The forwarder params + the delegate funcType come from `birType(node.type)` — the
	// CALL-SITE-resolved `KFunctionN<P1..Pn,R>` (receiver first, then regulars), NOT `funcTypeOf(fn)`: a
	// `String::isNotBlank` reference resolves the receiver to `String` at the call site, though `isNotBlank` is
	// DECLARED on `CharSequence` — using the declared type would emit `Func<CharSequence,bool>` for an expected
	// `Func<string,bool>`.
	if (hasExt) {
		val extIdx = fn.parameters.indexOfFirst { it.kind == IrParameterKind.ExtensionReceiver }
		val boundExt = if (extIdx >= 0) node.arguments.getOrNull(extIdx) else null
		// BOUND (`expr::extFn`): a closed static delegate over the ext forwarder is NOT ilverify-clean (ECMA-335 wants
		// `ldnull` for a static-method delegate target). Lift a CAPTURE CLASS — exactly a capturing lambda
		// `{ args -> expr.extFn(args) }`: a synth closure with a `__recv` field holding the receiver (evaluated ONCE,
		// eagerly, at reference-creation time), whose INSTANCE `invoke(args)` forwards to `extFn(__recv, args)`. Reuses
		// the `newClosure` path (bir2cir's ClosureSynthesis assembles the class; ilemit binds the delegate over the
		// instance `invoke` via `ldftn instance` + `newobj` — ilverify-clean, Codex-confirmed).
		// `dispatchIdx < 0` keeps this BELOW the member-extension guard: a (currently inexpressible) bound member ext
		// (dispatch + ext) must fall through to `unsupported`, not misroute to an `owner:null` forwarder ignoring dispatch.
		if (boundExt != null && dispatchIdx < 0)
			return boundExtFnRef(node, fn, physicalIdentityDeclaration, boundExt)
		// A MEMBER extension (`class C { fun T.f() }`, dispatch + ext receiver) is not expressible as a callable
		// reference in Kotlin, so `dispatchIdx >= 0 && hasExt` cannot occur; deferred defensively.
		if (dispatchIdx >= 0)
			return unsupported(node, "a member extension-function reference",
				"a member extension function cannot be referenced as a callable in Kotlin")
		// UNBOUND top-level `fun T.f(args)` -> a lifted static `__mref(__self, __a1..) = f(__self, __a1..)`.
		val fnType = birType(node.type) as? TypeNode.Fn
			?: return unsupported(node, "this extension-function reference",
				"its inferred type was not a resolvable KFunction type")
		if (fnType.params.isEmpty())
			return unsupported(node, "this extension-function reference",
				"the reference's inferred type carries no receiver parameter")
		val lift = allocateLiftedCallable("mref")
		// freeTypeParams over node.type's SUBSTITUTED args (not the declared fn params — same call-site-type trap):
		// picks up only genuine ENCLOSING-context type vars (a `fun <E> …` scope), never the ext fn's OWN T (already
		// substituted away in node.type). The lifted static must be generic over those enclosing vars.
		val nodeTypeArgs = (node.type as? IrSimpleType)?.arguments?.mapNotNull { (it as? IrTypeProjection)?.type }.orEmpty()
		val freeTps = freeTypeParams(nodeTypeArgs)
		val typeArgs = liftedTypeArguments(freeTps)
		// A lifted declaration owns an independent METHOD-generic frame. Render every declaration occurrence in that
		// frame; retaining the enclosing declaration's `type`/`method` scope here produces CIR that can only be emitted by
		// guessing across generic-parameter pools. [fnType]/[typeArgs] remain in the enclosing frame because the delegate
		// construction below is a use-site operand, not part of the lifted declaration.
		val declaration = withLiftedMethodFrame(freeTps) {
			val liftedFnType = birType(node.type) as TypeNode.Fn
			val bindings = liftedFnType.params.indices.map { BirLocalSlot(if (it == 0) "__self" else "__a$it") }
			val parameters = bindings.methodParameters(liftedFnType.params)
			val callArgs = bindings.arguments()
			val retT = liftedFnType.ret
			val retVoid = retT == TypeNode.Fqn("kotlin.Unit") // the SUBSTITUTED return (fn's own T may resolve to Unit)
			val callE = extensionReferenceCall(node, fn, physicalIdentityDeclaration, retT, callArgs)
			val body = if (retVoid) BirExpressionStatement(callE) else BirReturn(callE)
			liftedFunction(lift, freeTps, parameters, retT, listOf(body))
		}
		liftedMethods.add(declaration)
		return liftedDelegate(lift, fnType, typeArgs)
	}
	// `obj::method` captures its eagerly evaluated receiver in a compiler-owned closure. If this reference later
	// enters an open nullable function slot, bir2cir can move the generated `invoke` slots with the delegate without
	// rewriting the public signature of the selected member.
	val boundRecv = if (dispatchIdx >= 0 && !hasExt) node.arguments.getOrNull(dispatchIdx) else null
	val virtual = fn.isVirtualInstanceMember()
	if (boundRecv != null && ownerClass != null) {
		val regs = regularParams(fn)
		if (regs.size != resolvedFuncType.params.size)
			return unsupported(node, "this bound member function reference",
				"its use-site function arity does not match the resolved declaration")
		// A companion value is compiler representation vocabulary rather than an ordinary capturable CLR value. Use a
		// compiler-owned static adapter whose body retains the semantic companion receiver; bir2cir resolves that receiver
		// and the member association together. The adapter, unlike the authored member, may safely follow an open delegate
		// slot when nullable type-variable erasure changes its physical parameter representation.
		if (ownerClass.isCompanion) {
			val companionOwner = ownerClass.parent as? IrClass
				?: return unsupported(node, "this companion function reference",
					"its companion owner is not a class")
			val adapterReceiver = companionValueType(companionOwner, ownerClass)
			val lift = allocateLiftedCallable("fnref")
			val freeTps = freeTypeParams(listOf(node.type))
			val adapterTypeArgs = liftedTypeArguments(freeTps)
			val declaration = withLiftedMethodFrame(freeTps) {
				val liftedFuncType = birType(node.type) as TypeNode.Fn
				val bindings = regs.map { BirLocalSlot(it.name.asString()) }
				val parameters = bindings.methodParameters(liftedFuncType.params)
				val arguments = bindings.arguments()
				val liftedOwner = if (externalMember != null)
					selectedMemberOwner(physicalIdentityDeclaration.parent as IrClass, boundRecv.type, selectedApplication)
					else importedTypeHead(ownerClass) ?: ownerSpec(ownerClass, boundRecv.type)
				val liftedReferenceTypeArgs = functionReferenceTypeArgs(node, fn)
					?: error("validated companion function reference lost its type arguments in its lifted method frame")
				val rawCall = BirCallInstance(instanceTarget(liftedOwner, memberDeclarationIdentity, projectedMethodKey, null,
					externalMember, true.takeIf { isAnySlotMethod(fn) }),
					virtual = virtual, recv = adapterReceiver, method = fn.name.asString(),
					sig = overloadSignature(fn),
					typeArgs = liftedReferenceTypeArgs.takeIf { it.isNotEmpty() }, args = arguments)
				val call = memberVisibilityStamped(fn, rawCall)
				val body = if (liftedFuncType.ret == TypeNode.Fqn("kotlin.Unit")) BirExpressionStatement(call) else BirReturn(call)
				liftedFunction(lift, freeTps, parameters, liftedFuncType.ret, listOf(body))
			}
			liftedMethods.add(declaration)
			val delegate = liftedDelegate(lift, resolvedFuncType, adapterTypeArgs)
			// A direct `Companion::member` receiver is already the pure singleton-value fact. Keep the delegate at the
			// expression root so a surrounding open function slot can align its physical signature.
			if (boundRecv is IrGetObjectValue) return delegate
			// Bound-reference creation evaluates its receiver eagerly exactly once. The companion value is a singleton and
			// is not used by the adapter, but an arbitrary expression producing that value can still have observable side
			// effects. Bind the result to a local rather than emitting a value-returning expression statement: ilemit emits
			// expression statements one-to-one and therefore does not synthesize a pop for the unused companion value.
			val evaluatedReceiver = BirLocalSlot("__companionReceiver${scopeCounter++}")
			return sourceValueBlock(
				type = resolvedFuncType,
				stmts = listOf(evaluatedReceiver.variable(TypeNode.Fqn("kotlin.Any"), init = BirField.Value(expr(boundRecv)))),
				result = delegate,
			)
		}
		val sourceReceiver = if (isAnySlotMethod(fn)) anySlotSourceReceiver(boundRecv) else boundRecv
		val selfT = birType(sourceReceiver.type)
		// State the capture slot explicitly. The receiver expression may carry a broader physical representation than
		// its FIR result type (notably `nullableStruct!!`: the check expression still contains Nullable<V> internally,
		// while the captured receiver is V). bir2cir owns whether that stated write requires Nullable.Value, unboxing,
		// or no conversion; kotc supplies only the semantic source expression and destination type.
		val capture = BirLocalSlot("__recvCapture${scopeCounter++}")
		val captureValue = sourceValueBlock(
			type = selfT,
			stmts = listOf(capture.variable(selfT, init = BirField.Value(expr(sourceReceiver)))),
			result = capture.read(),
		)
		val cname = "dotkt\$${synthScope}\$Closure${closureCounter++}"
		val bindings = regs.map { BirLocalSlot(it.name.asString()) }
		val invokeParams = bindings.lambdaParameters(resolvedFuncType.params)
		val arguments = bindings.arguments()
		val nodeTypeArgs = (node.type as? IrSimpleType)?.arguments
			?.mapNotNull { (it as? IrTypeProjection)?.type }.orEmpty()
		val freeTps = freeTypeParams(listOf(sourceReceiver.type) + nodeTypeArgs)
		val typeArgs = liftedTypeArguments(freeTps)
		val receiverStorage = closureCaptureStorage("__recv", selfT)
		editOrigins?.recordBoundReference(node, receiverStorage.sourceFieldId)
		val recv = receiverStorage.readClosureCapture(TypeNode.Fqn(cname, typeArgs), sty = selfT)
		val declaration = physicalIdentityDeclaration
		val declarationOwner = declaration.parent as IrClass
		val externalDeclaration = isExternalNetType(declarationOwner)
		val signature = overloadSignature(declaration)
		val ownerApplication = selectedMemberOwnerType(declarationOwner, boundRecv.type, selectedApplication)
		val callOwner = if (externalDeclaration) birType(ownerApplication) else ownerSpec(declarationOwner, ownerApplication)
		val resultType = resolvedFuncType.ret
		val overrideFacts = if (projectedMethodKey != null) null
			else inMemberDeclarationFrame(declaration) { overrideDeclarations(declaration) }
		fun adapterCall() = if (flagsOperation != null)
			BirFlagsOperation(flagsOperation, callOwner, recv, arguments, regs.map { birType(it.type) }, resultType, sty = resultType)
		else if (!externalDeclaration || memberDeclarationIdentity != null)
			BirCallInstance(instanceTarget(callOwner, memberDeclarationIdentity, projectedMethodKey, overrideFacts,
				externalMember, true.takeIf { isAnySlotMethod(fn) }),
				virtual = virtual, recv = recv, method = fn.name.asString(),
				sig = signature, typeArgs = referenceTypeArgs.takeIf { it.isNotEmpty() }, ret = resultType,
				sty = resultType, args = arguments)
		else {
			// A projected CLR member without a DotKt declaration identity still needs the adapter. Emit the same neutral
			// external-call facts as an ordinary invocation; bir2cir resolves their physical member representation.
			val argTypes = regs.map { birType(it.type) }
			BirCallInstance(instanceTarget(callOwner, null, projectedMethodKey, overrideFacts,
				externalMember, true.takeIf { isAnySlotMethod(fn) }),
				virtual = virtual, recv = recv, method = fn.name.asString(),
				sig = signature, typeArgs = referenceTypeArgs.takeIf { it.isNotEmpty() }, argTypes = argTypes,
				ret = resultType, sty = resultType, args = arguments)
		}
		val call = arrayOperator?.project(sourceReceiver.type, recv, arguments, selectedApplication)
			?: selectedFunctionApplication(fn, declaration, boundRecv.type)?.let {
				BirFunctionInvoke(it, recv, arguments, sty = resultType)
			} ?: primitiveOperation?.invoke(recv, arguments)?.copy(sty = resultType)
			?: memberVisibilityStamped(declaration, adapterCall())
		val body = if (resolvedFuncType.ret == TypeNode.Fqn("kotlin.Unit")) BirExpressionStatement(call) else BirReturn(call)
		val synthClass = BirClosureDefinition(cname, listOf(receiverStorage), invokeParams,
			resolvedFuncType.ret, listOf(body), typeParams = typeParameterDeclarations(freeTps).takeIf { freeTps.isNotEmpty() },
			semanticOwner = activeSemanticOwner ?: fileClass)
		return BirNewClosure(TypeNode.Fqn(cname), listOf(captureValue), "invoke", resolvedFuncType, synthClass, typeArgs = typeArgs)
	}
	// `Class::method` (UNbound) -> a lifted static `__mref(self, args) = self.method(args)`; the receiver
	// becomes the delegate's first parameter. Kotlin members, including the built-in array operators.
	if (dispatchIdx >= 0 && boundRecv == null && !hasExt && ownerClass != null &&
		(arrayOperator != null || !isExternalNetType(ownerClass))) {
		val effectiveIdentity = memberDeclarationIdentity
		val ps = fn.parameters.filter { it.kind == IrParameterKind.Regular }
		val lift = allocateLiftedCallable("mref")
		// The forwarder's generic vector belongs to the FIR-resolved callable-reference TYPE. The target declaration's
		// receiver owns a different `T` even when the use site substituted it with an enclosing parameter.
		val freeTps = freeTypeParams(listOf(node.type))
		val typeArgs = liftedTypeArguments(freeTps)
		val declaration = withLiftedMethodFrame(freeTps) {
			val liftedFnType = birType(node.type) as TypeNode.Fn
			val selfT = liftedFnType.params.first()
			val self = BirLocalSlot("__self")
			val bindings = ps.map { BirLocalSlot(it.name.asString()) }
			val parameters = listOf(self.parameter(selfT)) + bindings.methodParameters(liftedFnType.params.drop(1))
			val arguments = bindings.arguments()
			val liftedReferenceTypeArgs = functionReferenceTypeArgs(node, fn)
				?: error("validated function reference lost its type arguments while entering its lifted method frame")
			val target = physicalIdentityDeclaration
			val targetOwner = target.parent as? IrClass
			val externalTarget = targetOwner?.let { isExternalNetType(it) } == true
			val selectedOwner = if (externalTarget) {
				val receiverType = ((node.type as IrSimpleType).arguments.first() as IrTypeProjection).type
				selectedMemberOwner(targetOwner!!, receiverType, selectedApplication)
			} else selfT
			val signature = overloadSignature(if (externalTarget) target else fn)
			val resultType = liftedFnType.ret
			val overrideTarget = if (externalTarget) target else fn
			val overrideFacts = if (projectedMethodKey != null) null
				else inMemberDeclarationFrame(overrideTarget) { overrideDeclarations(overrideTarget) }
			val receiver = ((node.type as? IrSimpleType)?.arguments?.firstOrNull() as? IrTypeProjection)?.type
			val callE = arrayOperator?.project(requireNotNull(receiver), self.read(), arguments, selectedApplication)
				?: selectedFunctionApplication(fn, target, receiver)?.let {
					BirFunctionInvoke(it, self.read(), arguments, sty = resultType)
				} ?: primitiveOperation?.invoke(self.read(), arguments)?.copy(sty = resultType)
				?: BirCallInstance(instanceTarget(selectedOwner, effectiveIdentity, projectedMethodKey, overrideFacts,
					externalMember, true.takeIf { isAnySlotMethod(fn) }),
					virtual = virtual, recv = self.read(),
					method = fn.name.asString(),
					sig = signature, typeArgs = liftedReferenceTypeArgs.takeIf { it.isNotEmpty() }, ret = resultType,
					sty = resultType, args = arguments)
			val retT = liftedFnType.ret
			val body = if (fn.returnType.isUnit()) BirExpressionStatement(callE) else BirReturn(callE)
			liftedFunction(lift, freeTps, parameters, retT, listOf(body))
		}
		liftedMethods.add(declaration)
		return liftedDelegate(lift, resolvedFuncType, typeArgs)
	}
	// External unbound members do not enter the Kotlin-owner branch above. Their forwarder retains the
	// frontend-selected constructed owner and signature, just like an ordinary projected instance call.
	if (dispatchIdx >= 0 && boundRecv == null && !hasExt && ownerClass != null && clrName(ownerClass) != null) {
		val regs = regularParams(fn)
		val lift = allocateLiftedCallable("mref")
		val freeTps = freeTypeParams(listOf(node.type))
		val typeArgs = liftedTypeArguments(freeTps)
		val declaration = withLiftedMethodFrame(freeTps) {
			val liftedFuncType = birType(node.type) as TypeNode.Fn
			val selfT = liftedFuncType.params.first()
			val target = physicalIdentityDeclaration
			val targetOwner = target.parent as IrClass
			val receiverType = ((node.type as IrSimpleType).arguments.first() as IrTypeProjection).type
			val selectedOwner = selectedMemberOwner(targetOwner, receiverType, selectedApplication)
			val self = BirLocalSlot("__self")
			val bindings = regs.map { BirLocalSlot(it.name.asString()) }
			val parameters = listOf(self.parameter(selfT)) + bindings.methodParameters(liftedFuncType.params.drop(1))
			val arguments = bindings.arguments()
			val liftedReferenceTypeArgs = functionReferenceTypeArgs(node, fn)
				?: error("validated .NET method reference lost its type arguments in its lifted method frame")
			val call = if (flagsOperation != null)
				BirFlagsOperation(flagsOperation, selectedOwner, self.read(), arguments, regs.map { birType(it.type) }, liftedFuncType.ret)
			else BirCallInstance(instanceTarget(selectedOwner, memberDeclarationIdentity, projectedMethodKey,
				if (projectedMethodKey != null) null else inMemberDeclarationFrame(target) { overrideDeclarations(target) },
				externalMember, true.takeIf { isAnySlotMethod(fn) }),
				virtual = virtual, method = fn.name.asString(),
				sig = overloadSignature(target),
				typeArgs = liftedReferenceTypeArgs.takeIf { it.isNotEmpty() },
				argTypes = regs.map { birType(it.type) }, ret = liftedFuncType.ret, recv = self.read(),
				args = arguments)
			val body = if (fn.returnType.isUnit()) BirExpressionStatement(call) else BirReturn(call)
			liftedFunction(lift, freeTps, parameters, liftedFuncType.ret, listOf(body))
		}
		liftedMethods.add(declaration)
		return liftedDelegate(lift, resolvedFuncType, typeArgs)
	}
	return unsupported(node, "a method reference to a .NET method (`::${fn.name}`)",
		"wrap the call in a lambda instead, e.g. `{ a -> x.${fn.name}(a) }`")
}

/** Method type arguments selected by FIR for a callable reference. An empty list means a non-generic target;
 * null means a generic definition was not closed and must never reach a delegate target or forwarding call. */
internal fun BirEmitter.functionReferenceTypeArgs(
	node: IrFunctionReference,
	fn: IrSimpleFunction,
): List<TypeNode>? {
	if (fn.typeParameters.isEmpty()) return emptyList()
	val args = fn.typeParameters.indices.map { node.typeArguments.getOrNull(it) }
	if (args.any { it == null }) return null
	return args.filterNotNull().map(::birType)
}

/**
 * A suspend function reference (`::suspendFn` / `obj::suspendMethod` / `Type::suspendMethod`, typed KSuspendFunctionN)
 * -> a `newSuspendLambda` ADAPTER: the suspend lambda `{ a1..an -> target(a1..an) }` whose body is a single
 * `suspendCall`-tagged call to the referenced function. kotc emits ONLY pure Kotlin facts (the suspend `fn` funcType +
 * `suspendCall:true`); bir2cir's SuspendLambdaLowering builds the SuspendLambda state machine from this node — a plain
 * suspend `newDelegate` has no cold-suspend lowering. The lambda's params come from the reference's RESOLVED type
 * (`birType(node.type)` as a suspend `Fn`, receiver-FIRST for an unbound reference). A BOUND receiver is captured into
 * a `__recv` field (evaluated once, eagerly, at reference-creation time) through the `capValues` channel
 * SuspendLambdaLowering consumes; an UNBOUND receiver is the lambda's leading param. This is one adapter for
 * top-level/member/extension references, including members restored from a referenced DotKt assembly.
 */
private fun BirEmitter.suspendFunctionRef(
	node: IrFunctionReference, fn: IrSimpleFunction, dispatchIdx: Int,
	selection: kotc.frontend.SelectedCallDeclarations.Selected,
	externalMember: BirExternalMemberBinding?, suspension: SourceCallSuspension,
): BirExpression {
	val target = selection.declaration
	val declarationIdentity = declarationIdForPhysicalAllocation(target)
	val fnType = birType(node.type) as? TypeNode.Fn
		?: return unsupported(node, "a suspend function reference",
			"its inferred type was not a resolvable suspend function type")
	val referenceTypeArgs = functionReferenceTypeArgs(node, fn)
		?: return unsupported(node, "a generic suspend function reference",
			"its FIR-resolved call-site type arguments are incomplete")
	val boundRecv = if (dispatchIdx >= 0) node.arguments.getOrNull(dispatchIdx) else null
	val extParam = extensionReceiverParam(fn)
	val extIdx = if (extParam == null) -1 else fn.parameters.indexOf(extParam)
	val boundExt = if (extIdx >= 0) node.arguments.getOrNull(extIdx) else null
	val ownerClass = fn.parent as? IrClass
	val companionClass =
		(boundRecv as? IrGetObjectValue)?.symbol?.owner?.takeIf { it.isCompanion }
			?: ownerClass?.takeIf { it.isCompanion }
	val semanticCompanionType = boundRecv?.let(::semanticCompanionReceiverType)
	val member = fn.name.asString()
	val companionReceiver = companionReceiverCallType(fn, node)
	val ret = fnType.ret
	val virtual = fn.isVirtualInstanceMember()
	val anySlot = true.takeIf { isAnySlotMethod(fn) }
	val local = localFns[fn]
	val localFrame = local?.let { localFunctionReferenceFrame(node, fn, it) }
	// The lambda's OWN physical params = its extension receiver (when the callable type has one), then ordinary
	// params. TypeNode.Fn deliberately keeps a Kotlin extension receiver in `recv` rather than duplicating it in
	// `params`; newSuspendLambda's invoke/create protocol still receives it as physical arg0, exactly like source
	// receiver lambdas (`suspend T.() -> R`).
	val physicalParamTypes = listOfNotNull(fnType.recv) + fnType.params
	val paramBindings = physicalParamTypes.indices.map { BirLocalSlot("__p$it") }
	val parameters = paramBindings.lambdaParameters(physicalParamTypes)
	val externalCompanionOwner = companionClass?.takeIf { clrExternalOwner(it) != null }?.let { importedTypeHead(it) }
	// The adapter receiver is a value in the use-site frame, not the declaration's
	// open dispatch parameter. Close the selected owner and take its signature together.
	fun memberCall(receiver: IrType, value: BirExpression, args: List<BirExpression>): BirExpression {
		selectedFunctionApplication(fn, target, receiver)?.let { return BirFunctionInvoke(it, value, args) }
		val owner = target.parent as IrClass
		val applied = ownerSpec(owner, selectedMemberOwnerType(owner, receiver, selection.paths))
		val key = nativeDeclarationKey(target, "methodKey")
		val edges = if (declarationIdentity == null && key == null)
			inMemberDeclarationFrame(target) { overrideDeclarations(target) } else null
		val selected = instanceTarget(applied, declarationIdentity, key, edges, externalMember, anySlot, suspension)
		return BirCallInstance(selected,
			virtual = virtual, recv = value, method = member, sig = overloadSignature(target),
			typeArgs = referenceTypeArgs.takeIf { it.isNotEmpty() }, args = args, suspendCall = true,
			companionCall = true.takeIf { owner.isCompanion && externalCompanionOwner != null })
	}
	// Build (captures, capValues, bodyCall) by reference kind. The inner call MIRRORS the direct-call shape for this
	// callee so bir2cir attributes it identically; `suspendCall:true` is the fact SuspendColdLowering's FunGen segments on.
	val captures: List<BirCaptureDescriptor>; val capValues: List<BirExpression>; val bodyCall: BirExpression
	when {
		local != null -> {
			val ownParams = localFunctionOwnParams(fn)
			val bound = localFunctionBoundArguments(node, fn)
			val boundSlots = bound.indices.map { BirLocalSlot("dotkt\$bound$it") }
			val boundArguments = bound.zip(boundSlots).associate { (binding, slot) -> binding.first to slot }
			val remaining = ownParams.filter { it !in boundArguments }
			check(remaining.size == paramBindings.size) { "local suspend reference lost its frontend argument binding" }
			val arguments = remaining.zip(paramBindings).toMap()
			val capPairs = uniqueCaptureNames(
				local.captures, (paramBindings + boundSlots).mapTo(mutableSetOf()) { it.displayName }, alwaysPrefix = true)
			val capSlots = capPairs.map { (_, fieldName) -> BirLocalSlot(fieldName) }
			val capDescriptors = capPairs.zip(capSlots).map { (capture, slot) ->
				BirCaptureDescriptor(slot.displayName, captureFieldType(capture.first), binding = slot.binding)
			}
			val boundDescriptors = bound.zip(boundSlots).map { (binding, slot) ->
				BirCaptureDescriptor(slot.displayName, birType(localFrame!!.parameterTypes.getValue(binding.first)), binding = slot.binding)
			}
			captures = capDescriptors + boundDescriptors
			capValues = (local.captures.map { capValueExpr(it) } + bound.map { expr(it.second) })
			val args = (capSlots.arguments() + ownParams.map { parameter ->
				(boundArguments[parameter] ?: arguments.getValue(parameter)).read()
			})
			val sig = capPairs.map { (declaration, _) -> captureFieldType(declaration) } + ownParams.map { birType(it.type) }
			val localTypeArgs = if (local.typeParams.isEmpty()) null else localFunctionTypeArgs(local, fn, node.typeArguments)
			bodyCall = BirCallLocal(local.id, args, sig = sig, typeArgs = localTypeArgs, suspendCall = true)
		}
		extIdx >= 0 && dispatchIdx >= 0 ->
			return unsupported(node, "a suspend member extension-function reference",
				"a member extension function cannot be referenced as a callable in Kotlin")
		extIdx >= 0 && boundExt != null -> {
			// Bound top-level extension `value::ext`: capture the extension receiver exactly once, just as the
			// dispatch receiver of `value::member`; the lambda's own params are the target's regular args.
			val receiver = BirLocalSlot("__recv")
			captures = listOf(BirCaptureDescriptor(receiver.displayName, birType(boundExt.type), binding = receiver.binding))
			capValues = listOf(expr(boundExt))
			val args = listOf(receiver.read()) + paramBindings.arguments()
			bodyCall = extensionReferenceCall(node, fn, target, ret, args, suspension)
		}
		extIdx >= 0 -> {
			// Unbound top-level extension `Type::ext`: the extension receiver is the leading lambda parameter.
			if (paramBindings.isEmpty())
				return unsupported(node, "a suspend extension-function reference",
					"its inferred type carries no extension-receiver parameter")
			captures = emptyList(); capValues = emptyList()
			val args = paramBindings.arguments()
			bodyCall = extensionReferenceCall(node, fn, target, ret, args, suspension)
		}
		dispatchIdx >= 0 && boundRecv != null && ownerClass != null -> {
			// Bound member `obj::m` — receiver captured into `__recv`; all lambda params are the target's regular args.
			val receiver = BirLocalSlot("__recv")
			val args = paramBindings.arguments()
			captures = listOf(BirCaptureDescriptor(receiver.displayName, birType(boundRecv.type), binding = receiver.binding))
			capValues = listOf(expr(boundRecv))
			bodyCall = memberCall(boundRecv.type, receiver.read(), args)
		}
		dispatchIdx >= 0 && boundRecv == null && ownerClass != null -> {
			// Unbound member `Type::m` — the leading lambda param is the receiver, the rest are the target's regular args.
			if (paramBindings.isEmpty())
				return unsupported(node, "a suspend function reference",
					"its inferred type carries no dispatch-receiver parameter")
			val args = paramBindings.drop(1).arguments()
			captures = emptyList(); capValues = emptyList()
			val receiver = ((node.type as IrSimpleType).arguments.first() as IrTypeProjection).type
			bodyCall = memberCall(receiver, paramBindings.first().read(), args)
		}
		dispatchIdx < 0 && extIdx < 0 && ownerClass != null &&
			(isExternalNetType(ownerClass) || isKotlinStaticFunction(fn)) -> {
			// Kotlin 2.4 companion-block suspend members have no dispatch receiver, but they are not top-level
			// declarations: their declaring class remains the semantic owner that bir2cir must realize physically.
			// Keep the same owner-bearing call shape as a direct static invocation so the suspend adapter cannot
			// degrade to an ownerless file-facade call (whose lazy declaration has no calleeOwner in this module).
			val staticOwner = classifierHead(ownerClass)
			val args = paramBindings.arguments()
			captures = emptyList(); capValues = emptyList()
			bodyCall = staticCall(target, ownerType = staticOwner, method = member, sig = overloadSignature(fn),
				typeArgs = referenceTypeArgs.takeIf { it.isNotEmpty() }, args = args, suspension = suspension)
		}
		dispatchIdx < 0 -> {
			// Top-level `::fn` — all lambda params are the target's regular args; an owner:null static call.
			val args = paramBindings.arguments()
			captures = emptyList(); capValues = emptyList()
			bodyCall = staticCall(target, owner = BirField.Null, method = member, sig = overloadSignature(fn),
				typeArgs = referenceTypeArgs.takeIf { it.isNotEmpty() }, args = args, companionReceiver = companionReceiver,
				suspension = suspension)
		}
		else -> return unsupported(node, "a suspend function reference",
			"its receiver could not be resolved to a supported (top-level or user-member) suspend target")
	}
	// This call is authored without expr(), but its result is still the
	// selected callable reference's use-site Kotlin type, including Unit.
	val typedCall = bodyCall.withStaticType { ret }
	val body = if (ret == TypeNode.Fqn("kotlin.Unit")) BirExpressionStatement(typedCall) else BirReturn(typedCall)
	// The SM must be generic over any enclosing type params in the reference's signature (reified CLR generics); bare
	// names (bir2cir prepends `gp:`), consistent with suspendLambda().
	val freeTps = (localFrame?.typeParams
		?: freeTypeParams(listOf(node.type) + listOfNotNull(boundRecv?.type, boundExt?.type)))
		.sortedWith(compareBy<IrTypeParameter>(
			{ if (tvOf(it).scope == "type") 0 else 1 },
			{ tvOf(it).i },
		))
	val typeParameters = typeParameterDeclarations(freeTps)
	val typeArgs = liftedTypeArguments(freeTps)
	val localCompanionCaptureOwner = semanticCompanionType
		?: companionClass?.takeIf { externalCompanionOwner == null }?.let(::classifierHead)
	return BirNewSuspendLambda(arity = physicalParamTypes.size,
		captures = captures, params = parameters, suspendRet = ret,
		typeParams = typeParameters, body = listOf(body), funcType = fnType,
		capValues = capValues, typeArgs = typeArgs, externalCompanionOwner = externalCompanionOwner, companionCaptureOwner = localCompanionCaptureOwner)
}

/**
 * Builds the forwarding call shared by bound/unbound, ordinary/suspend top-level extension references. The receiver
 * is already the first item in [callArgs]. A dll2klib declaration carries its referenced file-facade identity in
 * `@ClrExternal`; a source-graph declaration keeps `owner:null` plus `calleeOwner`. Generic references carry their
 * call-site-instantiated type arguments so bir2cir/ilemit can bind the physical method consistently.
 */
private fun BirEmitter.extensionReferenceCall(
	node: IrFunctionReference,
	fn: IrSimpleFunction,
	target: IrSimpleFunction,
	ret: TypeNode,
	callArgs: List<BirExpression>,
	suspension: SourceCallSuspension = sourceCallSuspension(target),
): BirCallStatic {
	val extensionIndex = fn.parameters.indexOfFirst { it.kind == IrParameterKind.ExtensionReceiver }
	val receiverType = node.arguments.getOrNull(extensionIndex)?.type
		?: ((node.type as? IrSimpleType)?.arguments?.firstOrNull() as? IrTypeProjection)?.type
	val collectionView = collectionReceiverView(target, receiverType)
	val refTps = fn.typeParameters
	val refTaArgs = refTps.indices.map { node.typeArguments.getOrNull(it) }
	val hasRefTa = refTps.isNotEmpty() && refTaArgs.all { it != null }
	val refTa = if (!hasRefTa) null else refTaArgs.map { birType(it!!) }
	val externalFileClass = clrExternalOwnerType(target)
	if (externalFileClass != null) {
		val extRecvParam = extensionReceiverParam(fn)!!
		val declShapeTypes = (listOf(extRecvParam) + regularParams(fn))
			.map { birType(it.type) }
		return staticCall(target, ownerType = externalFileClass, method = fn.name.asString(), typeArgs = refTa,
			shapeTypes = declShapeTypes.takeIf { hasRefTa }, argTypes = declShapeTypes.takeUnless { hasRefTa },
			ret = ret.takeUnless { hasRefTa }, args = callArgs, suspension = suspension, collectionReceiverView = collectionView)
	}
	return staticCall(target, owner = BirField.Null, method = fn.name.asString(), sig = overloadSignature(fn),
		typeArgs = refTa, ret = ret.takeIf { hasRefTa }, args = callArgs, suspension = suspension, collectionReceiverView = collectionView)
}

/**
 * A BOUND extension-function reference `expr::extFn` -> a CAPTURE-CLASS lift, identical to a capturing lambda
 * `{ args -> expr.extFn(args) }`. A closed static delegate over the ext forwarder is not ilverify-clean (ECMA-335 wants
 * `ldnull` as a static-method delegate target), so we synthesize a closure with a single `__recv` field holding the
 * eagerly-evaluated receiver, whose INSTANCE `invoke(args)` forwards to `extFn(__recv, args)` — the SAME `newClosure`
 * shape `lambda()` emits for a capturing lambda (bir2cir's ClosureSynthesis assembles the class; ilemit binds the
 * delegate over the instance method: `ldftn instance invoke` + `newobj Func` — verifiable). The forwarding CALL mirrors
 * the UNBOUND ext-forwarder's inner call exactly (owner:null stdlib/this-module ext, or ownerType:fileClass for a
 * referenced-assembly facade ext), so bir2cir attributes it identically to a direct top-level ext call.
 */
private fun BirEmitter.boundExtFnRef(node: IrFunctionReference, fn: IrSimpleFunction, target: IrSimpleFunction, boundExt: IrExpression): BirExpression {
	val fnType = birType(node.type) as? TypeNode.Fn
		?: return unsupported(node, "this bound extension-function reference",
			"its inferred type was not a resolvable KFunction type")
	// The bound type carries only the REMAINING args (the receiver is already bound), so `fnType.params` = the delegate's
	// params = the `invoke` method's params. The captured receiver's field type comes from the receiver expression.
	val selfT = birType(boundExt.type)
	val regTypes = fnType.params
	val retT = fnType.ret
	val retVoid = retT == TypeNode.Fqn("kotlin.Unit")
	val cname = "dotkt\$${synthScope}\$Closure${closureCounter++}"
	val bindings = regTypes.indices.map { BirLocalSlot("__a${it + 1}") }
	val invokeParams = bindings.lambdaParameters(regTypes)
	val receiverStorage = closureCaptureStorage("__recv", selfT)
	editOrigins?.recordBoundReference(node, receiverStorage.sourceFieldId)
	// The closure must be GENERIC over any enclosing type params referenced by the captured receiver or the invoke
	// signature (reified CLR generics) — mirrors `lambda()`'s freeTps over capture+param+ret types.
	val nodeTypeArgs = (node.type as? IrSimpleType)?.arguments?.mapNotNull { (it as? IrTypeProjection)?.type }.orEmpty()
	val freeTps = freeTypeParams(listOf(boundExt.type) + nodeTypeArgs)
	val typeArgs = liftedTypeArguments(freeTps)
	val recvArg = receiverStorage.readClosureCapture(TypeNode.Fqn(cname, typeArgs))
	val callArgs = listOf(recvArg) + bindings.arguments()
	val callE = extensionReferenceCall(node, fn, target, retT, callArgs)
	val forwardBody = if (retVoid) BirExpressionStatement(callE) else BirReturn(callE)
	val synthClass = BirClosureDefinition(cname, listOf(receiverStorage), invokeParams, retT, listOf(forwardBody),
		typeParams = typeParameterDeclarations(freeTps).takeIf { freeTps.isNotEmpty() }, semanticOwner = activeSemanticOwner ?: fileClass)
	return BirNewClosure(TypeNode.Fqn(cname), listOf(expr(boundExt)), "invoke", fnType, synthClass, typeArgs = typeArgs)
}

/**
 * An ADAPTER callable reference (`ADAPTER_FOR_CALLABLE_REFERENCE`): the frontend has already synthesized a fn with a
 * REAL body that forwards to the reflection target with the correct receiver + return coercion (`MutableCollection.add`
 * referenced as `(E) -> Unit` -> `{ receiver.add(p0) }`, the Boolean result discarded to Unit). We emit that body
 * VERBATIM as a lambda/closure — the SAME shape `lambda()` produces for an `IrFunctionExpression` — so the faithful
 * member `callInstance` and its coercion survive, instead of the naive `hasExt` branches misreading the adapter's
 * synthesized extension receiver as a top-level extension (`callStatic owner:null`, the #84 G `static method not found`).
 * The adapter presents its bound instance as a receiver param: a BOUND receiver (its `node.arguments[idx]` is present)
 * is captured into a field; an UNBOUND receiver becomes a leading `invoke` param. Regular params are the remaining
 * `invoke` params. This subsumes bound/unbound member/extension adapters uniformly (the frontend already resolved the
 * inner call shape in the body). Suspend adapters pass the same bound operands to [suspendLambda].
 */
internal fun BirEmitter.adapterRef(node: IrFunctionReference, fn: IrSimpleFunction): BirExpression {
	val bound = fn.parameters.mapIndexedNotNull { i, p -> node.arguments.getOrNull(i)?.let { p to it } }.toMap()
	val fnType = (birType(node.type) as? TypeNode.Fn) ?: funcTypeOf(fn)
	if (fnType.suspend) return suspendLambda(fn, fnType, bound)
	val captures = bound.keys.toList() + capturedVars(fn)
	val invokeDecls = fn.parameters.filterNot { it in bound }
	if (captures.isNotEmpty()) {
		return capturingClosure(fn, fnType, captures, invokeDecls, bound)
	}
	// Keep the synthetic vector deterministic in the source frame (type params before method params, then position).
	// `liftedTypeArguments` separately applies the CURRENT lexical substitution, and ClosureSynthesis uses that explicit
	// correspondence to rebind every payload occurrence into the synthesized class's dense type-parameter frame.
	val freeTps = freeTypeParams(invokeDecls.map { it.type } + listOf(fn.returnType) + bodyTypeOperands(fn))
		.sortedWith(compareBy({ if (tvOf(it).scope == "type") 0 else 1 }, { tvOf(it).i }))
	val typeArgs = liftedTypeArguments(freeTps)
	val lift = allocateLiftedCallable("mref")
	val declaration = withLiftedMethodFrame(freeTps) { withLocalBindingFrame {
		val liftedFnType = (birType(node.type) as? TypeNode.Fn) ?: funcTypeOf(fn)
		val liftedParams = invokeDecls.zip(liftedFnType.params).map { (parameter, type) ->
			bindLocalParameter(parameter).parameter(type)
		}
		val body = withFreshLambdaLocalFunctionIds(fn) {
			sourceBodyStatements(fn.body)
		}
		liftedFunction(lift, freeTps, liftedParams, liftedFnType.ret, body)
	} }
	liftedMethods.add(declaration)
	return liftedDelegate(lift, fnType, typeArgs)
}

/**
 * The materialization of a delegate accessor's compiler-synthesized `KProperty` argument (a `getValue`/
 * `setValue`/`provideDelegate` 2nd arg, IR origin `PROPERTY_REFERENCE_FOR_DELEGATE`) -> `new
 * kotlin.reflect.ClrPropertyStub(name)`, the REAL emitted stdlib name-only impl of `KProperty<Any?>`
 * (KCallable.name + KAnnotatedElement.annotations). Kotlin's own delegate convention only ever reads `.name`
 * off this argument in ordinary bodies — never get()/set()/invoke() — so this cheap stub (not the full
 * `propertyRef` lift below) is always correct for it. Replaces the retired `dotkt$KPropertyImpl` synthetic.
 */
internal fun BirEmitter.kPropertyStub(name: String): BirNew {
	val owner = compilerStdlibType("kotlin.reflect.ClrPropertyStub", listOf(OBJ))
	val text = TypeNode.Fqn("kotlin.String")
	val signature = listOf(text)
	return BirNew(type = owner, argTypes = signature,
		args = listOf(BirConstant(type = text, value = BirLiteral.TextLiteral(name))),
		constructorDeclarationId = stdlibConstructorId(owner.name, signature))
}

/**
 * A genuine callable reference to a property (`::x`, `obj::p`, `Type::p`) -> a lifted class implementing the
 * REAL emitted stdlib `kotlin.reflect.KProperty0`/`KMutableProperty0`/`KProperty1`/`KMutableProperty1<…>`
 * interface (mirrors `samConversion`: a KProperty interface has no faithful .NET delegate representation, so
 * this is a lifted CLASS via `new`, not a `newDelegate`). `node.type` already carries FIR's resolved interface
 * identity + its (possibly generic) V/T arguments — reused verbatim as both the `interfaces` entry and the
 * get/set param types, so a captured enclosing generic (`Box<T>::value`) resolves through the SAME `birType`/
 * `typeArgSubst` machinery any other reference does (no separate remap here).
 *
 * Supported scope: a TOP-LEVEL property (`::x`), a MEMBER property either BOUND (`obj::p`, receiver captured in a
 * field) or UNBOUND (`Type::p`, receiver becomes the `get`/`set`'s own leading param), and a TOP-LEVEL extension
 * property in its bound/unbound forms — including generic and referenced-assembly accessors. A MEMBER extension
 * property with both dispatch and extension receivers (`KProperty2`) is a clean deferral. `@ClrField` member
 * references use the backing-field path below. The compiler-synthesized KProperty argument of a
 * delegate's getValue/setValue/provideDelegate needs only the metadata stub, selected by its IR origin.
 */
internal fun BirEmitter.propertyRef(node: IrPropertyReference): BirExpression {
	if (node.origin == IrStatementOrigin.PROPERTY_REFERENCE_FOR_DELEGATE)
		return kPropertyStub(node.symbol.owner.name.asString())
	// A TOP-LEVEL extension property reference (`obj::extProp` bound, or `Type::extProp` unbound) IS supported: it
	// lowers below through a static `<name>` accessor call carrying the ext receiver as the leading arg, MIRRORING
	// the top-level ext-property value-read path in `call()` (#21). Only a genuine KProperty2 — a MEMBER extension
	// property with BOTH a dispatch AND an extension receiver, inexpressible as a plain callable in Kotlin — stays
	// unsupported. Test the accessor's PARAMETER SHAPE, not the bound ARGUMENT (a bound test is null for an UNBOUND
	// ref, so it would misclassify an unbound top-level ext ref).
	val extAccessor = node.getter?.owner ?: node.setter?.owner
	// `extensionReceiverParam`, not a raw parameter-kind scan: a COMPANION EXTENSION has no receiver parameter,
	// and a cross-module one only appears to declare one because fir2ir's lazy declaration builder adds it back
	// (see [isCompanionExtensionCallee]). Reading the raw kind here sent `C::bar` for a `companion val C.bar`
	// down the top-level-extension path, whose accessor call then dereferenced that absent parameter.
	val hasExtRecv = extAccessor?.let { extensionReceiverParam(it) } != null
	val hasDispatchRecv = extAccessor?.parameters?.any { it.kind == IrParameterKind.DispatchReceiver } == true
	if (hasExtRecv && hasDispatchRecv)
		return unsupported(node, "this property reference",
			"a member extension-receiver property reference (KProperty2) has no supported lowering yet")
	val prop = node.symbol.owner
	val companionReceiver = kotc.frontend.ClrCompanionExtensions.receiverTypeAtUse(sourcePathOf(node), node.startOffset, node.endOffset)
	val companionExtension = isCompanionExtensionCallee(prop) || companionReceiver != null
	// A `const val` / `@ClrField` member property has PLAIN-BACKING-FIELD storage (no get_/set_
	// accessor slot) —
	// its get/set below read/write the field directly (`field`/`setFieldExpr`), the SAME nodes the
	// ordinary member-property access path emits for these (BirEmitterCalls). `fieldBacked` gates that in readBody/
	// setMethod; everything else (interface identity, receiver capture, generics) is shared with the accessor path.
	val getterFn = node.getter?.owner ?: prop.getter
		?: return unsupported(node, "this property reference", "the referenced property has no getter")
	val fieldBacked = prop.isConst || isClrField(prop)
	val setterFn = if (prop.isVar) (node.setter?.owner ?: prop.setter) else null
	val declClass = getterFn.parent as? IrClass
	val name = prop.name.asString()
	val boundRecv = propRefDispatchReceiver(node)
	// The bound EXTENSION receiver of a top-level ext-property reference (`obj::extProp`) — null when UNBOUND
	// (`Type::extProp`). Indexed off the getter/setter's ExtensionReceiver parameter slot (mirrors
	// propRefDispatchReceiver, one receiver-kind over).
	val extBoundRecv: IrExpression? = if (hasExtRecv) run {
		val params = (node.getter?.owner ?: node.setter?.owner)?.parameters
		val idx = params?.indexOfFirst { it.kind == IrParameterKind.ExtensionReceiver } ?: -1
		if (idx in 0 until node.arguments.size) node.arguments[idx] else null
	} else null
	// dll2klib carries the physical file-class owner directly on the projected property.
	val externalExtPropFileClass = if (hasExtRecv) clrExternalOwnerType(prop) else null
	// A property whose Kotlin declaration has static storage needs no captured singleton receiver. In particular,
	// `object O { const val X = ... }; O::X` is a KProperty0 over a CLR static Literal field even though FIR supplies
	// the object value as a dispatch receiver. Preserve that storage fact here instead of turning the reference into
	// an instance-field access to the literal. This is still Kotlin-level classification; bir2cir owns the carrier
	// and final CLR field representation.
	val storageClass = prop.parent as? IrClass
	val hasStaticStorage = storageClass != null && !hasExtRecv && hasStaticPropertyStorage(storageClass, prop)
	// Kotlin 2.4's wrapper getter for an object `const val` can omit its DispatchReceiver parameter even though the
	// property reference retains the authored receiver expression in a sparse argument slot. Parameter-kind lookup
	// therefore cannot recover it. For an object declaration, a single supplied argument is precisely that bound
	// object receiver; keep it solely for eager evaluation, never as the CLR field receiver.
	val staticReceiverToEvaluate = if (!hasStaticStorage) null else
		boundRecv ?: if (storageClass?.kind == ClassKind.OBJECT) node.arguments.filterNotNull().singleOrNull() else null
	// The receiver captured into the lift's `__recv` field for a BOUND reference: the dispatch receiver (a member
	// property) or the extension receiver (a top-level ext property). Only one is ever present. Static storage does not
	// need a captured value, but Kotlin still evaluates an authored bound receiver exactly once at reference creation;
	// that evaluation is preserved in the valueBlock returned below.
	val capturedRecv = if (hasStaticStorage) null else boundRecv ?: extBoundRecv
	val freeTps = freeTypeParams(listOf(node.type) + listOfNotNull(capturedRecv?.type))
	// The construction lives in the enclosing method/type frame, while the lifted property's declaration owns a
	// fresh type-parameter frame. Preserve the former before rebinding every definition-side rendering to `type#i`.
	// ilemit must never guess that a `method#i` embedded in a generated type really meant its `type#i`.
	val constructionTypeArgs = freeTps.map { typeArgSubst[it] ?: tvOf(it) }
	val constructionPropertyInterface = birType(node.type) as? TypeNode.Fqn
		?: return unsupported(node, "this property reference",
			"its inferred type was not a KProperty/KMutableProperty interface")
	val constructionRecvType = if (capturedRecv != null) birType(capturedRecv.type) else null
	val constructionArgs = if (capturedRecv != null) listOf(expr(capturedRecv)) else emptyList()
	val staticReceiverEvaluation = staticReceiverToEvaluate?.let { expr(it) }
	val savedTypeSubst = freeTps.associateWith { typeArgSubst[it] }
	freeTps.forEachIndexed { index, parameter -> typeArgSubst[parameter] = TypeNode.Tv("type", index) }
	return try {
	// This is a semantic companion receiver capture, not an arbitrary object capture. bir2cir consumes the marker
	// when it chooses the companion's physical representation.
	val companionCaptureClass = if (capturedRecv == null) null else
		(boundRecv as? IrGetObjectValue)?.symbol?.owner?.takeIf { it.isCompanion }
			?: declClass?.takeIf { it.isCompanion }
	val semanticCompanionType = capturedRecv?.let(::semanticCompanionReceiverType)
	val importedCompanion = companionCaptureClass?.let { importedTypeHead(it) }
	// Imported captures already carry the selected classifier in their types and
	// values. The marker is only for placing a companion defined in this module.
	val companionCaptureOwner = if (importedCompanion == null)
		semanticCompanionType ?: companionCaptureClass?.let(::classifierHead) else null

	val ifaceSpec = birType(node.type) as TypeNode.Fqn
	val ifaceArgs = ifaceSpec.args.orEmpty()
	val propertyInterface = node.type.classifierOrNull?.owner as IrClass
	// Synthesized implementations must carry the same resolved override facts as authored methods.
	fun propertySlotOverrides(member: String): List<BirOverride> {
		val slot = propertyInterface.declarations.filterIsInstance<IrSimpleFunction>()
			.single { it.name.asString() == member }
		return liftedOverrideDeclarations(slot, node.type, ifaceSpec)
	}
	val arity0 = ifaceSpec.name == "kotlin.reflect.KProperty0" || ifaceSpec.name == "kotlin.reflect.KMutableProperty0"
	val vType = ifaceArgs.lastOrNull() ?: OBJ
	val recvTypeNode = ifaceArgs.getOrNull(0).takeIf { !arity0 }   // KProperty1/KMutableProperty1's T (unbound only)
	// A STATIC property reference — `C::v` for a Kotlin 2.4 `companion { val v }`, or a direct static declaration from
	// a CLR reference KLIB — is a KProperty0/KMutableProperty0 with NOTHING captured: there is no receiver to bind,
	// and Kotlin 2.4's fake accessor wrapper declares a synthetic dispatch parameter the reference does not fill.
	// Classify from the resolved callable-reference type plus the declaration's own static fact, not that wrapper
	// parameter. A real companion-OBJECT instance member reference captures its singleton and stays on the bound
	// path below; its `const val` is the deliberate exception because that declaration has static storage.
	val staticProperty = arity0 && capturedRecv == null && declClass != null && !hasExtRecv &&
		(isExternalNetType(declClass) || hasStaticStorage)
	val staticPropertyOwner = when {
		!staticProperty -> null
		isExternalNetType(declClass!!) -> importedTypeHead(declClass)
		else -> classifierHead(storageClass ?: declClass!!)
	}
	if (staticProperty && staticPropertyOwner == null)
		return unsupported(node, "this static property reference", "its declaring owner identity is missing")

	// BOUND (KProperty0, receiver captured in `__recv`) vs UNBOUND (KProperty1, receiver = the get/set's leading
	// param), for BOTH a member property (`declClass != null`) and a top-level extension property (`hasExtRecv`).
	// A top-level NON-ext property (`::x`) is neither — it stays the plain static-field/get_ path below.
	val bound = arity0 && capturedRecv != null && (declClass != null || hasExtRecv)
	val unbound = !arity0 && (declClass != null || hasExtRecv)
	val cname = "dotkt\$${synthScope}\$PropRef${propertyReferenceCounter++}"
	val captureOwner = TypeNode.Fqn(cname, liftedTypeArguments(freeTps))

	val receiverStorage = capturedRecv?.takeIf { bound }?.let {
		BirFieldDeclaration("__recv", birType(it.type), sourceFieldId = allocateSourceStorageId())
	}
	val propertyStorageId = sourceFieldId(prop.backingField)
	val recordedOwner = if (unbound && declClass != null) kotc.frontend.SelectedCallDeclarations.referenceOwnerAt(
		sourcePathOf(node), node.endOffset, name,
	) else null
	val nativeFieldKey = nativeDeclarationKey(prop, "fieldKey")
	fun recvExprIn(receiver: BirLocalSlot?): BirExpression = when {
		receiverStorage != null -> BirFieldGet(captureOwner, BirThis(), receiverStorage.name,
			sourceFieldId = receiverStorage.sourceFieldId)
		receiver != null -> receiver.read()
		else -> BirThis()
	}
	val memberOwner: TypeNode = when {
		staticProperty -> kotc.frontend.ClrStaticOwners.at(sourcePathOf(node), node.endOffset, name, "get")
			?.let(::birType) ?: staticPropertyOwner!!
		fieldBacked && !hasExtRecv && (bound || unbound) -> {
			val receiverType = if (bound) boundRecv!!.type else
				((node.type as? IrSimpleType)?.arguments?.firstOrNull() as? IrTypeProjection)?.type
					?: error("field property reference '$name' has no receiver type")
			fieldDeclarationOwner(getterFn, receiverType)
		}
		else -> OBJ
	}
	// A top-level EXTENSION property: its getter/setter is a static `<name>` accessor (a `prop:get`/`prop:set` marker
	// carrying the ext receiver as its leading arg), NOT an instance `get_/set_` slot. Mirror the direct value-read
	// path: local/stdlib accessors use `owner:null`; a restored DotKt accessor carries its metadata-derived file class.
	// In both cases kotc projects the resolved Kotlin accessor identity and bir2cir chooses the CLR accessor shape.
	fun extAccessorCall(isSetter: Boolean, receiver: BirLocalSlot?, valueArg: BirExpression?): BirCallStatic {
		val kind = if (isSetter) "set" else "get"
		val recvArg = recvExprIn(receiver)
		val args = listOfNotNull(recvArg, valueArg)
		// The `sig` overload key MUST match the accessor being called: the setter's param list is [recv, value], the
		// getter's is [recv]. Using the getter's sig for `prop:set` would key a same-name `var`-ext-property overload
		// to the wrong slot.
		val sigFn = if (isSetter) setterFn!! else getterFn
		val receiverType = extBoundRecv?.type
			?: ((node.type as? IrSimpleType)?.arguments?.firstOrNull() as? IrTypeProjection)?.type
		val collectionView = collectionReceiverView(callableDeclaration(sigFn), receiverType)
		// A generic extension property reference carries the property accessor's OWN resolved type arguments on the
		// reference node (`List<Int>::lastIndex` -> T=Int). Thread them onto the forwarded accessor call exactly as the
		// direct value-read path does, so bir2cir/ilemit close the generic method rather than seeing an open `!!T`.
		val refTps = sigFn.typeParameters
		val refTaArgs = refTps.indices.map { node.typeArguments.getOrNull(it) }
		val hasRefTa = refTps.isNotEmpty() && refTaArgs.all { it != null }
		val refTa = if (!hasRefTa) null else refTaArgs.map { birType(it!!) }
		val retT = if (isSetter) TypeNode.Fqn("kotlin.Unit") else vType
		if (externalExtPropFileClass != null) {
			val extRecvParam = extensionReceiverParam(sigFn)!!
			val declShapeTypes = (listOf(extRecvParam) + regularParams(sigFn))
				.map { birType(it.type) }
			return if (hasRefTa)
				staticCall(sigFn, ownerType = externalExtPropFileClass, method = name, prop = kind, typeArgs = refTa,
					shapeTypes = declShapeTypes, args = args, collectionReceiverView = collectionView)
			else
				staticCall(sigFn, ownerType = externalExtPropFileClass, method = name, prop = kind, argTypes = declShapeTypes,
					ret = retT, args = args, collectionReceiverView = collectionView)
		}
		return staticCall(sigFn, owner = BirField.Null, method = name, prop = kind, sig = overloadSignature(sigFn),
			typeArgs = refTa, ret = retT.takeIf { hasRefTa }, args = args, collectionReceiverView = collectionView)
	}
	fun accessorCall(isSetter: Boolean, receiver: BirLocalSlot?, extraArg: BirExpression?): BirExpression {
		val fn = if (isSetter) setterFn!! else getterFn
		val virtual = fn.isVirtualInstanceMember()
		val args = listOfNotNull(extraArg)
		val kind = if (isSetter) "set" else "get"
		// A lifted access must retain the same selected declaration and instantiated override edges as a direct
		// access. The fake override's dispatch owner alone does not identify the declaration's storage or slot.
		val declaration = callableDeclaration(fn)
		val selectedClass = declaration.parent as IrClass
		// A recorded lookup-only application takes precedence for binding; the lift still captures
		// or accepts the receiver type authored at the reference site.
		val receiverType = recordedOwner ?: boundRecv?.type
			?: ((node.type as? IrSimpleType)?.arguments?.firstOrNull() as? IrTypeProjection)?.type
			?: error("Selected property reference has no receiver type")
		if (!isSetter) enumPropertyRead(declaration, receiverType) { recvExprIn(receiver) }?.let { return it }
		val declarationIdentity = declarationIdForPhysicalAllocation(declaration)
		val key = nativeDeclarationKey(declaration, "methodKey")
		val ownCompanion = bound && selectedClass === companionCaptureClass
		val selectedOwner = when {
			key != null -> externalMemberDeclarationOwner(declaration, receiverType)
			ownCompanion && importedCompanion != null -> importedCompanion
			ownCompanion && semanticCompanionType != null -> semanticCompanionType
			else -> ownerSpec(selectedClass, selectedMemberOwnerType(selectedClass, receiverType))
		}
		val externalCompanion = true.takeIf { ownCompanion && importedCompanion != null }
		return BirCallInstance(instanceTarget(selectedOwner, declarationIdentity, key,
			if (key != null) null else inMemberDeclarationFrame(declaration) { overrideDeclarations(declaration) },
			clrExternalMember(declaration), null),
			virtual = virtual, recv = recvExprIn(receiver),
			method = name, prop = kind, sig = overloadSignature(declaration),
			args = args, companionCall = externalCompanion)
	}
	// A field-backed member property (`@ClrField`) reads/writes its backing field directly — the SAME
	// `field`/`setFieldExpr` shapes the ordinary member-access path emits — over the lift's receiver
	// (bound = the captured `__recv` field, unbound = the `receiver` param).
	fun fieldAccess(isSetter: Boolean, receiver: BirLocalSlot?, valueArg: BirExpression?): BirExpression = when {
		isSetter -> BirFieldSetExpression(ownerType = memberOwner, recv = recvExprIn(receiver), name = name,
			value = checkNotNull(valueArg), sourceFieldId = propertyStorageId, nativeFieldKey = nativeFieldKey)
		// Like a direct read's call.type, the selected property's result belongs to the use-site frame.
		// The open getter's return type belongs to the field's declaring class, not to this lift.
		else -> BirFieldGet(ownerType = memberOwner, recv = recvExprIn(receiver), name = name,
			ret = if ((memberOwner as? TypeNode.Fqn)?.args != null) vType else null,
			sourceFieldId = propertyStorageId, nativeFieldKey = nativeFieldKey)
	}
	fun staticPropertyAccess(isSetter: Boolean, valueArg: BirExpression?): BirExpression {
		val owner = memberOwner
		if (fieldBacked) return if (isSetter)
			BirStaticFieldSet(ownerType = owner, name = name, value = checkNotNull(valueArg), sourceFieldId = propertyStorageId, nativeFieldKey = nativeFieldKey)
		else BirStaticFieldGet(ownerType = owner, name = name, ret = vType, sourceFieldId = propertyStorageId, nativeFieldKey = nativeFieldKey)
		val kind = if (isSetter) "set" else "get"
		val fn = if (isSetter) setterFn!! else getterFn
		val args = listOfNotNull(valueArg)
		val argTypes = if (isSetter) listOf(vType) else emptyList()
		val ret = if (isSetter) TypeNode.Fqn("kotlin.Unit") else vType
		return staticCall(fn, ownerType = owner, method = name, prop = kind, argTypes = argTypes,
			ret = ret, args = args)
	}
	fun companionExtensionAccess(isSetter: Boolean, valueArg: BirExpression?): BirExpression {
		val targetAccessor = if (isSetter) setterFn!! else getterFn
		val externalOwner = clrExternalOwnerType(targetAccessor) ?: clrExternalOwnerType(prop)
		val owner = externalOwner ?: TypeNode.Fqn(fileClassOf(prop))
		// A projected accessor can retain the source @ClrField annotation. The selected CLR field key,
		// not that annotation or a deserialized backing field, identifies a projected storage access.
		val accessorId = if (externalOwner == null) null else carriedDeclarationId(targetAccessor)
		val methodKey = nativeDeclarationKey(targetAccessor, "methodKey")
		val selectedAccessor = accessorId != null || methodKey != null
		val storage = if (externalOwner != null) !selectedAccessor && nativeFieldKey != null
			else if (isSetter) writesAsStaticField(prop) else readsAsStaticField(prop)
		if (storage) {
			val placement = companionReceiver.takeIf { externalOwner == null }
			return if (isSetter)
				BirStaticFieldSet(owner, name, checkNotNull(valueArg), companionReceiver = placement, sourceFieldId = propertyStorageId, nativeFieldKey = nativeFieldKey)
			else if (isLateinitProperty(prop))
				BirLateinitGet(ownerType = owner, static = true, name = name, companionReceiver = placement,
					sourceFieldId = propertyStorageId)
			else BirStaticFieldGet(ownerType = owner, name = name, companionReceiver = placement, sourceFieldId = propertyStorageId, nativeFieldKey = nativeFieldKey)
		}
		val fn = targetAccessor
		val args = listOfNotNull(valueArg)
		return staticCall(fn, owner = BirField.Value(owner), method = name, prop = if (isSetter) "set" else "get",
			sig = overloadSignature(fn), args = args, companionReceiver = companionReceiver.takeUnless { selectedAccessor })
	}

	fun readMethod(method: String): BirFunctionDeclaration {
		val receiver = if (unbound) BirLocalSlot("receiver") else null
		val read = when {
			companionExtension -> companionExtensionAccess(false, null)
			hasExtRecv -> extAccessorCall(false, receiver, null)
			staticProperty -> staticPropertyAccess(false, null)
			declClass != null && fieldBacked -> fieldAccess(false, receiver, null)
			declClass == null -> {
				// A top-level property uses its selected static field or accessor, including the imported facade.
				val owner = clrExternalOwnerType(prop) ?: TypeNode.Fqn(fileClassOf(prop))
				if (readsAsStaticField(prop))
					BirStaticFieldGet(ownerType = owner, name = name, sourceFieldId = propertyStorageId, nativeFieldKey = nativeFieldKey)
				else staticCall(getterFn, owner = BirField.Value(owner), method = name, prop = "get",
					sig = overloadSignature(getterFn), args = emptyList())
			}
			else -> accessorCall(false, receiver, null)
		}
		// The lift acts on behalf of the already-resolved source access, including friend and lexical visibility.
		val readBody = BirReturn(memberVisibilityStamped(getterFn, read))
		return BirFunctionDeclaration(name = method, isStatic = false, isOverride = true, isVirtual = true,
			params = listOfNotNull(receiver?.parameter(recvTypeNode ?: OBJ)), ret = vType,
			body = listOf(readBody), overrides = propertySlotOverrides(method))
	}
	val getMethod = readMethod("get")
	// KProperty0/KProperty1's declared supertype `() -> V`/`(T) -> V` gives them a REAL fake-overridden `invoke`
	// abstract member on the property interface itself. The lifted class must implement it too, with the same body as `get`
	// (mirrors JVM's `PropertyReferenceImpl.invoke() = get()`).
	val invokeMethod = readMethod("invoke")

	val mutableReference = ifaceSpec.name == "kotlin.reflect.KMutableProperty0" || ifaceSpec.name == "kotlin.reflect.KMutableProperty1"
	val setMethod = setterFn?.takeIf { mutableReference }?.let { setter ->
		val receiver = if (unbound) BirLocalSlot("receiver") else null
		val value = BirLocalSlot("value")
		val write = when {
			companionExtension -> companionExtensionAccess(true, value.read())
			hasExtRecv -> extAccessorCall(true, receiver, value.read())
			staticProperty -> staticPropertyAccess(true, value.read())
			declClass != null && fieldBacked -> fieldAccess(true, receiver, value.read())
			declClass == null -> {
				val owner = clrExternalOwnerType(prop) ?: TypeNode.Fqn(fileClassOf(prop))
				if (writesAsStaticField(prop))
					BirStaticFieldSet(owner, name, value.read(), sourceFieldId = propertyStorageId, nativeFieldKey = nativeFieldKey)
				else staticCall(setter, owner = BirField.Value(owner), method = name, prop = "set",
					sig = overloadSignature(setter), args = listOf(value.read()))
			}
			else -> accessorCall(true, receiver, value.read())
		}
		val setBody = BirExpressionStatement(memberVisibilityStamped(setter, write))
		val setParams = listOfNotNull(receiver?.parameter(recvTypeNode ?: OBJ), value.parameter(vType))
		BirFunctionDeclaration(name = "set", isStatic = false, isOverride = true, isVirtual = true,
			params = setParams, ret = TypeNode.Fqn("kotlin.Unit"), body = listOf(setBody), overrides = propertySlotOverrides("set"))
	}

	// KCallable.name + KAnnotatedElement.annotations are NOT re-synthesized here: the lifted class extends the real
	// stdlib `kotlin.reflect.ClrPropertyStub<V>(name)` (which provides `name` + `annotations get()=emptyList()`),
	// so it only implements the KProperty0/1 slots ClrPropertyStub lacks (get/set/invoke). Consolidates onto the
	// stdlib impl instead of duplicating a bare-name `emptyList` call. The lift already implements KProperty<V> via
	// its KProperty0/1 interface, so the ClrPropertyStub<V>:KProperty<V> base is a CLR-legal diamond.
	val stubBase = compilerStdlibType("kotlin.reflect.ClrPropertyStub", listOf(vType))
	val stubBaseArg = BirConstant(type = TypeNode.Fqn("kotlin.String"), value = BirLiteral.TextLiteral(name))

	val fields = listOfNotNull(receiverStorage)
	val ctorSlots = fields.map { BirLocalSlot(it.name) }
	val ctorParams = fields.zip(ctorSlots) { field, slot -> slot.parameter(field.type) }
	val ctorBody = fields.zip(ctorSlots) { field, slot ->
		BirSetField(captureOwner, BirThis(), field.name, slot.read(), sourceFieldId = field.sourceFieldId)
	}
	val constructorId = allocateLiftedDeclarationId()

	val methods = listOfNotNull(getMethod, invokeMethod, setMethod)
	// The lifted constructor delegates to ClrPropertyStub(String). Keep that Kotlin declaration identity beside
	// the arguments so bir2cir, which owns the CLR representation, can resolve and stamp the exact target ctor.
	val stubDelegationSig = listOf(TypeNode.Fqn("kotlin.String"))
	val definition = BirClassDefinition(name = cname, generated = true, companionCaptureOwner = companionCaptureOwner,
		typeParams = typeParameterDeclarations(freeTps).takeIf { freeTps.isNotEmpty() }, semanticOwner = activeSemanticOwner ?: fileClass,
		base = stubBase, interfaces = listOf(ifaceSpec), fields = fields,
		ctors = listOf(BirConstructor(ctorParams, listOf(stubBaseArg), ctorBody, declarationId = constructorId,
			delegationSig = stubDelegationSig,
			delegationDeclarationId = stdlibConstructorId(stubBase.name, stubDelegationSig))), methods = methods)
	liftedTypes.add(definition)

	val classType = if (freeTps.isEmpty()) TypeNode.Fqn(cname) else TypeNode.Fqn(cname, constructionTypeArgs)
	val ctorSig = if (bound) listOf(constructionRecvType!!) else emptyList()
	// This is the complete Kotlin-side fact bir2cir needs when the value later fills a function slot. It deliberately
	// carries the KProperty interface identity instead of asking the representation layer to rediscover semantics from
	// the generated class name, interfaces, or method body.
	val creation = BirNew(type = classType, argTypes = ctorSig, args = constructionArgs,
		constructorDeclarationId = constructorId,
		companionCaptureOwner = companionCaptureOwner, propertyFunction = BirPropertyFunction(constructionPropertyInterface))
	if (staticReceiverEvaluation != null)
		kotc.bir.BirValueBlock(stmts = listOf(kotc.bir.BirExpressionStatement(expr = staticReceiverEvaluation)), result = creation)
	else creation
	} finally {
		freeTps.forEach { parameter ->
			val previous = savedTypeSubst[parameter]
			if (previous == null) typeArgSubst.remove(parameter) else typeArgSubst[parameter] = previous
		}
	}
}

internal fun BirEmitter.closureCaptureStorage(name: String, type: TypeNode, outer: Boolean? = null): BirCaptureDescriptor =
	BirCaptureDescriptor(name, type, outer = outer, sourceFieldId = allocateSourceStorageId())

internal fun BirCaptureDescriptor.readClosureCapture(owner: TypeNode.Fqn, sty: TypeNode? = null): BirFieldGet =
	BirFieldGet(owner, BirThis(), name, outer = outer, sty = sty, sourceFieldId = sourceFieldId)

/** Free value references in a lambda / local-fun body (referenced but not declared inside) = its captured vars. */
internal fun BirEmitter.capturedVars(fn: IrSimpleFunction): List<IrValueDeclaration> =
	functionCaptures.getOrPut(fn) { scanFunctionCaptures(fn) }

// The whole-module ref-cell prepass should not populate the per-file projection cache.
internal fun BirEmitter.scanFunctionCaptures(fn: IrSimpleFunction): List<IrValueDeclaration> =
	captureScan(fn.body, fn.parameters, guard = newCycleGuard())

/**
 * A LOCAL declaration — a `fun` kotc lifts to a file-class static, or a class/object it lifts to a top-level
 * synthetic type. Both take their captures as leading by-value parameters supplied by the CALL / CONSTRUCTION site
 * ([liftLocalFn], [liftLocalClass]), so reaching one is itself a capture of everything it captures, which is why the
 * scans below must recognize it exactly.
 *
 * The frontend states the fact directly: a `fun`/class declared in statement position carries `Local` visibility (a
 * MEMBER of a local class does not — it keeps its declared visibility). Testing it is O(1) and touches no lazily
 * materialized member list — and unlike a test on the IR `parent`, it does not have to special-case `init { }`, where
 * the enclosing CLASS is the parent because `IrAnonymousInitializer` cannot be a declaration parent. It also matches a
 * class nested inside a local class, which is harmless here: such a class is only reachable through its local
 * enclosing one, whose captures the scan already collects.
 */
internal fun isLocalDeclaration(d: IrDeclarationWithVisibility): Boolean =
	d.visibility.delegate == org.jetbrains.kotlin.descriptors.Visibilities.Local

/**
 * Index lexical local-function ownership before any BIR fact is rendered. Capture analysis and synthetic-type
 * discovery may ask for a ref-cell representation while the enclosing method signature/body is still being
 * prepared, before [localFunctionDecl] reaches the declaration statement. The declaration edge therefore has to be
 * available as a file-level semantic fact up front; bir2cir must not recover it later from a body or generated name.
 *
 * A lambda's IrSimpleFunction is carried by IrFunctionExpression rather than being a lexical `localFun` declaration.
 * Traverse its body to find declarations inside it, but do not assign the lambda function itself a localFun id.
 */
internal fun BirEmitter.indexLocalFunctionOwnership(file: IrFile) {
	fun register(fn: IrSimpleFunction) {
		val localId = localFunctionIds.getOrPut(fn) { "local${scopeCounter++}" }
		fn.body?.acceptVoid(object : IrVisitorVoid() {
			override fun visitElement(element: IrElement) {
				when (element) {
					is IrFunctionExpression, is IrSimpleFunction, is IrClass -> return
					is IrVariable -> localFunctionOwnerByVariable[element] = localId
				}
				element.acceptChildrenVoid(this)
			}
		})
	}
	file.acceptVoid(object : IrVisitorVoid() {
		override fun visitElement(element: IrElement) {
			when (element) {
				is IrFunctionExpression -> {
					element.function.body?.acceptChildrenVoid(this)
					return
				}
				is IrSimpleFunction -> if (isLocalDeclaration(element)) register(element)
				is IrLocalDelegatedProperty -> {
					localDelegates[element.getter] = element
					element.setter?.let { localDelegates[it] = element }
				}
			}
			element.acceptChildrenVoid(this)
		}
	})
}

/**
 * Render a second projection of one IR subtree with fresh lexical declaration ids. Default expressions are projected
 * once into their metadata carrier and may be projected again at same-module omitting call sites. Those are distinct
 * BIR declaration instances even when FIR/IR reuses the same [IrSimpleFunction] object; retaining the first ids would
 * put two `localFun` declarations with one id in the module. Keep the relation explicit in kotc and restore the primary
 * projection afterwards -- bir2cir must never infer clone boundaries from bodies or generated names.
 */
internal inline fun <T> BirEmitter.withClonedLocalFunctionIds(root: IrElement, block: () -> T): T {
	val functions = ArrayList<IrSimpleFunction>()
	val seenFunctions = java.util.Collections.newSetFromMap(
		java.util.IdentityHashMap<IrSimpleFunction, Boolean>(),
	)
	root.acceptVoid(object : IrVisitorVoid() {
		override fun visitElement(element: IrElement) {
			// IrFunctionExpression carries its function as a declaration payload rather than an ordinary child on this
			// visitor path. Enter the lambda body explicitly, matching indexLocalFunctionOwnership, so declarations in a
			// default lambda receive the carrier projection's ids too.
			if (element is IrFunctionExpression) {
				element.function.body?.acceptChildrenVoid(this)
				return
			}
			if (element is IrSimpleFunction && isLocalDeclaration(element) && seenFunctions.add(element))
				functions.add(element)
			element.acceptChildrenVoid(this)
		}
	})
	if (functions.isEmpty()) return withLocalBindingFrame(block)

	val savedFunctionIds = java.util.IdentityHashMap<IrSimpleFunction, String>()
	val primaryVariableOwners = java.util.IdentityHashMap<IrVariable, String>()
	for (fn in functions) {
		// A default-value IR subtree may be materialized lazily and therefore need its declaration identity before the
		// file pre-indexer has encountered that exact IR object. Allocate BOTH identities here in kotc: the primary id
		// remains attached to the executable projection, while the fresh id is used only for this carrier projection.
		// This is declaration bookkeeping at the semantic producer, not a compatibility recovery in a lower layer.
		val primaryId = localFunctionIds.getOrPut(fn) { "local${scopeCounter++}" }
		savedFunctionIds[fn] = primaryId
		val cloneId = "local${scopeCounter++}"
		localFunctionIds[fn] = cloneId
		fn.body?.acceptVoid(object : IrVisitorVoid() {
			override fun visitElement(element: IrElement) {
				when (element) {
					is IrFunctionExpression, is IrSimpleFunction, is IrClass -> return
					is IrVariable -> {
						val primaryOwner = localFunctionOwnerByVariable[element] ?: primaryId
						primaryVariableOwners[element] = primaryOwner
						localFunctionOwnerByVariable[element] = cloneId
					}
				}
				element.acceptChildrenVoid(this)
			}
		})
	}
	try {
		return withLocalBindingFrame(block)
	} finally {
		for ((fn, id) in savedFunctionIds) localFunctionIds[fn] = id
		for ((variable, owner) in primaryVariableOwners)
			localFunctionOwnerByVariable[variable] = owner
	}
}

private fun newCycleGuard(): MutableSet<IrElement> =
	java.util.Collections.newSetFromMap(java.util.IdentityHashMap<IrElement, Boolean>())

/**
 * The free value references under [body] — referenced anywhere inside, declared outside — given the declarations
 * [ownParams] that the scanned entity itself introduces. Shared by the lambda/local-fun scan ([capturedVars]) and the
 * object-literal / local-class scan ([capturedVarsForObject]) so both see the same capture set: they lift the same
 * kinds of body and must agree, or one of them emits a reference to a value its frame never received.
 *
 * Reaching a LOCAL declaration contributes its own captures (recursively): the lift passes them as leading arguments
 * at the reaching site, so a body that merely calls `bump()` — never mentioning `bump`'s `n` — must still have `n` in
 * scope, and likewise a body that only constructs a local class whose member writes `n`. [guard] holds the
 * declarations currently being scanned, so a cycle stops instead of recursing forever; the captures of a declaration
 * already on that stack are collected by the frame that entered it.
 */
private fun BirEmitter.captureScan(
	body: IrElement?,
	ownParams: List<IrValueDeclaration>,
	guard: MutableSet<IrElement>,
): List<IrValueDeclaration> {
	val declared = java.util.Collections.newSetFromMap(java.util.IdentityHashMap<IrValueDeclaration, Boolean>())
	ownParams.forEach { declared.add(it) }
	val referenced = LinkedHashSet<IrValueDeclaration>()
	fun reachLocalFunction(callee: IrSimpleFunction) {
		if (!isLocalDeclaration(callee) || !guard.add(callee)) return
		referenced.addAll(captureScan(callee.body, callee.parameters, guard))
		guard.remove(callee)
	}
	fun reachLocalClass(cls: IrClass) {
		if (!isLocalDeclaration(cls) || !guard.add(cls)) return
		referenced.addAll(captureScan(cls, emptyList(), guard))
		guard.remove(cls)
	}
	body?.acceptVoid(object : IrVisitorVoid() {
		override fun visitElement(element: IrElement) {
			when (element) {
				is IrVariable -> declared.add(element)
				// A nested lambda/local-fun's own parameters are declared there, not captured by this body.
				is IrValueParameter -> declared.add(element)
				is IrGetValue -> referenced.add(element.symbol.owner)
				is IrSetValue -> referenced.add(element.symbol.owner)
				// A reached declaration contributes all free bindings, including enclosing receivers.
				is IrCall -> {
					val callee = element.symbol.owner
					reachLocalFunction(callee)
					// Omitted local defaults are evaluated by the caller. Their free
					// values belong to this frame; earlier parameters do not.
					if (isLocalDeclaration(callee)) callee.parameters.forEachIndexed { index, parameter ->
						if (element.arguments.getOrNull(index) != null) return@forEachIndexed
						val default = parameter.defaultValue?.expression ?: return@forEachIndexed
						if (guard.add(default)) {
							referenced.addAll(captureScan(default, callee.parameters, guard))
							guard.remove(default)
						}
					}
				}
				// A callable reference reaches the same declaration as a direct call/construction. The adapter
				// object emitted for `::localFun` / `::LocalClass` must receive the target's transitive captures,
				// so capture reachability is defined by the referenced declaration edge, not by invocation syntax.
				is IrFunctionReference -> when (val target = element.symbol.owner) {
					is IrSimpleFunction -> reachLocalFunction(target)
					is IrConstructor -> (target.parent as? IrClass)?.let(::reachLocalClass)
				}
				// CONSTRUCTING a local class / object expression is the same transitive capture one boundary over:
				// `liftLocalClass`/`blockExpr` prepend its captures as ctor arguments AT THIS SITE, so a body that only
				// does `L().go()` must hold whatever `L` captures. A DELEGATING construction (`class B : A()`, and an
				// object literal's `super()`) reaches a capturing base the same way — its captures are prepended to the
				// base call — so a derived local class must capture whatever its local base does.
				is IrConstructorCall, is IrDelegatingConstructorCall ->
					((element as IrFunctionAccessExpression).symbol.owner.parent as? IrClass)
						?.let(::reachLocalClass)
			}
			element.acceptChildrenVoid(this)
		}
	})
	return referenced.filter { it !in declared }
}

/**
 * Free outer values captured by an object literal or a local class: any value referenced anywhere in it
 * (method bodies + property initializers, and the captures of any local `fun` those call) but declared OUTSIDE it.
 * The object's own receivers, parameters and locals are excluded by declaration identity.
 */
internal fun BirEmitter.capturedVarsForObject(anon: IrClass): List<IrValueDeclaration> =
	captureScan(anon, emptyList(), guard = newCycleGuard().also { it.add(anon) })

/** Value declarations assigned (IrSetValue) anywhere under a node (for capture invariants). */
internal fun BirEmitter.mutatedIn(node: IrElement): Set<IrValueDeclaration> {
	val out = java.util.Collections.newSetFromMap(java.util.IdentityHashMap<IrValueDeclaration, Boolean>())
	node.acceptChildrenVoid(object : IrVisitorVoid() {
		override fun visitElement(element: IrElement) {
			if (element is IrSetValue) out.add(element.symbol.owner)
			element.acceptChildrenVoid(this)
		}
	})
	return out
}

/** Preferred field spelling only; receiver role and capture selection are independent. */
private fun captureFieldName(d: IrValueDeclaration): String =
	if (d.name.asString() == "<this>") "__outer" else d.name.asString()

/**
 * Capture (decl, name) pairs, each name unique against [taken] and against the pairs already produced.
 *
 * A capture normally keeps its own Kotlin name — that is what each projected capture has always emitted, and what a reader
 * expects to see — unless something else already owns that name in the same namespace, in which case it moves into a
 * `cap$` prefix Kotlin source cannot spell. Set [alwaysPrefix] where the namespace cannot be enumerated up front:
 * a local function's captures become PARAMETERS in its eventual MethodDef, and ilemit resolves a `{k:local}` read
 * against body locals before parameters in one flat map (Emitter.Expressions/Bodies), so a body local declared
 * anywhere inside that method would
 * shadow a like-named capture parameter from that point on. A lifted CLASS has no such problem: its captures are
 * FIELDS, read through `this`, and the names they must avoid are exactly its own fields and constructor parameters.
 *
 * Generated prefixes are a readable disjoint namespace for source identifiers, but callers must still seed [taken]
 * with every other name in the target frame because generated IR can introduce compiler-owned names. Downstream
 * consumers use the emitted field/parameter identity carried by the BIR use sites and never infer capture semantics
 * from a preferred spelling.
 */
internal fun BirEmitter.uniqueCaptureNames(
	captured: List<IrValueDeclaration>,
	taken: MutableSet<String> = HashSet(),
	alwaysPrefix: Boolean = false,
): List<Pair<IrValueDeclaration, String>> {
	return captured.map { decl ->
		val name = captureFieldName(decl)
		val unique = generateSequence(if (alwaysPrefix) 1 else 0) { it + 1 }
			.map { if (it == 0) name else if (it == 1) "cap\$$name" else "cap\$$name\$${it - 1}" }
			.first { it !in taken }
		taken.add(unique)
		decl to unique
	}
}

/** [uniqueCaptureNames] for a lifted CLASS: its captures become fields beside the class's own fields, and leading
 *  parameters of every constructor beside that constructor's own parameters. */
internal fun BirEmitter.captureFieldPairs(
	klass: IrClass, captured: List<IrValueDeclaration>,
): List<Pair<IrValueDeclaration, String>> {
	val taken = HashSet<String>()
	klass.declarations.forEach { d ->
		when (d) {
			is IrProperty -> d.backingField?.let { taken.add(it.name.asString()) }
			is IrField -> taken.add(d.name.asString())
			is IrConstructor -> d.parameters.forEach { taken.add(it.name.asString()) }
			else -> {}
		}
	}
	return uniqueCaptureNames(captured, taken)
}

/** A construction input consumes the enclosing binding itself (the cell for a ref-cell variable). */
internal fun BirEmitter.capValueExpr(d: IrValueDeclaration): BirExpression = selectValueBinding(d).operand

// A lifted callable's synthetic arguments are executable operands in the caller's
// frame. Unlike closure storage initializers, they can be spilled across a later
// suspending argument and need their own use-site type.
internal fun BirEmitter.captureArgument(d: IrValueDeclaration): kotc.bir.BirExpression =
	capValueExpr(d).withStaticType { captureFieldType(d) }

/**
 * The lambda's value parameters in DELEGATE (physical `FunctionN` type-argument) order — everything but the
 * dispatch receiver, in `IrFunction.parameters` order, which fir2ir already lays out as the physical sequence:
 * CONTEXT parameters, then the EXTENSION RECEIVER, then the regular params. `context(A) B.(D) -> E` is
 * `@ExtensionFunctionType Function3<A, B, D, E>` — the contexts come BEFORE the receiver, so the IR order IS the
 * delegate order and no re-sorting is needed. A receiver lambda `Scope.() -> Unit` is `Function1<Scope, Unit>`, so
 * its receiver is the first delegate argument (and the body's implicit-receiver refs resolve to it). Keeping this
 * consistent with `birType`'s view of the function type (which derives args from the FunctionN type arguments,
 * receiver and contexts alike) is what makes `build { ... }` receiver-lambda DSLs and context function types work.
 */
internal fun BirEmitter.orderedLambdaParams(fn: IrSimpleFunction): List<IrValueParameter> =
	fn.parameters.filter { it.kind != IrParameterKind.DispatchReceiver }

/** The function type `fn` for a lambda's Kotlin signature, in the physical delegate shape [orderedLambdaParams]
 *  defines. When the Kotlin type is an EXTENSION function type its FIRST physical argument rides `fn.recv` and the
 *  rest ride `fn.params` — that is what `birType` produces reading `@ExtensionFunctionType FunctionN<A1..An,R>`
 *  (recv = A1, params = A2..An), so a lambda's `funcType` and its target use one physical delegate signature.
 *  For `context(A) B.(D) -> E` that puts the CONTEXT in `recv` and the real receiver in `params[0]`: the labels
 *  diverge from Kotlin's roles, but the PHYSICAL projection (`recv` prepended to `params` by `DelegateParams`) is
 *  the correct `A, B, D` — and physical agreement is the whole contract of this node. A non-extension context
 *  function type (`context(A) (D) -> E` = `Function2<A, D, E>`) has no recv and carries `[A, D]` in params.
 *  A `suspend` lambda sets `fn.suspend=true`, carrying the suspend FACT for the SM builder. bir2cir ERASES a suspend
 *  `fn` to `object` wherever it appears in a TYPE slot; only the `funcType` node key itself keeps it. */
internal fun BirEmitter.funcTypeOf(fn: IrSimpleFunction): TypeNode.Fn {
	val physical = orderedLambdaParams(fn).map { birTypeDeleg(it.type) }
	val isExtType = (extensionReceiverParam(fn) != null)
	val recv = if (isExtType) physical.firstOrNull() else null
	val ps = if (isExtType) physical.drop(1) else physical
	return TypeNode.Fn(fn.isSuspend, funcRetTypeOf(fn.returnType), ps, recv)
}

/**
 * A function type's RETURN, preserving generic-parameter nullability: a `(T) -> R?` slot emits `nullable(tv)`
 * (the Kotlin FACT that the func's return is nullable — otherwise LOST for an unconstrained generic). bir2cir
 * CONSUMES the marker (a nullable-marked func return lowers to `object`, the erased CLR rep).
 */
internal fun BirEmitter.funcRetTypeOf(t: IrType): TypeNode {
	if (t.isUnit()) return TypeNode.Fqn("kotlin.Unit")
	// birTypeDeleg already wraps a nullable core as `{t:nullable,of:...}` (uniform birType), incl. a nullable `tv`.
	return birTypeDeleg(t)
}

/**
 * Like `birType`, for a delegate (Func/Action) signature slot. `KProperty*` is NO LONGER erased to Any here
 * (#70): it is a REAL emitted stdlib interface now (KPropertyClr.kt), not a `dotkt$KProperty` synthetic
 * TypeBuilder, so a `Delegates.observable`/`vetoable` callback's `(KProperty<*>, T, T) -> Unit` param carries
 * its real generic identity like any other stdlib interface in a Func/Action slot.
 */
internal fun BirEmitter.birTypeDeleg(t: IrType): TypeNode {
	// A Unit PARAM must be the real Unit VALUE identity, not `void` (a void param is invalid metadata); the RETURN
	// context special-cases Unit before calling this. The @/referenced-Unit decision is now bir2cir's.
	if (t.isUnit()) return TypeNode.Fqn("kotlin.Unit")
	return birType(t)
}

/** An invoke formal's selected identity and its projected type. Render once
 * the declaration shape (lambda payload or lifted method) is known. */
internal class BoundLambdaParameter(val binding: BirLocalSlot, val type: TypeNode) {
	fun lambdaParameter() = binding.lambdaParameter(type)
	fun methodParameter() = binding.parameter(type)
}

internal fun BirEmitter.bindLambdaParameters(params: List<IrValueParameter>): List<BoundLambdaParameter> =
	params.filter { it.kind != IrParameterKind.DispatchReceiver }
		// A `Unit`-typed PARAMETER must be the real Unit VALUE identity, not `void` (invalid metadata).
		.map { p ->
			val ty = if (p.type.isUnit()) TypeNode.Fqn("kotlin.Unit") else birTypeDeleg(p.type)
			BoundLambdaParameter(bindLocalParameter(p), ty)
		}

/** Bind the extension receiver before the ordinary formals; its generated name is display only. */
internal fun BirEmitter.bindLambdaReceiver(fn: IrSimpleFunction) {
	extensionReceiverParam(fn)?.let { bindLocalParameter(it, receiverFrameName(fn, "__recv")) }
}

/** Project a local function as a lexical BIR declaration; captures remain explicit leading parameters. */
internal fun BirEmitter.localFunctionDecl(fn: IrSimpleFunction): BirLocalFunction = withLocalBindingFrame {
	// This is a BIR declaration identity, not a CLR method name. InlineSplice alpha-renames cloned ids so they remain
	// unique within the BIR file; bir2cir assigns a fresh compiler-reserved physical name per materialization.
	val localId = localFunctionIds[fn] ?: error("local function ownership was not indexed before BIR emission")
	// Captured vars (incl. the enclosing `this`) become leading params; the call site prepends their values.
	val captures = capturedVars(fn)
	// A local fn's OWN value parameters = its regular params PLUS its dispatch/extension receiver. A callable-reference
	// ADAPTER (`ADAPTER_FOR_CALLABLE_REFERENCE`) whose bound receiver is an ExtensionReceiver param `receiver` references
	// that param by name in its body, so it MUST be emitted as a leading method param, in declaration order (receivers
	// precede regulars); filtering to Regular alone drops it and orphans a `receiver.f(p0)` body ref — the dangling-
	// `receiver` IrSanity fault (kotc consumes the RAW fir2ir form, before UpgradeCallableReferences would flatten
	// receivers to Regular). Captures are DISTINCT (outer decls, prepended before these). Bind the declaration's own
	// extension receiver by IR identity, not its `<this>` spelling or position among those captures.
	// The ORDER is the call site's: receivers (dispatch then extension) ahead of the [isValueParameter] sequence
	// (contexts then regulars), because the caller emits `capArgs + recvArgs + filledArgs(call)` in exactly that shape.
	// IR order would interleave a context parameter BETWEEN the two receivers (fir2ir orders dispatch/context/extension/
	// regular), which for a `context(c) fun T.f()` local would put the context value in the extension receiver's slot.
	val ownValueParams = localFunctionOwnParams(fn)
	bindLambdaReceiver(fn)
	ownValueParams.forEach { bindLocalParameter(it) }
	// A local fn referencing an enclosing type parameter (in a capture, its own params/receivers, its return, or a TYPE
	// OPERAND in its body such as `x is R` / `R::class`) becomes a GENERIC static method — reified CLR generics, same as
	// a capturing closure class, which scans `bodyTypeOperands` for exactly the same reason. The call site (callStatic)
	// passes the enclosing type params as type arguments. Missing a body-only operand here would also leave a `tv` this
	// lift cannot name in its own frame (see `_syntheticTypeArgs` below).
	val freeTps = freeTypeParams(localFunctionTypeOperands(fn, captures, bodyTypeOperands(fn)))
	localFns[fn] = BirEmitter.LocalFunctionFact(localId, captures, freeTps)
	// Preserve the declaration-to-enclosing-frame relation before giving the declaration an independent dense frame.
	// These values are not declaration identities: nested functions can both legitimately own `method#0`.
	val syntheticOrigins = freeTps.map { typeArgSubst[it] ?: tvOf(it) }
	// This lift puts the captures in the method's PARAMETER namespace, beside the fn's own value params — and a
	// transitive capture arrives from ANOTHER body, where its name may resolve to a different declaration than it does
	// here (`fun bump() { n++ }` called by `fun addTwice(n: Int)`). Uniquing keeps the wrong binding from happening.
	val capPairs = uniqueCaptureNames(captures, ownValueParams.mapTo(HashSet()) { localBinding(it).displayName },
		alwaysPrefix = true).map { (declaration, name) -> declaration to BirLocalSlot(name) }
	// Bind the helper's leading capture parameters only while emitting its body. The caller must
	// still supply each capture from the enclosing binding, which may itself be a closure field.
	val savedCaptureSubst = capPairs.associate { (decl, _) -> decl to captureSubst[decl] }
	// Register cell identities before changing frames, but render their arguments in the receiving method's frame.
	capPairs.forEach { (decl, _) -> if (isRefCell(decl) || (decl is IrVariable && decl.isVar)) refTypeName(decl) }
	val savedTypeSubst = freeTps.associateWith { typeArgSubst[it] }
	freeTps.forEachIndexed { index, parameter -> typeArgSubst[parameter] = TypeNode.Tv("method", index) }
	capPairs.forEach { (decl, binding) ->
		captureSubst[decl] = SelectedValueBinding.CapturedLocal(binding)
	}
	val capParams: List<BirParameter>
	val ownParams: List<BirParameter>
	val body: List<BirStatement>
	val ret: TypeNode
	val typeParams: List<TypeParameterDeclaration>?
	try {
		capParams = capPairs.map { (decl, binding) ->
			val type = captureFieldType(decl)
			val shared = if (decl is IrVariable && decl.isVar && !isRefCell(decl)) refType(decl) else null
			binding.parameter(type, sharedCellType = shared)
		}
		ownParams = ownValueParams.map { localBinding(it).parameter(birType(it.type)) }
		body = sourceBodyStatements(fn.body)
		ret = birType(fn.returnType)
		typeParams = typeParameterDeclarations(freeTps).takeIf { freeTps.isNotEmpty() }
	} finally {
		capPairs.forEach { (decl, _) ->
			val previous = savedCaptureSubst[decl]
			if (previous != null) captureSubst[decl] = previous else captureSubst.remove(decl)
		}
		freeTps.forEach { parameter ->
			val previous = savedTypeSubst[parameter]
			if (previous != null) typeArgSubst[parameter] = previous else typeArgSubst.remove(parameter)
		}
	}
	// The declaration has an independent dense method frame, but bir2cir must still partition those slots between the
	// eventual CLR owner's type parameters and the moved method's remaining parameters. Preserve that positional
	// relation to the lexical frame explicitly. Two source parameters owned by different declarations can both have
	// source index 0, so deriving it later from source indices would alias them. This is consumed before CIR.
	val synthTvs = syntheticOrigins.takeIf { freeTps.isNotEmpty() }
	// The nested declaration itself is the ownership fact. The declaration id is referenced only by callLocal /
	// localFunRef nodes in this lexical subtree; neither a FileClass nor a CLR owner is named in BIR.
	val decl = BirFunctionDeclaration(sourceName = fn.name.asString(), isStatic = true, isOverride = false, isVirtual = false,
		typeParams = typeParams, syntheticTypeArgs = synthTvs, mods = functionModifiers(fn), suspendRet = ret.takeIf { fn.isSuspend },
		params = capParams + ownParams, ret = ret, body = body)
	editOrigins?.record(fn, "local-function", localId)
	// A captured T and the local's own U can both have source position zero.
	BirLocalFunction(localId, decl, freeTps.takeIf { it.isNotEmpty() }?.map { lexicalBinder(it) })
}

// A class lifted on first use belongs to its declaration, even when first encountered
// in a caller filling a default. Apply the caller's substitution only at construction.
internal fun BirEmitter.emitLiftedClass(klass: IrClass, captured: List<IrValueDeclaration>) {
	liftedTypes.add(withDefaultTypeFrame(DefaultTypeFrame()) {
		sourceClassDefinition(klass, captureFieldPairs(klass, captured), captureEnclosingGenerics = true, generated = true)
	})
}

/**
 * Lift a function-local class to a top-level synthetic type. Referenced outer locals (incl. the enclosing
 * `this`) become leading ctor params / capture fields; construction sites prepend those values (see the
 * IrConstructorCall handler). Returns a no-op statement (the declaration emits nothing inline).
 */
internal fun BirEmitter.liftLocalClass(klass: IrClass): kotc.bir.BirStatement {
	// Rendering a signature may have named the class without lifting its definition.
	if (localClassCaptures.containsKey(klass)) return kotc.bir.BirBlock(emptyList())
	if (klass.isAnonymousObject) typeName(klass)
	else anonNames[klass] = "dotkt\$${klass.name.asString()}\$${scopeCounter++}"
	val captured = capturedVarsForObject(klass)
	// Writing a captured outer local from the class is heap ref-celled the SAME way the lambda/object path is: the
	// module-wide ref-cell scan (BirEmitter.indexModule, run before ANY file is emitted) promoted every
	// captured-and-mutated `var` to a shared `dotkt$Ref<T>`, so `isRefCell(it)` is true here whatever root we are
	// under — a method, a constructor/init block, an initializer expression — and the class reads/writes the shared
	// cell. The shape is SUPPORTED; reaching the branch below means an assigned capture was not a mutable local, which valid
	// frontend IR cannot produce: a Kotlin parameter cannot be assigned.
	if (captured.any { it in mutatedIn(klass) && !isRefCell(it) })
		return kotc.bir.BirExpressionStatement(invariantBroken(klass,
			"a local class writes a captured outer variable that was not promoted to a heap ref-cell"))
	// A local class that references an enclosing type parameter (in a capture field, its supertype/bounds, or a member
	// signature/body operand) is lifted GENERICALLY over those params — reified CLR generics, exactly as the lifted
	// object-literal path (blockExpr) does. `captureEnclosingGenerics` runs sourceClassDefinition's structural scan, which records
	// `liftedClassFrames[klass]`; each `new L()` site (IrConstructorCall) instantiates the flattened class with the
	// enclosing args from that record. A non-generic local class captures nothing and lifts unchanged.
	// Register BEFORE emitting the class: a member of this class may CONSTRUCT it (or a subclass may delegate to its
	// ctor) while `sourceClassDefinition` is running, and that construction site reads this record to prepend the capture arguments.
	localClassCaptures[klass] = captured
	emitLiftedClass(klass, captured)
	return kotc.bir.BirBlock(emptyList())
}

/** The scoped semantic companion classifier of a receiver whose class is a Kotlin companion, else null. The marker
 * names the companion declaration itself; a receiver type may already render its physical carrier. A
 * dll2klib-projected companion names its physical carrier and is not a semantic companion value. */
private fun BirEmitter.semanticCompanionReceiverType(receiver: IrExpression): TypeNode.Fqn? {
	val companion = receiver.type.classifierOrNull?.owner as? IrClass ?: return null
	if (!companion.isCompanion || importedTypeHead(companion) != null) return null
	return classifierHead(companion)
}
