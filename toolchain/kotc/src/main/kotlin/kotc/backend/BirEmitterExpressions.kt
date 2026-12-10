package kotc.backend

import kotc.bir.TypeNode
import kotc.bir.BirLocal
import kotc.bir.BirThis
import kotc.bir.BirBreak
import kotc.bir.BirContinue
import kotc.bir.BirGoto
import kotc.bir.*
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
import org.jetbrains.kotlin.ir.expressions.IrCall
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
import org.jetbrains.kotlin.ir.expressions.IrReturnableBlock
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
import org.jetbrains.kotlin.ir.expressions.IrLocalDelegatedPropertyReference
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
import org.jetbrains.kotlin.ir.util.fqNameWhenAvailable
import org.jetbrains.kotlin.ir.util.resolveFakeOverride
import org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI
import org.jetbrains.kotlin.ir.types.IrType
import org.jetbrains.kotlin.ir.types.classFqName
import org.jetbrains.kotlin.ir.types.classifierOrNull
import org.jetbrains.kotlin.ir.symbols.IrTypeParameterSymbol
import org.jetbrains.kotlin.ir.types.isNothing
import org.jetbrains.kotlin.ir.types.isUnit
import org.jetbrains.kotlin.ir.types.isMarkedNullable
import org.jetbrains.kotlin.ir.util.fqNameWhenAvailable
import org.jetbrains.kotlin.ir.IrFileEntry
import org.jetbrains.kotlin.cli.common.messages.MessageCollector
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageLocation
import java.io.File

// BIR expression rendering: an IrExpression -> a BIR JSON node (extension on BirEmitter).
// Array classifiers retain their component classifier at runtime. Unlike an
// ordinary generic application, Array<Array<T>> therefore depends on reified T.
private fun IrType.hasReifiedRuntimeOperand(): Boolean {
    (classifierOrNull as? IrTypeParameterSymbol)?.let { return it.owner.isReified }
    if (classFqName?.asString() != "kotlin.Array") return false
    val element = ((this as? IrSimpleType)?.arguments?.singleOrNull() as? IrTypeProjection)?.type
    return element?.hasReifiedRuntimeOperand() == true
}

//
// #122: stamp the FRONTEND-RESOLVED static type `sty` (the instantiated `node.type`, incl. smart-cast refinement,
// generic args and nullability) at this single chokepoint. bir2cir's StaticType CONSUMES it — reading an operand's
// Kotlin static type off `sty` — instead of RE-deriving a callee's return type by re-doing overload resolution
// against the ref.dll (the no-re-resolution-downstream invariant). Stamped ONLY on the value-node kinds StaticType
// reads a return/static type from (`local`, `callLocal`, `callStatic`, `callInstance`, `field`, `lateinitGet`, `staticField`);
// the STRUCTURAL kinds (cast/const/new/conv/arrayGet/…) already carry their own type slot, so they need no stamp.
// A pass-through arm (e.g. coercion-to-Unit returning its already-stamped argument) keeps that argument's `sty`.
// Presence of the typed fact, not a JSON prefix or property order, prevents a second stamp.
internal fun BirEmitter.expr(node: IrExpression): BirExpression {
	// A value the ENCLOSING call's evaluation plan bound (§2.7): every reader renders as that binding's `bindRef` read.
	planReads[node]?.let { return it }
	// Only a CALL can supply values that need a plan; everything else renders straight through.
	if (node !is org.jetbrains.kotlin.ir.expressions.IrFunctionAccessExpression) {
		val rendered = exprInner(node)
		val withMember = if (node is IrGetField) memberFieldStamped(node.symbol.owner, rendered) else rendered
		return styStamped(node.type, withMember)
	}
	val (plan, s) = withCallPlan(node) {
		val rendered = exprInner(node)
		// A local delegate accessor is spliced. Its body already carries the operator's visibility.
		val withMember = if (node is IrCall && node.symbol.owner in localDelegates) rendered else memberVisibilityStamped(node, rendered)
		styStamped(node.type, withMember)
	}
	return plan.wrap(s, birType(node.type))
}

/**
 * A default/inline body can cross an assembly before bir2cir selects its physical CLR owner. Preserve the frontend
 * fact that a function access targets a private/protected/internal declaration; the consuming bir2cir can then author a
 * caller-side UnsafeAccessor without rediscovering Kotlin lexical privilege from a CLR reference.
 */
private fun BirEmitter.memberVisibilityStamped(
	node: org.jetbrains.kotlin.ir.expressions.IrFunctionAccessExpression,
	s: BirExpression,
): BirExpression = memberVisibilityStamped(
	node.symbol.owner as? org.jetbrains.kotlin.ir.declarations.IrDeclarationWithVisibility ?: return s,
	s,
	preserveDeclaration = node is IrCall && node.superQualifierSymbol != null,
)

/** The callable-reference path is not an [IrFunctionAccessExpression], but carries the same resolved declaration. */
internal fun BirEmitter.memberVisibilityStamped(
	target: org.jetbrains.kotlin.ir.declarations.IrDeclarationWithVisibility,
	expression: BirExpression,
	preserveDeclaration: Boolean = false,
): BirExpression {
	// External-member and field emission select the inherited declaration. Ordinary
	// Kotlin calls retain the accessed owner, whose substituted descriptor frame must
	// stay paired with that owner. Use the same frontend origin/storage facts here.
	val member = (target as? IrSimpleFunction)?.let {
		val declaration = if (it.isFakeOverride) it.resolveFakeOverride() ?: it else it
		val owner = declaration.parent as? IrClass
		val field = declaration.correspondingPropertySymbol?.owner?.let(::isClrField) == true
		if (field || owner?.let(::isExternalNetType) == true) declaration else it
	} ?: target
	val property = (member as? IrSimpleFunction)?.correspondingPropertySymbol?.owner
	val s = expression.withNativeFieldKey(property?.let { nativeDeclarationKey(it, "fieldKey") })
	val visibility = visOf(member)
	val restricted = visibility == "private" || visibility == "protected" || visibility == "internal"
	if (!restricted && !preserveDeclaration) return s
	// Projected CLR fields are Kotlin property accesses, not IrGetField/IrSetField.
	// Their emitted storage edge needs the same declaration facts as a native field,
	// including when a default or inline body moves the access into another caller.
	val fieldAccess = s is BirFieldGet || s is BirStaticFieldGet || s is BirLateinitGet ||
		s is BirFieldSetExpression || s is BirStaticFieldSet
	if (restricted && fieldAccess && property != null && isClrField(property)) {
		val fieldType = property.getter?.returnType ?: return s
		val (parameters, type) = inMemberDeclarationFrame(member) {
			memberOwnerTypeParameters(member) to birType(fieldType)
		}
		return s.withFieldDeclaration(sourceFieldId(property.backingField), visibility, parameters, type)
	}
	if (s !is BirCallInstance && s !is BirCallStatic && s !is BirNew && s !is BirNewBoundDelegate) return s
	return inMemberDeclarationFrame(member) {
		val ownerParameters = memberOwnerTypeParameters(member)
		val function = member as? IrFunction
		val methodParameters = function?.typeParameters?.takeIf { it.isNotEmpty() }?.let(::typeParameterDeclarations)
		val signature = when (member) {
			is IrConstructor -> (s as? BirNew)?.memberSignature
				?: member.parameters.filter { it.kind == IrParameterKind.Regular }.map { birType(it.type) }
			is IrFunction -> overloadSignature(member)
			else -> null
		}
		val returnType = function?.takeUnless { it is IrConstructor }?.let { birType(it.returnType) }
		val access = visibility.takeIf { restricted }
		when (s) {
			is BirCallInstance -> s.copy(memberVisibility = access, memberOwnerTypeParams = ownerParameters,
				memberMethodTypeParams = methodParameters, memberSignature = signature, memberReturnType = returnType)
			is BirCallStatic -> s.copy(memberVisibility = access, memberOwnerTypeParams = ownerParameters,
				memberMethodTypeParams = methodParameters, memberSignature = signature, memberReturnType = returnType)
			is BirNewBoundDelegate -> s.copy(memberVisibility = access, memberOwnerTypeParams = ownerParameters,
				memberMethodTypeParams = methodParameters, memberSignature = signature, memberReturnType = returnType)
			// A constructor producer already knows its enclosing/capture slots. Keep that complete declaration vector.
			is BirNew -> s.copy(memberVisibility = access, memberOwnerTypeParams = ownerParameters,
				memberMethodTypeParams = methodParameters, memberReturnType = returnType,
				memberSignature = if (member is IrConstructor) s.memberSignature ?: signature else signature)
			else -> s
		}
	}
}

/** A selected declaration's descriptor never uses substitutions active while rendering its caller. */
internal fun <T> BirEmitter.inMemberDeclarationFrame(
	target: org.jetbrains.kotlin.ir.declarations.IrDeclarationWithVisibility,
	block: () -> T,
): T {
	val saved = typeArgSubst.toMap()
	val savedLifted = liftedTypeArgSubst.toMap()
	val savedDefaultFrame = defaultTypeFrame
	val savedDefaultDepth = defaultTypeArgumentDepth
	try {
		typeArgSubst.clear()
		liftedTypeArgSubst.clear()
		// Default expressions share the caller's substitution scope, but selected declarations never do.
		defaultTypeFrame = DefaultTypeFrame()
		defaultTypeArgumentDepth = 0
		val owner = target.parent as? org.jetbrains.kotlin.ir.declarations.IrClass
		if (owner != null) {
			val parameters = (innerEnclosingTypeParams(owner) + owner.typeParameters +
				liftedTypeArgParams[owner].orEmpty()).distinct()
			parameters.forEachIndexed { index, parameter -> typeArgSubst[parameter] = TypeNode.Tv("type", index) }
		}
		(target as? org.jetbrains.kotlin.ir.declarations.IrFunction)?.typeParameters?.forEachIndexed { index, parameter ->
			typeArgSubst[parameter] = TypeNode.Tv("method", index)
		}
		return block()
	} finally {
		typeArgSubst.clear()
		typeArgSubst.putAll(saved)
		liftedTypeArgSubst.clear()
		liftedTypeArgSubst.putAll(savedLifted)
		defaultTypeFrame = savedDefaultFrame
		defaultTypeArgumentDepth = savedDefaultDepth
	}
}

/**
 * Declaration-form generic facts for a restricted member's semantic owner. These stay in Kotlin vocabulary;
 * bir2cir decides whether the lexical edge needs a CLR UnsafeAccessor and, if so, maps this frame to method slots.
 */
private fun BirEmitter.memberOwnerTypeParameters(
	target: org.jetbrains.kotlin.ir.declarations.IrDeclarationWithVisibility,
): List<TypeParameterDeclaration>? {
	val owner = target.parent as? org.jetbrains.kotlin.ir.declarations.IrClass ?: return null
	val params = (innerEnclosingTypeParams(owner) + owner.typeParameters + liftedTypeArgParams[owner].orEmpty()).distinct()
	return params.takeIf { it.isNotEmpty() }?.let(::typeParameterDeclarations)
}

/** Preserve the declaration type as well as visibility: a write value can be a subtype and is not a field signature. */
internal fun BirEmitter.memberFieldStamped(
	field: org.jetbrains.kotlin.ir.declarations.IrField,
	expression: BirExpression,
): BirExpression {
	val s = expression.withNativeFieldKey(field.correspondingPropertySymbol?.owner?.let { nativeDeclarationKey(it, "fieldKey") })
	if (s !is BirFieldGet && s !is BirStaticFieldGet && s !is BirLateinitGet &&
		s !is BirFieldSetExpression && s !is BirStaticFieldSet) return s
	val id = sourceFieldId(field)
	val visibility = visOf(field).takeIf { it == "private" || it == "protected" || it == "internal" }
	if (visibility == null && id == null) return s
	val shape = visibility?.let {
		inMemberDeclarationFrame(field) { memberOwnerTypeParameters(field) to birType(field.type) }
	}
	return s.withFieldDeclaration(id, visibility, shape?.first, shape?.second)
}

internal fun BirExpression.withNativeFieldKey(key: String?): BirExpression = if (key == null) this else when (this) {
	is BirFieldGet -> copy(nativeFieldKey = key)
	is BirStaticFieldGet -> copy(nativeFieldKey = key)
	is BirFieldSetExpression -> copy(nativeFieldKey = key)
	is BirStaticFieldSet -> copy(nativeFieldKey = key)
	else -> this
}

private fun BirExpression.withFieldDeclaration(
	id: String?, visibility: String?, parameters: List<TypeParameterDeclaration>?, type: TypeNode?,
): BirExpression = when (this) {
	is BirFieldGet -> copy(sourceFieldId = id, memberVisibility = visibility, memberOwnerTypeParams = parameters, memberType = type)
	is BirStaticFieldGet -> copy(sourceFieldId = id, memberVisibility = visibility, memberOwnerTypeParams = parameters, memberType = type)
	is BirLateinitGet -> copy(sourceFieldId = id, memberVisibility = visibility, memberOwnerTypeParams = parameters, memberType = type)
	is BirFieldSetExpression -> copy(sourceFieldId = id, memberVisibility = visibility, memberOwnerTypeParams = parameters, memberType = type)
	is BirStaticFieldSet -> copy(sourceFieldId = id, memberVisibility = visibility, memberOwnerTypeParams = parameters, memberType = type)
	else -> this
}

internal fun BirEmitter.memberFieldStamped(field: org.jetbrains.kotlin.ir.declarations.IrField, node: BirSetField): BirSetField {
	val key = field.correspondingPropertySymbol?.owner?.let { nativeDeclarationKey(it, "fieldKey") }
	val id = sourceFieldId(field)
	val visibility = visOf(field)
	if (visibility != "private" && visibility != "protected" && visibility != "internal")
		return if (id == null && key == null) node else node.copy(sourceFieldId = id, nativeFieldKey = key)
	val (parameters, type) = inMemberDeclarationFrame(field) {
		memberOwnerTypeParameters(field) to birType(field.type)
	}
	return node.copy(sourceFieldId = id, nativeFieldKey = key, memberVisibility = visibility, memberOwnerTypeParams = parameters, memberType = type)
}

/** #122's `sty` stamp on the value-node kinds bir2cir's StaticType reads a type from (see the note above). */
private fun BirEmitter.styStamped(type: IrType, s: BirExpression): BirExpression = when (s) {
	is BirLocal -> if (s.sty == null) s.copy(sty = birType(type)) else s
	is BirCallLocal -> if (s.sty == null) s.copy(sty = birType(type)) else s
	is BirCallStatic -> if (s.sty == null) s.copy(sty = birType(type)) else s
	is BirCallInstance -> if (s.sty == null) s.copy(sty = birType(type)) else s
	is BirFieldGet -> if (s.sty == null) s.copy(sty = birType(type)) else s
	is BirLateinitGet -> if (s.sty == null) s.copy(sty = birType(type)) else s
	is BirStaticFieldGet -> if (s.sty == null) s.copy(sty = birType(type)) else s
	else -> s
}

/** The plan's STABILITY test: a const or a read of an immutable non-ref-cell local/parameter re-reads for free and
 *  without side effects, so a binding for it may be inlined at every reader and may move past another value without
 *  becoming observable. Judged ONCE here and recorded on the binding (`stable`); bir2cir consumes the answer rather
 *  than re-deriving it. */
internal fun BirEmitter.isStableValue(e: IrExpression): Boolean =
	e is IrConst || (e as? IrGetValue)?.symbol?.owner?.let { o ->
		!isRefCell(o) && (o is IrValueParameter || (o as? IrVariable)?.isVar == false)
	} == true

private fun BirEmitter.innerConstructorOuterSlot(
	node: IrConstructorCall,
	innerClass: IrClass?,
): TypeNode? {
	if (innerClass?.isInner != true) return null
	fun broken(message: String): TypeNode? {
		invariantBroken(node, message)
		return null
	}
	if (dispatchReceiver(node) == null)
		return broken("an inner constructor call has no enclosing-instance receiver")
	return constructedInnerOuterSlot(innerClass, node.type)
		?: broken("an inner constructor result does not carry its complete own and enclosing type application")
}

/**
 * The leading inner-constructor parameter is the selected immediate enclosing owner, not the receiver's static type.
 * Derive that application from the constructed inner type's [own..., enclosing...] arguments in both calls and references.
 */
internal fun BirEmitter.constructedInnerOuterSlot(innerClass: IrClass, result: IrType): TypeNode? {
	val outerClass = innerClass.parent as? IrClass ?: return null
	val innerApplication = ownerSpec(innerClass, result)
	val arguments = (innerApplication as? TypeNode.Fqn)?.args.orEmpty()
	val ownCount = innerClass.typeParameters.size
	val outerCount = innerEnclosingTypeParams(innerClass).size
	if (arguments.size != ownCount + outerCount) return null
	val outerArguments = arguments.drop(ownCount)
	val head = importedTypeHead(outerClass) ?: TypeNode.Fqn(typeName(outerClass))
	return head.copy(args = outerArguments.takeIf { it.isNotEmpty() })
}

// Casts are pure type assertions: checking their shared input once before a chain preserves exception order and
// keeps each cast visible to value-type readers. Safe casts may manufacture null and must remain a boundary;
// a value already bound by an evaluation plan is likewise consumed through that binding, never re-evaluated.
private fun BirEmitter.castExpression(node: IrTypeOperatorCall, requireNonNullInput: Boolean = false): BirExpression {
	val checked = requireNonNullInput || (node.operator == IrTypeOperator.CAST && needsNonNullCheck(node.typeOperand))
	val nested = if (checked) (node.argument as? IrTypeOperatorCall)?.takeIf {
		(it.operator == IrTypeOperator.CAST || it.operator == IrTypeOperator.IMPLICIT_CAST) && planReads[it] == null
	} else null
	val original = if (nested != null) styStamped(nested.type, castExpression(nested, requireNonNullInput = true))
		else expr(node.argument)
	val operand = if (checked && nested == null)
		wrapNonNullValue(original, node.argument.type, "null cannot be cast to a non-null type")
	else original
	return nullableValueUnwrapElem(node.argument.type, node.typeOperand)?.let { elem ->
		kotc.bir.BirNullableValue(elem = elem, e = operand)
	} ?: kotc.bir.BirCast(type = birType(node.typeOperand), reifiedTypeOperand = node.operator == IrTypeOperator.CAST && node.typeOperand.hasReifiedRuntimeOperand(), erasedTypeOperand = erasedTypeOperand(node.typeOperand), e = operand)
}

// Use the explicit source type only if Fir2Ir erased this cast. The receiver
// remains one evaluation, including Kotlin's ordinary null check on `as T`.
internal fun BirEmitter.restoredReceiverCast(receiver: IrExpression, target: IrType): BirExpression {
	val value = expr(receiver)
	if (receiver.type == target) return value
	val operand = if (needsNonNullCheck(target) && !needsNonNullCheck(receiver.type))
		wrapNonNullValue(value, receiver.type, "null cannot be cast to a non-null type") else value
	return kotc.bir.BirCast(type = birType(target), reifiedTypeOperand = target.hasReifiedRuntimeOperand(),
		erasedTypeOperand = erasedTypeOperand(target), e = operand)
}

// Any's virtual slot does not replace the receiver's Kotlin source view.
// Remove only FIR2IR's upcast, not an explicit cast or a staged evaluation.
internal fun BirEmitter.anySlotSourceReceiver(receiver: IrExpression): IrExpression {
	var source = receiver
	while (source is IrTypeOperatorCall && source.operator == IrTypeOperator.IMPLICIT_CAST
		&& source.type.classFqName?.asString() == "kotlin.Any" && planReads[source] == null)
		source = source.argument
	return source
}

internal fun BirEmitter.readRefCellStorage(owner: IrValueDeclaration): kotc.bir.BirFieldGet =
	kotc.bir.BirFieldGet(ownerType = refType(owner), recv = refBase(owner), name = "v", sourceFieldId = refStorageId(owner))

private fun BirEmitter.readValue(node: IrGetValue, readType: IrType): BirExpression {
	val owner = node.symbol.owner
	val name = owner.name.asString()
	return when {
		// A ref-cell var read `x` -> `x.v` (the heap cell, reached via the capture field inside a closure). The cell
		// field `v` holds the FULL element type (`owner.type`); when that is a value-type nullable (`Int?` = `Nullable<T>`)
		// read at a use-site narrowed to the bare value (an inline-closure smart-cast `if (q != null) … q …`, whose
		// IrGetValue.type is the bare `Int`), UNWRAP `Nullable<T>.Value` — mirroring the plain-local read arm below, and
		// keyed on the cell element type `owner.type` (NOT the smart-cast-narrowed `node.type`, which alone would defeat
		// the leaf coerceValue). Consumed as `Nullable<T>` (no narrowing) -> the raw field. (#36)
		isRefCell(owner) -> {
			val raw = readRefCellStorage(owner)
			val vElem = nullableValueUnwrapElem(owner.type, readType)
			if (vElem != null) kotc.bir.BirNullableValue(elem = vElem, e = raw) else raw
		}
		captureSubst.containsKey(owner) -> captureSubst[owner]!!
		selfSubst.containsKey(owner) -> selfSubst[owner]!!   // extension `__self` (by identity, before name-based `<this>`)
		valSubst.containsKey(owner) -> valSubst[owner]!!
		name == "<this>" -> BirThis()
		else -> {
			val slot = localSlotName(owner)
			val local = BirLocal(slot, outer = if (isExactOuterValue(node)) true else null)
			// Smart-cast narrowing carried directly on the IrGetValue (no IMPLICIT_CAST node — e.g. the `&&`
			// RHS / a compound condition: `x is Int && x > 10`): the use-site type is narrower than the
			// declared type, so emit a cast (ilemit unboxes Any->Int / castclass for refs). Without it the
			// value keeps its boxed/declared form and ops like `>` compare the wrong thing.
			val ut = birType(readType); val dt = birType(owner.type)
			// A value-type-nullable (`Int?` = `Nullable<T>`) narrowed to its non-null value (`if (n != null) { …n… }`)
			// must UNWRAP `Nullable<T>.Value` — a bare `local` load of a `Nullable<int>` into an `int` context is
			// invalid IL / reads garbage (the C1 smart-cast miscompile). This is the twin of the IMPLICIT_CAST path.
			val vElem = nullableValueUnwrapElem(owner.type, readType)
			// The declared type is the boxed Any token ("object" fallback, or "kotlin.Any" for an Any/Nothing source type).
			if (vElem != null) kotc.bir.BirNullableValue(elem = vElem, e = local)
			else if (ut != dt && dt == OBJ) kotc.bir.BirCast(type = ut, e = local)
			else local
		}
	}
}

internal fun BirEmitter.localAddress(node: IrGetValue): BirExpression {
	val declared = node.symbol.owner.type
	return planReads[node] ?: styStamped(declared, readValue(node, declared))
}

internal fun BirEmitter.exprInner(node: IrExpression): BirExpression = when (node) {
	is IrConst -> constant(node)
	is IrGetValue -> readValue(node, node.type)
	is IrGetEnumValue -> {
		val entry = node.symbol.owner
		val parent = entry.parent as IrClass
		val owner = classifierHead(parent)
		// Rich enum -> the static singleton field; basic enum -> the selected Kotlin enum-entry identity.
		if (owner.assembly == null && owner.kotlinAssembly == null && isRichEnum(parent))
			BirStaticFieldGet(ownerType = owner, name = entry.name.asString(), sourceFieldId = enumEntryStorageId(entry))
		else {
			val ord = parent.declarations.filterIsInstance<IrEnumEntry>().indexOf(entry)
			kotc.bir.BirEnumValue(owner, entry.name.asString(), ord)
		}
	}
	// `object Foo` reference -> load the singleton `Foo.INSTANCE` static field (item 10). (Projected .NET objects
	// like Math are static call sites handled at the call site; only user singletons reach here as a value.)
	// The `Unit` object as a VALUE (e.g. `Result.success(Unit)`) is just another singleton: the stdlib's own
	// `kotlin.Unit` object INSTANCE (this-assembly under stdlib-compile, else resolved against the referenced
	// stdlib) — no DotKt.Runtime. A dll2klib declaration whose Kotlin object identity differs from its physical CLR
	// singleton forwards its existing @ClrExternal owner fact here, matching the external IrGetField path below and
	// external call ownerType nodes. This does not infer a CLR name or shape; bir2cir still binds the carried owner.
	is IrGetObjectValue -> if (node.symbol.owner.isCompanion) {
		val companion = node.symbol.owner
		val owner = companion.parent as IrClass
		companionValueType(owner, companion)
	} else
		kotc.bir.BirStaticFieldGet(ownerType = objectStorageOwner(node.symbol.owner),
			name = "INSTANCE", sourceFieldId = objectStorageId(node.symbol.owner))
	is IrBlock -> blockExpr(node)
	is IrComposite -> containerValue(node)
	is IrGetField -> {
		val staticOwner = staticBackingFieldOwner(node.symbol.owner)
		val ownerClass = node.symbol.owner.parent as? IrClass
		val clr = ownerClass?.let { clrName(it) }
		val recvJson = node.receiver?.let { expr(it) } ?: kotc.bir.BirThis()
		val fldName = node.symbol.owner.name.asString()
		val property = node.symbol.owner.correspondingPropertySymbol?.owner
		val copyGetter = property?.getter?.takeIf {
			activeDataClassCopyDefault && property.backingField === node.symbol.owner
				&& hasDefaultGetter(property) && !isClrField(property)
		}
		val copyGetterId = copyGetter?.let(::declarationIdForPhysicalAllocation)
		val generatedEquals = true.takeIf { activeGeneratedEqualsFieldRead }
		// #89: a STATIC backing field (top-level property -> file class; companion property -> enclosing class) ->
		// a `staticField` load with NO receiver. Reached from the property's OWN custom accessor body reading
		// `field`; a plain field-only property is read directly at the call site (BirEmitterCalls).
		if (staticOwner != null) {
			val lateinit = node.symbol.owner.correspondingPropertySymbol?.owner?.let { isLateinitProperty(it) } == true
			if (lateinit)
				kotc.bir.BirLateinitGet(ownerType = TypeNode.Fqn(staticOwner), static = true, name = fldName)
			else kotc.bir.BirStaticFieldGet(ownerType = TypeNode.Fqn(staticOwner), name = fldName)
		}
		// `Throwable.message`/`.cause` are PLAIN Kotlin properties: an app read is an IrCall(get_message) routed by
		// bir2cir to clrPropGet System.Exception.Message off the @ClrProperty binding (layer purity — no BCL member name
		// in kotc). A direct backing-FIELD read reaching here is only kotlin.Throwable's own generated getter body in the
		// stdlib ref build, where `message` is a real field — the plain `field` path below serves it.
		else if (clr != null)
			kotc.bir.BirFieldGet(ownerType = TypeNode.Fqn(clr), recv = recvJson, name = fldName)
		// A `lateinit var` backing-field read -> throw if still uninitialized (null) — proper lateinit semantics.
		else if (node.symbol.owner.correspondingPropertySymbol?.owner?.let { isLateinitProperty(it) } == true)
			kotc.bir.BirLateinitGet(ownerType = ownerSpec(ownerClass, node.receiver?.type), recv = recvJson, name = fldName)
		// The default getter is exactly the primary-constructor property's
		// storage read. Preserve that accessor on the frozen copy expression;
		// the consumer need not discover a getter for the field's name.
		else if (copyGetter != null && copyGetterId != null)
			memberVisibilityStamped(copyGetter, kotc.bir.BirCallInstance(ownerType = ownerSpec(ownerClass, node.receiver?.type),
				recv = recvJson, method = property.name.asString(), prop = "get", declarationId = copyGetterId,
				args = emptyList(), sig = emptyList(), virtual = false,
				ret = inMemberDeclarationFrame(copyGetter) { birType(copyGetter.returnType) },
				dynRet = birType(node.type), sty = birType(node.type)))
		else
			BirFieldGet(ownerType = ownerSpec(ownerClass, node.receiver?.type), recv = recvJson, name = fldName,
				generatedEqualsFieldRead = generatedEquals)
	}
	is IrConstructorCall -> run {
		val klass = node.symbol.owner.parent as? IrClass
		val parameters = node.symbol.owner.parameters
		// dll2klib appends annotation assignments after the actual constructor parameters.
		// They are not CLR optional parameters, even when the annotation is constructed as a value.
		val namedStart = if (klass?.kind == ClassKind.ANNOTATION_CLASS)
			parameters.indexOfFirst { p -> p.annotations.any { it.isClrAttributeNamedArgument() } } else -1
		val constructorParameters = if (namedStart < 0) parameters else parameters.take(namedStart)
		if (namedStart >= 0 && node.arguments.drop(namedStart).any { it != null })
			return@run unsupported(node, "CLR attribute member assignment in a constructor call",
				"use an annotation application or assign the member to the constructed object with apply")
		val innerOuterSlot = innerConstructorOuterSlot(node, klass)
		// The generic Kotlin array constructor `Array<E>(size) { init }` is semantic BIR array construction. Carry the
		// frontend element type exactly as supplied, whether concrete or a scoped `tv`; bir2cir owns its physical CLR
		// representation. Without this node, the call falls through to a bogus `new kotlin.Array(...)` construction.
		// The SIGNED primitive array ctor (`IntArray(size){init}`) is NOT decomposed here: kotc emits the faithful
		// `new kotlin.IntArray(size, init)` ctor call (the normal-new fall-through below) and bir2cir DERIVES the
		// newArrayInit/newArraySized construction off the faithful `kotlin.IntArray` identity + its element.
		val arrElem: TypeNode? =
			if (klass?.fqNameWhenAvailable?.asString() == "kotlin.Array") {
				(node.type as? IrSimpleType)?.arguments?.firstOrNull()?.let(::birTypeProjection)
			} else null
		// The ctor's regular args, omitted defaults filled — the SAME single pass every call shape uses. Emitted ONCE
		// (re-running it would duplicate any lift/lambda emission side effect), and BEFORE the enclosing-instance
		// argument below. An inner-class ctor takes that instance — its own DISPATCH receiver — as a leading arg, so when
		// this call needs an evaluation plan `filledArgs` binds it as a recv-phase binding and the reader below renders
		// that ONE binding's `bindRef` through the ordinary `expr()`, instead of a second emission of the expression
		// (which would append a second copy of any lifted lambda in it).
		val ctorArgs: List<BirExpression> = filledArgs(node, constructorParameters.size)
		val outerArg: BirExpression? =
			if ((node.symbol.owner.parent as? IrClass)?.isInner == true) dispatchReceiver(node)?.let { expr(it) } else null
		val arrArgs = if (arrElem != null) ctorArgs else emptyList()
		if (arrElem != null && arrArgs.size == 2)
			kotc.bir.BirNewArrayInit(elem = arrElem, size = arrArgs[0], init = arrArgs[1])
		else if (arrElem != null && arrArgs.size == 1)
			kotc.bir.BirNewArraySized(elem = arrElem, size = arrArgs[0])
		else {
		val clr = klass?.let(::importedTypeHead)?.let { head ->
			val args = (node.type as? IrSimpleType)?.arguments
				?.map(::birTypeProjection)
			head.copy(args = args?.takeIf { it.isNotEmpty() })
		}
		// A collection ctor `ArrayList<R>()` / `HashSet<T>()` (kotlin.collections.* = java.util.* typealiases) -> the
		// BCL collection (`new List<R>()` / `new HashSet<T>()`): birType already maps the type. Lets the real stdlib
		// `map`/`filter`/`mapTo` (which build an ArrayList) compile straight to the BCL collection DotKt uses.
		// A builtin-exception ctor (`throw IllegalStateException(msg)`) is NOT mapped here: it emits a plain `new
		// @kotlin.IllegalStateException` and bir2cir rewrites it to `newClr System.X` off the stdlib's @ClrTypeAlias.
		if (clr != null) {
			// A referenced DotKt inner class carries a physical @ClrExternal owner, but it is still a Kotlin inner
			// construction: the enclosing instance is a leading constructor argument in the CLR representation just as
			// it is for a same-module declaration. A foreign CLR nested type is never `isInner`, so it keeps its ordinary
			// declared constructor vector.
			val externalArgs = listOfNotNull(outerArg) + ctorArgs
			val ctorSubst = callSiteSubstitutor(node, node.symbol.owner)
			val externalTypes = (listOfNotNull(innerOuterSlot) + constructorParameters
				.filter { it.kind == IrParameterKind.Regular }
				.map { birType(ctorSubst?.substitute(it.type) ?: it.type) })
			val externalSignature = inMemberDeclarationFrame(node.symbol.owner) {
				val outer = node.symbol.owner.parameters.firstOrNull { it.kind == IrParameterKind.DispatchReceiver }
					?.let { birType(it.type) }
				val regular = constructorParameters.filter { it.kind == IrParameterKind.Regular }
					.map { birType(it.type) }
				listOfNotNull(outer) + regular
			}
			val identity = declarationIdForPhysicalAllocation(node.symbol.owner)
			BirNew(type = clr, argTypes = externalTypes, args = externalArgs,
				memberSignature = externalSignature, constructorDeclarationId = identity,
				constructorNativeKey = nativeConstructorKey(node.symbol.owner))
		}
		else {
			// A lifted local class prepends its captured outer locals (evaluated here, in the outer context).
			val capArgs = klass?.let { localClassCaptures[it] }?.map { capValueExpr(it) } ?: emptyList()
			val args = listOfNotNull(outerArg) + capArgs + ctorArgs
			// Carry the complete selected declaration shape, including kotc-authored enclosing/capture slots. These entries
			// correspond index-for-index with `args`; bir2cir links the exact local constructor and never chooses by arity.
			val capTypes = klass?.let { localClassCaptures[it] }.orEmpty()
				.map { captureFieldType(it) }
			// Constructor parameter declarations live in the constructed class's generic frame. Close that frame at
			// this call site before publishing the selected signature: for `class L<U>(u: U); L(0)` the argument slot
			// is `Int`, not whichever type variable happens to occupy index zero in the enclosing caller. This is the
			// same callee-to-caller substitution used by default-argument rendering.
			val ctorSubst = callSiteSubstitutor(node, node.symbol.owner)
			val regularTypes = node.symbol.owner.parameters.filter { it.kind == IrParameterKind.Regular }
				.map { birType(ctorSubst?.substitute(it.type) ?: it.type) }
			val ctorArgTypes = listOfNotNull(innerOuterSlot) + capTypes + regularTypes
			// Preserve the frontend-selected OPEN regular-parameter declaration independently from the substituted use-site
			// vector. The enclosing slot comes from the selected constructor's declared dispatch receiver, not its
			// caller-relative argument. Include every leading slot index-for-index; this lets bir2cir bind an inner or
			// capturing constructor without reconstructing them, and lets Root-V later close `X` to the invariant physical
			// owner argument even when the supplied value retains its read-only head view.
			val ctorMemberSignature = inMemberDeclarationFrame(node.symbol.owner) {
				val regularMemberTypes = node.symbol.owner.parameters.filter { it.kind == IrParameterKind.Regular }
					.map { birType(it.type) }
				val declaredOuterSlot = node.symbol.owner.parameters
					.firstOrNull { it.kind == IrParameterKind.DispatchReceiver }?.let { birType(it.type) }
				val declaredCaptureTypes = klass?.let { localClassCaptures[it] }.orEmpty()
					.map { captureFieldType(it) }
				listOfNotNull(declaredOuterSlot) + declaredCaptureTypes + regularMemberTypes
			}
			// `ownerSpec` names a lifted generic-capturing LOCAL CLASS as its CONSTRUCTED `L<T>` (own args from
			// `node.type` + the enclosing captured params it recorded in `liftedTypeArgParams`), so a
			// `fun <T> f(){ class L{ val x:T=t }; L() }` instantiates `L<T>` at each `new` site. A non-generic local
			// class / any other type keeps the plain identity.
			val identity = declarationIdForPhysicalAllocation(node.symbol.owner)
			BirNew(type = klass?.let { ownerSpec(it, node.type) } ?: OBJ, argTypes = ctorArgTypes,
				args = args, memberSignature = ctorMemberSignature, constructorDeclarationId = identity)
		}
		}
	}
	// A string template (`"$x"`). #59: emit ONLY the FAITHFUL concat. bir2cir (FaithfulHintRecognition) recovers each
	// part's static type via StaticType and wraps a collection/Map part in clrCollToString/clrMapToString (Kotlin-style
	// `[a, b]` / `{a=1, b=2}`, else `"$map"` yields the raw .NET type name) and a NULLABLE part in LibraryKt.toString
	// (null -> "null", else a null ref appends empty).
	is IrStringConcatenation -> kotc.bir.BirConcat(parts = node.arguments.map { expr(it) })
	is IrTypeOperatorCall -> when (node.operator) {
		// `x is T` (exhaustive when matching) -> isinst + not-null check.
		IrTypeOperator.INSTANCEOF -> kotc.bir.BirIsInstance(type = birType(node.typeOperand), e = expr(node.argument))
		IrTypeOperator.NOT_INSTANCEOF -> kotc.bir.BirUnaryOperation(op = "!", e = kotc.bir.BirIsInstance(type = birType(node.typeOperand), e = expr(node.argument)))
		// `x as T` / smart-cast downcast -> castclass (or unbox for value types). Throws on mismatch.
		// A value-type-nullable source (`Int?` = `Nullable<T>`) cast to its non-null value (`Int`) must UNWRAP
		// `Nullable<T>.Value` — `unbox.any int` over a `Nullable<int>` struct is invalid IL / garbage (the C1
		// miscompile when FIR carries the smart-cast as an explicit IMPLICIT_CAST node instead of narrowing the
		// IrGetValue directly). The twin of the IrGetValue narrowing path above.
		IrTypeOperator.CAST, IrTypeOperator.IMPLICIT_CAST -> castExpression(node)
		// `x as? T` -> null on mismatch. Reference T: `isinst T` (null or ref). Value T: `T?` (Nullable<T>).
		IrTypeOperator.SAFE_CAST -> {
			// A value primitive OR an unsigned inline-class (`UInt`/…, #126) `T` -> the value-type nullable path
			// (`safeCastValue` = `Nullable<T>`): unsigned is a value type on the CLR, so `x as? UInt` must yield
			// `Nullable<uint>`, not a boxed reference via `isInstRef` (same #118 class as `!!`/smart-cast).
			val velem = node.typeOperand.takeIf { it.isPrimitiveOrUnsigned() }?.classFqName?.asString()?.let { TypeNode.Fqn(it) }
			if (velem != null) kotc.bir.BirSafeValueCast(elem = velem, e = expr(node.argument))
			else kotc.bir.BirInstanceOrNull(type = birType(node.typeOperand), reifiedTypeOperand = node.typeOperand.hasReifiedRuntimeOperand(), erasedTypeOperand = erasedTypeOperand(node.typeOperand), e = expr(node.argument))
		}
		// A fun-interface SAM conversion (`Comparator { a, b -> … }`) -> a synthetic class implementing the interface
		// (the SAM method = the lambda body), NOT a Func delegate -- a delegate has no `compare` so a call site that
		// uses the value by interface (`comparator.compare(...)`) throws EntryPointNotFound. See samConversion.
		IrTypeOperator.SAM_CONVERSION -> samConversion(node)
		IrTypeOperator.IMPLICIT_COERCION_TO_UNIT -> sourceUnitAfter(stmt(node.argument), transparentScope = true)
		else -> expr(node.argument)
	}
	is IrWhen -> ternary(node)
	// `try { … } catch { … }` in VALUE position (`val x = try …`, `return try …`, a try in a lambda) -> a temp
	// local assigned in each branch, wrapped in a valueBlock (a CLR try/catch leaves no value on the stack).
	is IrTry -> tryExpr(node)
	// Presence marks a source class literal (rather than a storage token introduced by lowering).
	is IrClassReference -> kotc.bir.BirClassReference(functionClassifierOperand(node.classType) ?: birType(node.classType),
		reifiedLiteral = (node.classType.classifierOrNull as? IrTypeParameterSymbol)?.owner?.isReified == true)
	// `x::class` (runtime class of an instance) -> `x.GetType()` (a System.Type); `.simpleName`/`.qualifiedName`
	// on the result route to Type.Name/FullName, same as the `T::class` literal path.
	is IrGetClass -> kotc.bir.BirRuntimeClass(e = expr(node.argument))
	// `throw` in expression position (e.g. `x ?: throw ...`, `if (c) v else throw ...`): type Nothing,
	// transfers control so no value reaches the surrounding merge point.
	is IrThrow -> throwExpr(expr(node.value))
	// `return` used in expression position (`val x = if (c) a else return`; `x ?: return -1`). Like throwExpr,
	// it transfers control so no value reaches the surrounding merge.
	is IrReturn -> {
		val target = node.returnTargetSymbol.owner
		val retType = when (target) {
			is IrConstructor -> null
			is IrFunction -> target.returnType
			is IrReturnableBlock -> target.type
			else -> return invariantBroken(node,
				"IrReturn target ${target::class.simpleName} has no declared result type")
		}
		// Unit is elided only for a Unit-returning TARGET. The value's own type is not enough: `return@lambda Unit`
		// from an `Any?`-returning lambda is a real Unit value and must survive into BIR. Constructors are physically
		// void even though Kotlin IR exposes their constructed class as `returnType`.
		val targetOmitsValue = target is IrConstructor || retType!!.isUnit()
		// A `return` targeting a kotc-SPLICED inline fn/lambda (target in inlineReturnSubst) is a lambda-LOCAL return,
		// NOT a caller return: route it to the splice's result-local + end-label, wrapped as an expression-position
		// control transfer via breakContinueExpr — the SAME routing the statement-position arm does
		// (BirEmitterStatements, `spliced`). A raw `{"k":"returnExpr"}` here would leak into the inline lambda carrier,
		// indistinguishable from a genuine non-local return, and bir2cir's MaterializeCarrier rejects it fail-loud.
		val spliced = inlineReturnSubst[node.returnTargetSymbol]
		if (spliced != null) {
			val (res, end) = spliced
			val goto = BirGoto(end)
			// Unlike the NON-spliced arm below, the value stored into the splice result-local needs NO return-site
			// coerceValue/wrapNonNullValue: a `return@lambda <value-type-nullable>` into a bare-value slot is only
			// well-typed via a smart-cast, which Fir2Ir always materializes as a narrowed IrGetValue or an IMPLICIT_CAST
			// — both already `nullableValue`-unwrapped by expr()'s leaf arms — so node.value is already the bare `Int`;
			// and a splice target is always a LAMBDA literal, never a postcondition-registered public fn. Verified a
			// pure no-op across the value-nullable/smart-cast/generic battery (cases/il-inlineretcoerce).
			val xfer = if (res != null) listOf(BirSetLocal(res, expr(node.value)), goto)
				else if (node.value is IrGetObjectValue) listOf(goto)
				// Unit splice: evaluate a side-effecting return value for its effect, then jump.
				else listOf(BirExpressionStatement(expr(node.value)), goto)
			breakContinueExpr(xfer)
		}
		// A genuine NON-LOCAL return stays a raw returnExpr (bir2cir routes it at splice time). For a Unit-returning
		// TARGET, its value can still be a SIDE-EFFECTING call (`x ?: return unitFn()`): evaluate it, then transfer —
		// a bodyless `{"k":"returnExpr"}` would silently drop the call. A plain Unit ref (IrGetObjectValue) has
		// nothing to evaluate. Mirrors the statement-position arm's Unit-return handling.
		else if (!targetOmitsValue) {
			val valueRetType = retType
			val v0 = coerceValue(node.value, valueRetType)
			// #6 non-null RETURN POSTCONDITION: expression-position returns need the same bind-check-throw as
			// statement-position returns. Skip Nothing values (`return TODO()` already throws) and inline splices,
			// which took the branch above.
			val postMsg = postconditionReturns[node.returnTargetSymbol]
			val v = if (postMsg != null && !node.value.type.isNothing()) wrapNonNullValue(v0, valueRetType, postMsg) else v0
			kotc.bir.BirReturnExpression(value = v)
		}
		else if (node.value is IrGetObjectValue) kotc.bir.BirReturnExpression()
		else breakContinueExpr(listOf(BirExpressionStatement(expr(node.value)), BirReturn()))
	}
	// `break`/`continue` used in expression position (`val end = if (c) x else break`, stdlib CharSequence.windowed's
	// coercedEnd). Kotlin types them `Nothing`: they transfer control, so no value reaches the surrounding merge. We
	// have no bare control-transfer EXPRESSION node (goto/break are statements), so emit the SAME control transfer as
	// stmt() inside a valueBlock, then an unreachable `throw null` result — after the goto/break jumps away the throw
	// is dead code, but it gives the valueBlock a well-formed result that never falls through to the cond merge point
	// (so the merge keeps only the live branch's type, exactly like a throwExpr/returnExpr branch). Reuses existing
	// ilemit nodes only (goto/break/throwExpr) — no new backend vocabulary.
	is IrBreak -> breakContinueExpr(cfgLoopStack.lastOrNull { it.first === node.loop }
		?.let { BirGoto(it.third) } ?: BirBreak(node.label))
	is IrContinue -> breakContinueExpr(cfgLoopStack.lastOrNull { it.first === node.loop }
		?.let { BirGoto(it.second) } ?: BirContinue(node.label))
	is IrCall -> call(node)
	// A callable reference to a property (`::x`/`obj::p`/`Type::p`) -> a lifted class implementing the real
	// stdlib KProperty0/KMutableProperty0/KProperty1/KMutableProperty1 interface (#70); see `propertyRef`. The
	// compiler-generated metadata argument of a delegate convention uses a name-only KProperty instead.
	is IrPropertyReference -> propertyRef(node)
	is IrLocalDelegatedPropertyReference -> kPropertyStub(node.symbol.owner.name.asString())
	is IrFunctionExpression -> lambda(node)
	// A callable reference `::foo` -> a delegate bound to the referenced function (same Func/Action as a lambda).
	is IrFunctionReference -> functionRef(node)
	// Every vararg pack is a fresh array. Preserve spread operands as a concatenation even for a lone spread,
	// so a callee cannot mutate or retain the caller's source array through its vararg parameter.
	is IrVararg -> {
		val spreads = node.elements.filterIsInstance<IrSpreadElement>()
		val directs = node.elements.filterIsInstance<IrExpression>()
		when {
			spreads.isEmpty() -> kotc.bir.BirNewArray(elem = birType(node.varargElementType), elems = directs.map { expr(it) })
			// bir2cir owns the physical accumulation and element conversions.
			else -> {
				val parts = node.elements.map { e ->
					when (e) {
						is IrSpreadElement -> BirSpreadPart(true, expr(e.expression))
						is IrExpression -> BirSpreadPart(false, expr(e))
						else -> BirSpreadPart(false, BirConstant(TypeNode.Fqn("kotlin.Unit"), BirLiteral.NullLiteral))
					}
				}
				kotc.bir.BirSpreadConcat(elem = birType(node.varargElementType), parts = parts)
			}
		}
	}
	else -> unsupported(node, "this expression", "the IR node ${node::class.simpleName} has no .NET lowering")
}
