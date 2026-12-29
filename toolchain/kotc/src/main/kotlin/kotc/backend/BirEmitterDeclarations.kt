package kotc.backend

import org.jetbrains.kotlin.descriptors.DescriptorVisibilities
import kotc.bir.*
import org.jetbrains.kotlin.backend.common.collectTailRecursionCalls
import org.jetbrains.kotlin.descriptors.ClassKind
import org.jetbrains.kotlin.descriptors.InlineClassRepresentation
import org.jetbrains.kotlin.descriptors.Modality
import org.jetbrains.kotlin.descriptors.Visibilities
import org.jetbrains.kotlin.fir.backend.FirMetadataSource
import org.jetbrains.kotlin.fir.containingClassLookupTag
import org.jetbrains.kotlin.fir.declarations.FirCallableDeclaration
import org.jetbrains.kotlin.fir.declarations.FirDeclarationOrigin
import org.jetbrains.kotlin.ir.declarations.IrDeclarationOrigin
import org.jetbrains.kotlin.ir.declarations.IrDeclaration
import org.jetbrains.kotlin.ir.declarations.IrDeclarationWithVisibility
import org.jetbrains.kotlin.ir.declarations.IrAnonymousInitializer
import org.jetbrains.kotlin.ir.declarations.IrClass
import org.jetbrains.kotlin.ir.declarations.IrFunction
import org.jetbrains.kotlin.ir.declarations.IrConstructor
import org.jetbrains.kotlin.ir.declarations.IrField
import org.jetbrains.kotlin.ir.declarations.IrFile
import org.jetbrains.kotlin.ir.declarations.IrParameterKind
import org.jetbrains.kotlin.ir.declarations.IrProperty
import org.jetbrains.kotlin.fir.declarations.utils.isLateInit
import org.jetbrains.kotlin.ir.declarations.IrSimpleFunction
import org.jetbrains.kotlin.ir.declarations.IrVariable
import org.jetbrains.kotlin.ir.expressions.IrBlock
import org.jetbrains.kotlin.ir.expressions.IrBlockBody
import org.jetbrains.kotlin.ir.expressions.IrConst
import org.jetbrains.kotlin.ir.expressions.IrConstructorCall
import org.jetbrains.kotlin.ir.expressions.IrDelegatingConstructorCall
import org.jetbrains.kotlin.ir.expressions.IrClassReference
import org.jetbrains.kotlin.ir.expressions.IrCall
import org.jetbrains.kotlin.ir.expressions.IrEnumConstructorCall
import org.jetbrains.kotlin.ir.expressions.IrExpression
import org.jetbrains.kotlin.ir.expressions.IrExpressionBody
import org.jetbrains.kotlin.ir.visitors.IrTransformer
import org.jetbrains.kotlin.ir.expressions.IrFunctionAccessExpression
import org.jetbrains.kotlin.ir.declarations.IrEnumEntry
import org.jetbrains.kotlin.ir.expressions.IrGetEnumValue
import org.jetbrains.kotlin.ir.expressions.IrGetField
import org.jetbrains.kotlin.ir.expressions.IrGetObjectValue
import org.jetbrains.kotlin.ir.expressions.IrGetValue
import org.jetbrains.kotlin.ir.expressions.IrInstanceInitializerCall
import org.jetbrains.kotlin.ir.expressions.IrSetField
import org.jetbrains.kotlin.ir.expressions.IrSetValue
import org.jetbrains.kotlin.ir.expressions.IrStringConcatenation
import org.jetbrains.kotlin.ir.expressions.IrSyntheticBody
import org.jetbrains.kotlin.ir.expressions.IrSyntheticBodyKind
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
import org.jetbrains.kotlin.ir.expressions.IrReturn
import org.jetbrains.kotlin.ir.expressions.IrFunctionReference
import org.jetbrains.kotlin.ir.expressions.IrGetClass
import org.jetbrains.kotlin.ir.declarations.isStaticMethodOfClass
import org.jetbrains.kotlin.ir.declarations.IrLocalDelegatedProperty
import org.jetbrains.kotlin.ir.declarations.IrValueDeclaration
import org.jetbrains.kotlin.ir.declarations.IrValueParameter
import org.jetbrains.kotlin.ir.IrElement
import org.jetbrains.kotlin.ir.types.IrSimpleType
import org.jetbrains.kotlin.ir.types.IrTypeProjection
import org.jetbrains.kotlin.ir.expressions.IrWhileLoop
import org.jetbrains.kotlin.ir.expressions.IrBreak
import org.jetbrains.kotlin.ir.expressions.IrContinue
import org.jetbrains.kotlin.ir.expressions.IrStatementOrigin
import org.jetbrains.kotlin.ir.util.classId
import org.jetbrains.kotlin.ir.util.isAnonymousObject
import org.jetbrains.kotlin.name.CallableId
import org.jetbrains.kotlin.ir.util.fqNameWhenAvailable
import org.jetbrains.kotlin.ir.util.resolveFakeOverride
import org.jetbrains.kotlin.ir.util.collectRealOverrides
import org.jetbrains.kotlin.ir.util.primaryConstructor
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
import org.jetbrains.kotlin.ir.util.isUnsignedArray
import org.jetbrains.kotlin.ir.types.extractTypeParameters
import org.jetbrains.kotlin.ir.types.typeWithParameters
import org.jetbrains.kotlin.ir.util.defaultType
import org.jetbrains.kotlin.ir.types.makeNotNull
import org.jetbrains.kotlin.ir.util.fqNameWhenAvailable
import org.jetbrains.kotlin.ir.IrFileEntry
import org.jetbrains.kotlin.backend.common.ir.evaluation.evaluate
import org.jetbrains.kotlin.cli.common.messages.MessageCollector
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageLocation
import java.io.File

/**
 * Kotlin 2.4 `class C { companion { … } }` (LanguageFeature.CompanionBlocksAndExtensions): a member written in
 * source INSIDE a class body that the frontend resolved as a STATIC member of that class.
 *
 * The fact is the frontend's, not ours to re-derive: FIR sets `status.isStatic` for a companion-block member and
 * therefore builds it with NO dispatch receiver type, and fir2ir projects exactly that by omitting the
 * dispatch-receiver parameter. So [isStaticMethodOfClass] — "member of an IrClass with no dispatch receiver" — IS
 * the projected `isStatic`, read here and carried into BIR unchanged. kotc decides no CLR placement from it.
 *
 * Source functions and their version entries exclude unrelated synthesized receiverless members (a rich enum's
 * `values`/`valueOf`, a callable-reference adapter): those have their own emission paths and their own owners.
 */
internal fun IrSimpleFunction.isSourceOrVersionEntry(): Boolean =
	origin == IrDeclarationOrigin.DEFINED || origin == IrDeclarationOrigin.VERSION_OVERLOAD_WRAPPER

internal fun isKotlinStaticFunction(fn: IrSimpleFunction): Boolean =
	fn.isSourceOrVersionEntry() && fn.isStaticMethodOfClass

/**
 * The property counterpart of [isKotlinStaticFunction]. FIR marks the whole property static, so fir2ir makes its
 * backing field `IrField.isStatic` AND its accessors receiverless; either alone is conclusive, and a computed
 * `companion val p get() = …` has only the latter.
 */
internal fun isKotlinStaticProperty(p: IrProperty): Boolean =
	p.origin == IrDeclarationOrigin.DEFINED && p.parent is IrClass &&
		(p.backingField?.isStatic == true ||
			p.getter?.let { it.isStaticMethodOfClass } == true ||
			p.setter?.let { it.isStaticMethodOfClass } == true)

/** Storage that is static in BIR while retaining its Kotlin declaration kind. A companion-block property carries
 * the frontend's explicit static fact. A `const val` declared by an object/companion object is likewise declaration
 * metadata rather than per-singleton state: CLR Literal requires static storage, and dll2klib needs its Constant row
 * to restore the const initializer for another Kotlin module. Only the former gets `kotlinStatic`; the latter remains
 * a member of the ordinary companion/object carrier. */
internal fun hasStaticPropertyStorage(klass: IrClass, p: IrProperty): Boolean =
	isKotlinStaticProperty(p) || (klass.kind == ClassKind.OBJECT && p.isConst)

/**
 * The fields backing a classifier's `companion { }` properties and an object's `const val` declarations. Storage
 * belongs to the TYPE, so the initializer travels WITH the field declaration: it must not run per-instance, and the
 * emitting layer runs a non-literal static field's `init` in the type initializer.
 *
 * Visibility and read-only follow the same rules as an instance backing field: an accessor-routed property keeps
 * its storage private behind accessors, while a non-routed one (`const`, `@ClrField`) keeps the source
 * visibility and is marked read-only when its setter is more restricted than the property.
 */
internal fun BirEmitter.sourceStaticPropertyFields(klass: IrClass): List<BirFieldDeclaration> =
	klass.declarations.filterIsInstance<IrProperty>()
		.filter { hasStaticPropertyStorage(klass, it) }
		.filterNot { isFieldLikeClrEvent(it) }
		.mapNotNull { p ->
			val bf = p.backingField ?: return@mapNotNull null
			val savedSemanticOwner = activeSemanticOwner
			val savedSemanticDeclaration = activeSemanticOwnerDeclaration
			activeSemanticOwner = semanticOwnerName(p)
			activeSemanticOwnerDeclaration = p
			val init = try {
				(bf.initializer as? IrExpressionBody)?.expression?.let {
					if (p.isConst) expr(it) else sourceMarkedValue(it)
				}
			} finally {
				activeSemanticOwner = savedSemanticOwner
				activeSemanticOwnerDeclaration = savedSemanticDeclaration
			}
			val routed = p.getter != null && !p.isConst && !isClrField(p)
			val v = if (routed) "private" else visOf(p)
			val readOnly = true.takeIf { !routed && (!p.isVar || (p.setter != null && visOf(p.setter!!) != visOf(p))) }
			val attrs = sourceAttributes(if (routed) bf.annotations else bf.annotations + propertyBindingAnnotations(p))
			val annotationGetter = annotatedBackingGetter(p, routed, attrs)
			val fieldDeclaration = if (!routed && v != "private") storageDeclarationId(p, "property") else null
			BirFieldDeclaration(bf.name.asString(), birType(bf.type), isStatic = true,
				sourceFieldId = sourceFieldId(bf),
				declarationId = fieldDeclaration,
				executableFieldId = if (fieldDeclaration == null) executableStorageId(bf) else null,
				kotlinStatic = true.takeIf { isKotlinStaticProperty(p) }, init = init?.let { BirField.Value(it) } ?: BirField.Null,
				vis = v.takeUnless { it == "public" }, readOnly = readOnly, isConst = true.takeIf { p.isConst },
				isLateinit = true.takeIf { p.isLateinit }, lateinitDeclarationId = if (p.isLateinit) declarationId(p.getter!!) else null,
				isVolatile = true.takeIf { isVolatile(p) }, attrs = attrs,
				ctxFnType = fieldContextFunctionCount(p),
				annotationBackingGetter = annotationGetter,
				annotationBackingRole = annotationGetter?.let { if (p.isDelegated) "delegate" else "field" })
		}

/**
 * A STATIC member of a BASE type, materialized onto this class by the frontend — `class R : System.Random()` grows
 * an `R.Shared` for `Random.Shared`, so the name resolves through the subclass.
 *
 * There is nothing to emit for it. The CLR does not inherit statics into a derived TypeDef (`R.Shared` IS
 * `Random.Shared`, and a use site already names the RESOLVED declaring class), and a static occupies no virtual
 * slot, so re-declaring it here would produce a second, unrelated member that is simultaneously static and an
 * override.
 *
 * The discriminator is the OVERRIDE LINK, not the `isFakeOverride` convenience flag — which Kotlin 2.4 does not
 * set consistently after fir2ir — nor the declaration origin, which the same materialization leaves as `DEFINED`.
 * A static cannot override anything, so a static member that carries an override link is by construction not this
 * class's own declaration; a `companion { }` member never carries one. An ACCESSOR's own link may be empty while
 * its property's is not (the same asymmetry [overrideDeclarations] walks the property chain for), so the property's link
 * counts too.
 */
internal fun isInheritedStaticFunction(fn: IrSimpleFunction): Boolean =
	fn.isStaticMethodOfClass &&
		(fn.overriddenSymbols.isNotEmpty() ||
			fn.correspondingPropertySymbol?.owner?.overriddenSymbols?.isNotEmpty() == true)

/** The property counterpart of [isInheritedStaticFunction]; either accessor's override link is conclusive. */
internal fun isInheritedStaticProperty(p: IrProperty): Boolean =
	p.getter?.let { isInheritedStaticFunction(it) } == true || p.setter?.let { isInheritedStaticFunction(it) } == true

/** Accessor-presence facts; bir2cir authors the physical get/set links. */
internal fun BirEmitter.sourcePropertyDeclaration(property: IrProperty, hasSetter: Boolean,
	kotlinStatic: Boolean? = null, overrides: List<BirOverride>? = null): BirPropertyDeclaration =
	BirPropertyDeclaration(property.name.asString(), birType(property.getter!!.returnType),
		if (hasSetter) listOf("get", "set") else listOf("get"), propertyAssociation(property),
		kotlinStatic = kotlinStatic, overrides = overrides,
		attrs = sourceAttributes(property.annotations))

/** Whether FIR2IR explicitly materialized [fn] as an inherited declaration rather than a source declaration. */
internal fun isInheritedSynthetic(fn: IrSimpleFunction): Boolean {
	// Delegation is a frontend-authored concrete forwarding declaration, never an inherited implementation. Its FIR
	// symbol is derived from the overridden member and can therefore retain supertype provenance even though the IR
	// declaration owns a real body in this class.
	if (fn.origin == IrDeclarationOrigin.DELEGATED_MEMBER) return false
	if (fn.isFakeOverride || fn.origin == IrDeclarationOrigin.FAKE_OVERRIDE) return true
	// Kotlin 2.4 can lose the IR convenience flag on a materialized declaration, notably across a reference KLIB.
	// FIR still owns and retains the semantic answer: substitution/intersection overrides say they came from supertypes,
	// while a "fake fake override" backed by the original declaration has a FIR owner different from its materialized IR
	// owner. This also keeps a real body-generating declaration such as DELEGATED_MEMBER out of the inherited-default
	// path; source offsets, bodies, and physical names are deliberately irrelevant.
	val fir = (fn.metadata as? FirMetadataSource.Function)?.fir as? FirCallableDeclaration
	if (fir?.origin == FirDeclarationOrigin.Delegated) return false
	if (fir?.origin?.fromSupertypes == true) return true
	val firOwner = fir?.containingClassLookupTag() ?: return false
	val irOwnerFir = ((fn.parent as? IrClass)?.metadata as? FirMetadataSource.Class)?.fir ?: return false
	return firOwner != irOwnerFir.symbol.toLookupTag()
}

/**
 * The concrete Kotlin declaration selected by frontend override resolution for an inherited member. This is a
 * frontend semantic fact: no CLR name, slot, or layout is projected here. A null result means that the inherited
 * member is still abstract.
 */
private fun selectedInheritedImplementation(fn: IrSimpleFunction): IrSimpleFunction? {
	if (!isInheritedSynthetic(fn)) return null
	return fn.resolveFakeOverride(::isInheritedSynthetic)?.takeIf { it.modality != Modality.ABSTRACT }
}

/** An intermediate class can supply an ordinary getter obligation for an inherited native event without
 * declaring a new event. Retain that nearest class property in ordinary implementation facts; event reads
 * still resolve the original event declaration through [selectedInheritedImplementation]. */
private fun BirEmitter.selectedOrdinaryPropertyImplementation(fn: IrSimpleFunction): IrSimpleFunction? {
	val selected = selectedInheritedImplementation(fn) ?: return null
	val property = fn.correspondingPropertySymbol?.owner ?: return selected
	if (!isClrEventProperty(property) || selected.correspondingPropertySymbol?.owner?.let(::hasOrdinaryPropertySlot) != false)
		return selected
	return fn.overriddenSymbols.map { it.owner }.firstOrNull { target ->
		(target.parent as? IrClass)?.kind in listOf(ClassKind.CLASS, ClassKind.ENUM_CLASS) &&
			target.correspondingPropertySymbol?.owner?.let(::hasOrdinaryPropertySlot) == true
	} ?: selected
}

/** The class owns a new ordinary getter when the inherited event did not already supply that slot. */
internal fun BirEmitter.ownsInheritedOrdinaryGetter(fn: IrSimpleFunction): Boolean {
	if (!isInheritedSynthetic(fn)) return false
	val property = fn.correspondingPropertySymbol?.owner ?: return false
	if (property.getter !== fn || !isClrEventProperty(property) || !hasOrdinaryPropertySlot(property)) return false
	val target = selectedInheritedImplementation(fn)?.correspondingPropertySymbol?.owner ?: return false
	return !hasOrdinaryPropertySlot(target) && fn.overriddenSymbols.none {
		(it.owner.parent as? IrClass)?.kind in listOf(ClassKind.CLASS, ClassKind.ENUM_CLASS) &&
			it.owner.correspondingPropertySymbol?.owner?.let(::hasOrdinaryPropertySlot) == true
	}
}

private data class InheritedImplementationSelection(
	val owner: TypeNode.Fqn,
	val declarationId: String?,
	val nativeMethodKey: String?,
	val isIteratorProtocol: Boolean,
	val nativeEvent: kotc.bir.BirNativeEventBinding? = null,
	val awaitProjection: SourceCallSuspension? = null,
)

/** The resolved fake-override target may be a substituted IR copy whose callable and parent no longer carry imported
 *  annotations. The original declaration remains in the frontend override closure: select only declarations with the
 *  same Kotlin owner/member identity as the already-selected target, then transport their owner and identity together. */
private fun BirEmitter.inheritedImplementationSelection(
	source: IrSimpleFunction,
	target: IrSimpleFunction,
	targetOwner: IrClass
): InheritedImplementationSelection? {
	val targetSemanticOwner = targetOwner.fqNameWhenAvailable?.asString()
	val targetProperty = target.correspondingPropertySymbol?.owner
	val targetMember = targetProperty?.name?.asString() ?: target.name.asString()
	val targetKind = when {
		targetProperty == null -> "method"
		target === targetProperty.getter -> "getter"
		else -> "setter"
	}
	val nativeKey = nativeDeclarationKey(target, "methodKey")
	val declarationId = declarationIdForPhysicalAllocation(target)
	fun matchesDeclaration(candidate: IrSimpleFunction): Boolean = candidate === target || when {
		nativeKey != null -> nativeDeclarationKey(candidate, "methodKey") == nativeKey
		declarationId != null -> declarationIdForPhysicalAllocation(candidate) == declarationId
		else -> true
	}
	fun head(candidate: IrSimpleFunction, candidateOwner: IrClass): TypeNode.Fqn? {
		val projected = overrideOwnerType(source, candidateOwner) as? TypeNode.Fqn
		val imported = importedTypeHead(candidateOwner)
		val assembly = nativeDeclarationKey(candidate, "declaringAssembly")
		val kotlinAssembly = nativeDeclarationKey(candidate, "kotlinAssembly")
		val name = clrExternalOwner(candidate)
		// Prefer the selected callable's declared owner. The projected type may
		// be a constructed supertype; that application's arguments are owned by
		// the reached hierarchy edge, not by this declaration descriptor.
		val exact = if (name != null && (assembly != null || kotlinAssembly != null))
			TypeNode.Fqn(name, assembly = assembly, kotlinAssembly = kotlinAssembly) else null
		return (exact ?: imported?.takeIf { it.assembly != null || it.kotlinAssembly != null }
			?: projected ?: imported ?: name?.let { TypeNode.Fqn(it) }
			?: candidateOwner.fqNameWhenAvailable?.asString()?.let { TypeNode.Fqn(it) })
			?.copy(args = null, classifier = null)
	}
	// The selected class view can be an await projection, not a method body.
	// Its protocol is already on that exact IR target; no ancestor search can
	// replace it with a MethodDef or choose the other await overload.
	val awaitProjection = sourceCallSuspension(target)
	if (targetOwner.kind != ClassKind.INTERFACE && awaitProjection.awaitProtocol != null) {
		val owner = checkNotNull(head(target, targetOwner)?.takeIf { it.assembly != null }) {
			"Selected inherited await projection has no native owner"
		}
		return InheritedImplementationSelection(owner, null, null, false, awaitProjection = awaitProjection)
	}
	val selections = linkedSetOf<InheritedImplementationSelection>()
	fun record(candidate: IrSimpleFunction, owner: IrClass) {
		head(candidate, owner)?.let {
			selections.add(InheritedImplementationSelection(it, declarationIdForPhysicalAllocation(candidate),
				nativeDeclarationKey(candidate, "methodKey"), clrExternalMember(candidate)?.iteratorProtocol != null,
				importedEventView(candidate)))
		}
	}
	val visitedFunctions = hashSetOf<IrSimpleFunction>()
	fun consider(candidate: IrSimpleFunction) {
		if (!visitedFunctions.add(candidate)) return
		val candidateOwner = candidate.parent as? IrClass
		val candidateProperty = candidate.correspondingPropertySymbol?.owner
		val candidateMember = candidateProperty?.name?.asString() ?: candidate.name.asString()
		val candidateKind = when {
			candidateProperty == null -> "method"
			candidate === candidateProperty.getter -> "getter"
			else -> "setter"
		}
		if (candidateOwner != null && candidateOwner.fqNameWhenAvailable?.asString() == targetSemanticOwner
			&& candidateMember == targetMember && candidateKind == targetKind && matchesDeclaration(candidate)) {
			record(candidate, candidateOwner)
		}
		candidate.overriddenSymbols.forEach { consider(it.owner) }
	}
	consider(source)
	val sourceProperty = source.correspondingPropertySymbol?.owner
	if (sourceProperty != null) {
		val visitedProperties = hashSetOf<IrProperty>()
		fun considerProperty(property: IrProperty) {
			if (!visitedProperties.add(property)) return
			(if (targetKind == "getter") property.getter else property.setter)?.let(::consider)
			property.overriddenSymbols.forEach { considerProperty(it.owner) }
		}
		considerProperty(sourceProperty)
	}
	record(target, targetOwner)
	val scoped = selections.filter { it.owner.assembly != null || it.owner.kotlinAssembly != null }.ifEmpty { selections.toList() }
	// The fact carries the selected implementation's identity; an owner/member spelling alone selects nothing.
	val selected = scoped.filter { it.declarationId != null || it.nativeMethodKey != null || it.isIteratorProtocol || it.nativeEvent != null }
	if (scoped.map { it.owner }.distinct().size > 1 || selected.size > 1)
		error("selected inherited implementation '$targetSemanticOwner.$targetMember' has conflicting declarations: ${scoped.joinToString()}")
	if (selected.isEmpty() && scoped.isNotEmpty())
		error("selected inherited implementation '$targetSemanticOwner.$targetMember' has no declaration identity")
	return selected.singleOrNull()
}

/** The frontend-selected implementation of [klass]'s nullary `iterator()` member: the Kotlin iteration convention's
 *  member identity (name and signature), resolved through any fake override to the declaration it dispatches to and
 *  named by that declaration's identity. An imported iteration view is not a Kotlin body and supplies no provider. */
private fun BirEmitter.sourceIteratorImplementation(klass: IrClass): BirInheritedImplementation? {
	val iterator = klass.declarations.filterIsInstance<IrSimpleFunction>().singleOrNull { fn ->
		fn.name.asString() == "iterator" && fn.correspondingPropertySymbol == null && fn.typeParameters.isEmpty() &&
			fn.parameters.singleOrNull()?.kind == IrParameterKind.DispatchReceiver
	} ?: return null
	// An abstract selection still provides the virtual slot a bridge dispatches through. When the inherited view has no
	// single resolved declaration (an abstract member reached through the superclass and interfaces), the superclass
	// member supplies the class's dispatch slot: a class has one superclass, so that chain is unique.
	fun superclassDeclaration(fn: IrSimpleFunction): IrSimpleFunction? =
		fn.overriddenSymbols.map { it.owner }.singleOrNull { (it.parent as? IrClass)?.let { owner -> owner.kind != ClassKind.INTERFACE } == true }
			?.let { if (isInheritedSynthetic(it)) superclassDeclaration(it) else it }
	// A class that allocates its own abstract slot for an inherited abstract iterator() selects that declaration.
	val target = if (!isInheritedSynthetic(iterator) || ownsInheritedAbstractDeclaration(iterator)) iterator
		else iterator.resolveFakeOverride(::isInheritedSynthetic) ?: superclassDeclaration(iterator) ?: return null
	val owner = target.parent as? IrClass ?: return null
	val selected = inheritedImplementationSelection(iterator, target, owner) ?: return null
	if (selected.isIteratorProtocol || selected.declarationId == null && selected.nativeMethodKey == null) return null
	return BirInheritedImplementation(selected.owner, "iterator", "method", 0, emptyList(),
		declarationId = selected.declarationId, nativeMethodKey = selected.nativeMethodKey)
}

/** Preserve the frontend-selected implementation identity instead of rediscovering it from ancestor bodies. */
private fun BirEmitter.inheritedImplementation(fn: IrSimpleFunction): BirInheritedImplementation? {
	val target = selectedOrdinaryPropertyImplementation(fn) ?: return null
	val targetOwner = target.parent as? IrClass ?: return null
	val selected = inheritedImplementationSelection(fn, target, targetOwner) ?: return null
	// A projected iteration protocol is not a physical method body.
	if (selected.isIteratorProtocol) return null
	val property = target.correspondingPropertySymbol?.owner
	val member = property?.name?.asString() ?: target.name.asString()
	val kind = when {
		property == null -> "method"
		target === property.getter -> "getter"
		else -> "setter"
	}
	return BirInheritedImplementation(selected.owner, member, kind, target.typeParameters.size,
		typeParams = typeParameterDeclarations(target.typeParameters), sig = overloadSignature(target),
		declarationId = selected.declarationId, nativeMethodKey = selected.nativeMethodKey, nativeEvent = selected.nativeEvent,
		awaitProtocol = selected.awaitProjection?.awaitProtocol, awaitResult = selected.awaitProjection?.awaitResult)
}

/** A native field or event-only view is a Kotlin property, not an ordinary getter or setter declaration. */
private fun BirEmitter.suppliesOrdinaryAccessor(accessor: IrSimpleFunction, property: IrProperty): Boolean =
	hasOrdinaryPropertySlot(property) && !isClrField(property) &&
		(nativeDeclarationKey(accessor, "methodKey") != null || nativeDeclarationKey(property, "fieldKey") == null)

/**
 * A class emits no declaration for an accessor inherited from a default interface member. Keep the selected accessor
 * and its class-frame signature as a type-level BIR fact so bir2cir can decide whether CLR representation needs a
 * MethodImpl bridge, without re-resolving Kotlin override semantics.
 */
private fun BirEmitter.sourceInheritedDefaultAccessor(property: IrProperty, accessor: IrSimpleFunction?, kind: String): BirInheritedDefaultAccessor? {
	if (accessor == null || !isInheritedSynthetic(accessor)) return null
	val target = selectedInheritedImplementation(accessor) ?: return null
	val targetOwner = target.parent as? IrClass ?: return null
	if (targetOwner.kind != ClassKind.INTERFACE) return null
	val targetProperty = target.correspondingPropertySymbol?.owner ?: return null
	if (!suppliesOrdinaryAccessor(target, targetProperty)) return null
	val targetKind = if (target === targetProperty.getter) "getter" else "setter"
	val selected = inheritedImplementationSelection(accessor, target, targetOwner) ?: return null
	val extRecv = extensionReceiverParam(accessor)
	val parameterTypes = (listOfNotNull(extRecv) + accessor.parameters.filter { isValueParameter(it) })
		.map { birValueParameterType(it) }
	val ret = if (kind == "get") birType(accessor.returnType) else TypeNode.Fqn("kotlin.Unit")
	val implementation = BirInheritedImplementation(selected.owner, targetProperty.name.asString(), targetKind,
		target.typeParameters.size, typeParams = typeParameterDeclarations(target.typeParameters),
		declarationId = selected.declarationId, nativeMethodKey = selected.nativeMethodKey, nativeEvent = selected.nativeEvent)
	return BirInheritedDefaultAccessor(property.name.asString(), kind, parameterTypes, ret, implementation,
		overrides = overrideDeclarations(accessor))
}

/** Ordinary-function twin of [sourceInheritedDefaultAccessor]. */
private fun BirEmitter.sourceInheritedDefaultMethod(fn: IrSimpleFunction): BirInheritedDefaultMethod? {
	if (fn.correspondingPropertySymbol != null || !isInheritedSynthetic(fn)) return null
	val target = selectedInheritedImplementation(fn) ?: return null
	val targetOwner = target.parent as? IrClass ?: return null
	if (targetOwner.kind != ClassKind.INTERFACE) return null
	val selected = inheritedImplementationSelection(fn, target, targetOwner) ?: return null
	if (selected.isIteratorProtocol) return null
	val extRecv = extensionReceiverParam(fn)
	val parameterTypes = (listOfNotNull(extRecv) + fn.parameters.filter { isValueParameter(it) })
		.map { birValueParameterType(it) }
	val implementation = BirInheritedImplementation(selected.owner, target.name.asString(), "method",
		target.typeParameters.size, typeParams = typeParameterDeclarations(target.typeParameters),
		declarationId = selected.declarationId, nativeMethodKey = selected.nativeMethodKey, nativeEvent = selected.nativeEvent)
	return BirInheritedDefaultMethod(fn.name.asString(), parameterTypes, birType(fn.returnType), implementation,
		overrides = overrideDeclarations(fn))
}

/** Keep the selected class implementation and override closure even when no method is emitted on this class. */
private fun BirEmitter.sourceInheritedClassMethods(klass: IrClass): List<BirInheritedClassMethod> {
	val functions = klass.declarations.filterIsInstance<IrSimpleFunction>().filter { it.correspondingPropertySymbol == null } +
		klass.declarations.filterIsInstance<IrProperty>().filter { hasOrdinaryPropertySlot(it) && !isInheritedStaticProperty(it) }
			.flatMap { listOfNotNull(it.getter, it.setter) }
	val facts = functions.mapNotNull { fn ->
		if (!isInheritedSynthetic(fn)) return@mapNotNull null
		val visited = hashSetOf<IrSimpleFunction>()
		fun reachesInterfaceDeclaration(candidate: IrSimpleFunction): Boolean {
			if (!visited.add(candidate)) return false
			if (!isInheritedSynthetic(candidate) && (candidate.parent as? IrClass)?.kind == ClassKind.INTERFACE)
				return true
			return candidate.overriddenSymbols.any { reachesInterfaceDeclaration(it.owner) }
		}
		if (!reachesInterfaceDeclaration(fn)) return@mapNotNull null
		val target = selectedOrdinaryPropertyImplementation(fn) ?: return@mapNotNull null
		val targetProperty = target.correspondingPropertySymbol?.owner
		if (targetProperty != null && !suppliesOrdinaryAccessor(target, targetProperty)) return@mapNotNull null
		val owner = target.parent as? IrClass ?: return@mapNotNull null
		if (owner.kind == ClassKind.INTERFACE || isInheritedStaticFunction(fn)) return@mapNotNull null
		val selectedImplementation = inheritedImplementation(fn) ?: return@mapNotNull null
		val parameters = withCallableBindings(fn) { receiver ->
			val extension = receiver?.parameter(birType(extensionReceiverParam(fn)!!.type),
				mods = BirModifiers(isExtensionReceiver = true))
			listOfNotNull(extension) + sourceParameters(fn.parameters, ownerFn = fn)
		}
		val property = fn.correspondingPropertySymbol?.owner
		val member = property?.name?.asString() ?: fn.name.asString()
		BirInheritedClassMethod(member, parameters, birType(fn.returnType), selectedImplementation,
			propertyName = property?.let { member }, propertyAccessor = property?.let { if (fn === it.getter) "get" else "set" },
			propertyAssociation = property?.let { propertyAssociation(it) },
			typeParams = typeParameterDeclarations(fn.typeParameters).takeIf { fn.typeParameters.isNotEmpty() },
			mods = functionModifiers(fn), overrides = overrideDeclarations(fn, ordinaryPropertySlots = property != null))
	}
	return facts
}

private fun BirEmitter.sourceKotlinCompanion(owner: IrClass, companion: IrClass): BirKotlinCompanion {
	val ownerName = owner.fqNameWhenAvailable?.asString()
		?: error("companion owner '${owner.name}' has no Kotlin qualified name")
	return BirKotlinCompanion(ownerName, companion.name.asString(), sourceVisOf(companion))
}

/** Kotlin interface supertypes as representation-neutral BIR identities. The declaration kind using this list is
 * irrelevant: interfaces, ordinary classes, and rich-enum classes must preserve the same frontend supertype facts. */
private fun BirEmitter.sourceInterfaceSuperTypes(klass: IrClass): List<TypeNode> = klass.superTypes
	.filter { (it.classifierOrNull?.owner as? IrClass)?.kind == ClassKind.INTERFACE }
	.mapNotNull { st ->
		// A stdlib/projected interface may already have a CLR-bound semantic type node; a user generic interface keeps
		// its Kotlin owner plus the actual constructed arguments. An ordinary function supertype is
		// likewise an authored Kotlin edge; whether it becomes a CLR interface is not a frontend decision.
		val bt = birType(st)
		val stClass = st.classifierOrNull?.owner as? IrClass
		when {
			bt is TypeNode.Fn -> bt
			stClass != null && isExternalNetType(stClass) -> bt
			else -> stClass?.let { ownerSpec(it, st) }
		}
	}

internal fun IrSimpleFunction.inheritedAbstractTarget(): IrSimpleFunction? =
	if (isFakeOverride && modality == Modality.ABSTRACT && (parent as? IrClass)?.kind == ClassKind.INTERFACE)
		collectRealOverrides().singleOrNull()
	else null

private fun publiclyAccessible(declaration: IrDeclarationWithVisibility): Boolean {
	var current: IrDeclarationWithVisibility? = declaration
	while (current != null) {
		if (current.visibility.delegate != Visibilities.Public) return false
		current = current.parent as? IrDeclarationWithVisibility
	}
	return true
}

internal fun BirEmitter.selectInheritedPublicEdge(fn: IrSimpleFunction, edges: List<kotc.bir.BirOverride>,
	receiver: IrType? = null): List<kotc.bir.BirOverride>? {
	if (fn.correspondingPropertySymbol != null && receiver == null) return null
	if (!fn.isFakeOverride || fn.modality != Modality.ABSTRACT || (fn.parent as? IrClass)?.kind != ClassKind.INTERFACE)
		return null
	val targets = fn.collectRealOverrides()
	// Calls need one selected original. For publication, all originals must
	// remain available to the consumer through their declaring interfaces.
	if (targets.isEmpty() || receiver != null && targets.size != 1) return null
	val view = (fn.parent as IrClass).defaultType
	val selected = edges.toMutableList()
	for (target in targets) {
		if (!publiclyAccessible(target)) return null
		val id = declarationIdForPhysicalAllocation(target) ?: return null
		val owner = target.parent as? IrClass ?: return null
		fun ownerIn(type: IrType) =
			correspondingSupertypeInstantiation(type, owner, allowCapturedArguments = true, skipAmbiguous = true)?.let(::birType)
		val declaredOwner = ownerIn(view) ?: return null
		val exact = edges.singleOrNull { it.declarationId == id && it.owner == declaredOwner } ?: return null
		val appliedOwner = if (receiver == null) declaredOwner else ownerIn(receiver) ?: return null
		selected[edges.indexOf(exact)] = exact.copy(owner = appliedOwner, selectedPublicDeclaration = true)
	}
	return selected
}

private fun BirEmitter.interfaceMethodOverrides(fn: IrSimpleFunction): List<kotc.bir.BirOverride>? =
	overrideDeclarations(fn)?.let { selectInheritedPublicEdge(fn, it) ?: it }

internal fun BirEmitter.sourceInterfaceDefinition(iface: IrClass): BirInterfaceDefinition {
	rejectClrEnumOnNonEnum(iface)
	checkUnimplementedClrEvents(iface)
	// A mixed inherited event already inherits its ordinary getter from the ordinary property interface.
	// The frontend intersection wrapper is not a new source declaration or another getter obligation.
	fun inheritedMixedEvent(p: IrProperty) = isClrEventProperty(p) && hasOrdinaryPropertySlot(p) &&
		p.getter?.let(::isInheritedSynthetic) == true
	fun ifaceMethod(fn: IrSimpleFunction, prop: IrProperty? = fn.correspondingPropertySymbol?.owner): BirFunctionDeclaration = withCallableBindings(fn) { receiver ->
		val savedSemanticOwner = activeSemanticOwner
		val savedSemanticDeclaration = activeSemanticOwnerDeclaration
		activeSemanticOwnerDeclaration = fn
		activeSemanticOwner = semanticOwnerName(fn)
		// C3b reverse direction: a Kotlin interface extending a @Clr interface (Set : Collection->IReadOnlyCollection).
		// kotc emits the source property identity plus accessor role for both ref and runtime builds. bir2cir owns both
		// local physical allocation and any external CLR override-slot binding.
		val name = prop?.name?.asString() ?: fn.name.asString()
		val isSetter = prop != null && fn == prop.setter
		val accessorKind = if (isSetter) "set" else "get"
		val ret = if (isSetter) TypeNode.Fqn("kotlin.Unit") else birType(fn.returnType)
		// Return nullability (`fun <E> get(key): E?`) now rides the `ret` type node itself (`{t:nullable,of:tv}` from
		// the uniform birType) — the decl-level `retNullable` flag is RETIRED. bir2cir derives the nullable-generic
		// erasure from the type node, keeping the abstract slot symmetric with its concrete override.
		// A Kotlin interface method with a DEFAULT implementation (a body, not abstract) -> carry that body so ilemit
		// emits a CLR default interface method; an implementer that doesn't override it then INHERITS the default
		// instead of failing to load ("does not have an implementation", e.g. CoroutineContext.plus, ClosedRange.contains).
		val hasDefault = fn.body != null && fn.modality != Modality.ABSTRACT
		// A MEMBER-extension receiver is part of the Kotlin function signature. The class-method path already carries it
		// as the leading `__self` parameter; the interface-only path must be identical. Dropping it here made the abstract
		// slot `f(value)` while every implementation correctly emitted `f(__self,value)`, so otherwise-valid implementers
		// failed CLR type loading. This is still pure Kotlin vocabulary/fact preservation: no CLR owner/name is inferred.
		val extRecv = extensionReceiverParam(fn)
		// #6 non-null parameter PRECONDITIONS + return POSTCONDITION for a default interface method body (an abstract slot
		// has no body to guard).
		val body = if (hasDefault) {
			val stmts = withReturnPostcondition(fn) { sourceBodyStatements(fn.body) }
			preconditionChecks(fn) + stmts
		} else emptyList()
		val selfParam = extRecv?.let { receiver!!.parameter(birType(it.type), mods = BirModifiers(isExtensionReceiver = true),
			attrs = sourceAttributes(it.annotations)) }
		val params = listOfNotNull(selfParam) + sourceParameters(fn.parameters, ownerFn = fn)
		activeSemanticOwner = savedSemanticOwner
		activeSemanticOwnerDeclaration = savedSemanticDeclaration
		// A generic interface method (`fun <E> get(...)`, `<R> fold(...)`) must carry its own type params, else
		// `gp:E`/`gp:R` in its signature is unresolvable at emit (CoroutineContext / ContinuationInterceptor / …).
		val memberAttrs = sourceAttributes(fn.annotations + prop?.let(::propertyBindingAnnotations).orEmpty())
		// A `suspend fun` interface member carries the SAME neutral `"suspend":true`+`resultType` FACT the concrete
		// `method()` path emits (BirEmitter.kt:1413). Without it bir2cir has nothing to key off for an INTERFACE
		// suspend member — it can't synthesize the Task-bridge signature / cold-entry — so a cross-assembly
		// `interface Fetcher { suspend fun fetch(): Int }` round-trip breaks (the abstract-CLASS path already tags it).
		// Preserve whether this declaration is a Kotlin IR fake override.  It is a Kotlin-side fact, not a CLR
		// decision: bir2cir uses it to distinguish a genuinely declared abstract override from an inherited member
		// that FIR/IR materialized on the derived interface.  Previously both shapes became identical empty methods,
		// forcing ilemit to rediscover the hierarchy and synthesize DIM forwarders.
		// The frontend's fake-override flag/origin is authoritative. A real declaration restored from KLIB also has no IR
		// body and no source offset; classifying it from that physical absence would skip the selected DIM declaration.
		val inheritedSynthetic = isInheritedSynthetic(fn)
		val fakeOverride = true.takeIf { inheritedSynthetic }
		val abstract = fn.modality == Modality.ABSTRACT
		val inheritedImplementation = inheritedImplementation(fn)
		// A concrete body-less interface declaration is meaningful only when Frontend override resolution selected an
		// inherited implementation. Do not let a missing fact become an empty CLR DIM body or invite a later hierarchy
		// search: fail at the Kotlin-semantics boundary that owns this decision.
		if (!abstract && !hasDefault && inheritedImplementation == null)
			error("concrete interface member '${iface.name}.${fn.name}' has neither a body nor a frontend-selected inherited implementation")
		// An inherited interface view may carry its ancestor's ID for calls and override
		// edges. The view itself must not publish that ID as another declaration.
		val identity = if (inheritedSynthetic) null else declarationIdForPhysicalAllocation(fn)
		recordEditDeclaration(fn, identity)
		val explicitName = explicitClrNameValue(fn)
		val association = prop?.let { propertyAssociation(it) }
		val visibility = sourceVisOf(fn)
		BirFunctionDeclaration(name = name, declarationId = identity, explicitClrName = explicitName,
			propertyName = prop?.name?.asString(), propertyAccessor = accessorKind.takeIf { prop != null }, propertyAssociation = association,
			isStatic = false, isOverride = false, isVirtual = visibility != "private", isAbstract = abstract, fakeOverride = fakeOverride,
			vis = visibility.takeUnless { it == "public" },
			inheritedImplementation = inheritedImplementation,
			typeParams = typeParameterDeclarations(fn.typeParameters, includeAnnotations = !inheritedSynthetic).takeIf { it.isNotEmpty() },
			params = params, ret = ret, retCtxFnType = returnContextFunctionCount(fn), mods = functionModifiers(fn),
			suspendRet = if (fn.isSuspend) birType(fn.returnType) else null, body = body, attrs = memberAttrs, overrides = interfaceMethodOverrides(fn))
	}
	val funMethods = iface.declarations.filterIsInstance<IrSimpleFunction>()
		// equals/hashCode/toString are inherited from Any into every Kotlin interface (fake overrides). On the CLR
		// System.Object already provides Equals/GetHashCode/ToString, so emitting them as interface members creates
		// abstract slots no implementer fills (the lowercase Kotlin name never binds Object's) -> TypeLoadException.
		.filterNot {
			if (!isAnySlotMethod(it)) false
			else {
				explicitClrNameValue(it) // An authored annotation on the elided override is still invalid.
				true
			}
		}
		// A `companion { }` member is a static of the interface, not an abstract slot: it carries a body and no
		// implementer overrides it. Emitted below alongside the interface's static fields.
		.filterNot { isKotlinStaticFunction(it) }
		// Keep inherited declarations in BIR. ifaceMethod records the frontend-selected concrete implementation as an
		// explicit inheritedImplementation fact; bir2cir then elides only declarations carrying that fact. In particular,
		// neither layer guesses DIM-ness from whether an IR/BIR body happens to be present (referenced declarations may
		// legitimately have no body). Abstract fake overrides carry no selected implementation and remain as slots.
		.map { ifaceMethod(it) }
	val propMethods = iface.declarations.filterIsInstance<IrProperty>()
		.filterNot { isKotlinStaticProperty(it) }
		.filterNot { inheritedMixedEvent(it) }
		.flatMap { p -> listOfNotNull(p.getter?.let { ifaceMethod(it, p) }, p.setter?.let { ifaceMethod(it, p) }) }
	// `interface I { companion { fun foo() … } }`: a CLR interface legally declares static methods with bodies, static
	// fields and a type initializer, so an interface's static members need no separate carrier — they are emitted the
	// same way a class's are.
	val staticMethods = iface.declarations.filterIsInstance<IrSimpleFunction>()
		.filter { isKotlinStaticFunction(it) && it.correspondingPropertySymbol == null }
		.map { sourceMethod(it, static = true) }
	val staticAccessors = iface.declarations.filterIsInstance<IrProperty>()
		.filter { isKotlinStaticProperty(it) }
		.flatMap { p ->
			listOfNotNull(
				p.getter?.takeIf { !p.isConst && !isClrField(p) }?.let { sourceAccessor(it, p.name.asString(), true) },
				p.setter?.takeIf { !p.isConst && !isClrField(p) }?.let { sourceAccessor(it, p.name.asString(), false) })
		}
	val staticFields = sourceStaticPropertyFields(iface)
	val staticProps = iface.declarations.filterIsInstance<IrProperty>()
		.filter { isKotlinStaticProperty(it) && it.getter != null && !it.isConst && !isClrField(it) }
		.map { p -> sourcePropertyDeclaration(p, p.setter != null, kotlinStatic = true) }
	// Companion declarations are separate representation-neutral types; bir2cir later materializes their nested CLR
	// carriers, including for an interface owner.
	val methods = (funMethods + propMethods).distinct() + staticMethods + staticAccessors
	// 2B layer 1: a Kotlin interface property -> a real CLR property. The Property row carries only which accessor roles
	// exist; bir2cir allocates and links the physical MethodDefs so dll2klib later sees one property association.
	val ifaceProps = iface.declarations.filterIsInstance<IrProperty>()
		.filter { it.getter != null && !isKotlinStaticProperty(it) && !inheritedMixedEvent(it) }
		.map { p -> sourcePropertyDeclaration(p, p.setter != null) }
	val allIfaceProps = ifaceProps + staticProps
	val semanticOwner = semanticTypeOwner(iface)
	val visibility = sourceVisOf(iface).takeUnless { it == "public" }
	val ifaces = sourceInterfaceSuperTypes(iface)
	// Round-trip class-nature facts (Kotlin, not CLR) as structured `mods` (spec §2.1): `fun interface` (SAM) and
	// `sealed` — carry these source modifiers so a re-consuming Kotlin module can restore them.
	val mods = classModifiers(fnIface = iface.isFun, sealed = iface.modality == Modality.SEALED)
	return BirInterfaceDefinition(typeName(iface), null, ifaces, staticFields, emptyList(), methods, allIfaceProps,
		definitionKey = classDefinitions[iface],
		attrs = sourceAttributes(iface.annotations), semanticOwner = semanticOwner, vis = visibility, mods = mods,
		typeParams = typeParameterDeclarations(iface.typeParameters, includeAnnotations = true).takeIf { it.isNotEmpty() })
}

private const val CLR_ENUM_ANNOTATION = "kotlin.clr.ClrEnum"

internal fun IrClass.isExplicitClrEnum(): Boolean =
	annotations.any { it.type.classFqName?.asString() == CLR_ENUM_ANNOTATION }

private fun BirEmitter.reportClrEnumError(node: IrElement?, detail: String) {
	hadError = true
	messageCollector?.report(
		CompilerMessageSeverity.ERROR,
		"malformed @ClrEnum declaration: $detail",
		locationOf(node),
	)
}

private fun BirEmitter.rejectClrEnumOnNonEnum(klass: IrClass) {
	if (klass.kind != ClassKind.ENUM_CLASS && klass.isExplicitClrEnum())
		reportClrEnumError(klass, "@ClrEnum may be applied only to an enum class")
}

private fun clrEnumConstantText(constant: IrConst, underlying: String?): String = when (underlying) {
	// Kotlin IR represents unsigned constants by the same signed primitive bit carrier used by the inline class.
	// Normalize from that carrier here, while the source-owned Kotlin type is still known, so BIR can preserve the
	// full unsigned domain without a signed JSON-number ambiguity.
	"kotlin.UByte" -> when (val value = constant.value) {
		is UByte -> value.toString()
		is Byte -> value.toUByte().toString()
		is Number -> value.toInt().toUByte().toString()
		else -> value.toString()
	}
	"kotlin.UShort" -> when (val value = constant.value) {
		is UShort -> value.toString()
		is Short -> value.toUShort().toString()
		is Number -> value.toInt().toUShort().toString()
		else -> value.toString()
	}
	"kotlin.UInt" -> when (val value = constant.value) {
		is UInt -> value.toString()
		is Int -> value.toUInt().toString()
		is Number -> value.toLong().toUInt().toString()
		else -> value.toString()
	}
	"kotlin.ULong" -> when (val value = constant.value) {
		is ULong -> value.toString()
		is Long -> value.toULong().toString()
		is Number -> value.toLong().toULong().toString()
		else -> value.toString()
	}
	else -> constant.value.toString()
}

private fun IrDeclaration.containingFile(): IrFile? {
	var owner = parent
	while (owner is IrDeclaration) owner = owner.parent
	return owner as? IrFile
}

// Use Kotlin's builtin constant evaluator, not a CLR-side reconstruction of enum expressions.
private fun BirEmitter.clrEnumConstant(expression: IrExpression, owner: IrDeclaration): IrConst? {
	if (expression is IrConst) return expression
	val builtIns = irBuiltIns ?: return null
	val file = owner.containingFile() ?: return null
	// Like upstream ConstEvaluationLowering, inline const reads before evaluating the enclosing operation.
	return expression.transform(object : IrTransformer<Nothing?>() {
		override fun visitExpression(expression: IrExpression, data: Nothing?): IrExpression {
			val value = super.visitExpression(expression, data)
			// FIR represents short-circuit boolean operators as branches, not builtin calls.
			if (value is IrWhen && (value.origin == IrStatementOrigin.ANDAND || value.origin == IrStatementOrigin.OROR)) {
				for (branch in value.branches) {
					val condition = (branch.condition as? IrConst)?.value as? Boolean ?: return value
					if (condition) return branch.result
				}
			}
			return evaluate(value, file, builtIns, inlineConstTracker = null, isFloatingPointOptimizationEnabled = true) ?: value
		}
	}, null) as? IrConst
}

/** A Kotlin `enum class` -> a real .NET enum (ilemit DefineEnum + literals). */
internal fun BirEmitter.sourceEnumDefinition(e: IrClass): BirEnumDefinition {
	val sourceEntries = e.declarations.filterIsInstance<IrEnumEntry>()
	val explicit = e.isExplicitClrEnum()
	var clrEnumFact: BirClrEnumDeclaration? = null
	val entries = if (!explicit) {
		sourceEntries.mapIndexed { i, ent -> BirEnumEntryDeclaration(ent.name.asString(), i,
			attrs = sourceAttributes(ent.annotations).takeIf { it.isNotEmpty() }) }
	} else {
		val constructors = e.declarations.filterIsInstance<IrConstructor>()
		val primary = constructors.singleOrNull { it.isPrimary }
		val parameters = primary?.parameters?.filter(::isValueParameter).orEmpty()
		val legalTypes = setOf(
			"kotlin.Byte", "kotlin.UByte", "kotlin.Short", "kotlin.UShort",
			"kotlin.Int", "kotlin.UInt", "kotlin.Long", "kotlin.ULong",
		)
		if (primary == null || parameters.size != 1)
			reportClrEnumError(e, "exactly one regular primary-constructor parameter is required")
		val parameter = parameters.singleOrNull()
		val parameterType = parameter?.type?.classFqName?.asString()
		if (parameter != null && parameterType !in legalTypes)
			reportClrEnumError(parameter, "the constructor parameter must be Byte, UByte, Short, UShort, Int, UInt, Long, or ULong")
		if (parameter?.defaultValue != null)
			reportClrEnumError(parameter, "the constructor parameter must not have a default value")
		if (parameter?.varargElementType != null)
			reportClrEnumError(parameter, "the constructor parameter must not be vararg")
		if (constructors.any { !it.isPrimary })
			reportClrEnumError(constructors.first { !it.isPrimary }, "secondary constructors are not allowed")

		val implementedInterfaces = e.superTypes.any { st ->
			(st.classifierOrNull?.owner as? IrClass)?.kind == ClassKind.INTERFACE
		}
		if (implementedInterfaces)
			reportClrEnumError(e, "additional interfaces are not allowed")
		val instanceProperty = e.declarations.filterIsInstance<IrProperty>().firstOrNull { p ->
			p.origin.toString() == "DEFINED" && !p.isFakeOverride && !isKotlinStaticProperty(p)
		}
		if (instanceProperty != null)
			reportClrEnumError(instanceProperty, "the constructor parameter must be non-property and instance properties are not allowed")
		val instanceMethod = e.declarations.filterIsInstance<IrSimpleFunction>().firstOrNull {
			it.origin.toString() == "DEFINED" && it.correspondingPropertySymbol == null && it.body != null && !isKotlinStaticFunction(it)
		}
		if (instanceMethod != null)
			reportClrEnumError(instanceMethod, "instance methods are not allowed")
		val initializer = e.declarations.filterIsInstance<IrAnonymousInitializer>().firstOrNull()
		if (initializer != null)
			reportClrEnumError(initializer, "init blocks are not allowed")
		val entryBody = sourceEntries.firstOrNull { it.correspondingClass != null }
		if (entryBody != null)
			reportClrEnumError(entryBody, "enum-entry bodies are not allowed")

		val seenValues = HashSet<String>()
		val rendered = sourceEntries.mapIndexed { i, ent ->
			val call = (ent.initializerExpression as? IrExpressionBody)?.expression as? IrEnumConstructorCall
			val args = call?.let(::regularArgs).orEmpty()
			val constant = args.singleOrNull()?.let { clrEnumConstant(it, ent) }
			if (args.size != 1 || constant == null)
				reportClrEnumError(ent, "entry '${ent.name.asString()}' must pass exactly one compile-time integral constant")
			val value = constant?.let { clrEnumConstantText(it, parameterType) } ?: "0"
			if (constant != null && !seenValues.add(value))
				reportClrEnumError(ent, "entry '${ent.name.asString()}' has duplicate physical enum value $value; aliases are not supported")
			BirEnumEntryDeclaration(ent.name.asString(), i, value = value,
				attrs = sourceAttributes(ent.annotations).takeIf { it.isNotEmpty() })
		}
		val underlying = parameterType ?: "kotlin.Int"
		clrEnumFact = BirClrEnumDeclaration(TypeNode.Fqn(underlying))
		rendered
	}
	val semanticOwner = semanticTypeOwner(e)
	val visibility = sourceVisOf(e).takeUnless { it == "public" }
	// The companion is emitted as its own semantic declaration; sourceEnumDefinition must not manufacture a duplicate association.
	return BirEnumDefinition(typeName(e), entries, sourceAttributes(e.annotations), semanticOwner = semanticOwner,
		definitionKey = classDefinitions[e],
		vis = visibility, clrEnum = clrEnumFact, pos = if (explicit) sourcePosition(e) else null)
}

internal fun IrClass.richEnumApi(kind: IrSyntheticBodyKind): IrSimpleFunction =
	declarations.filterIsInstance<IrSimpleFunction>().single { (it.body as? IrSyntheticBody)?.kind == kind }

/** A "rich" enum has source-authored state/behavior or per-entry bodies -> can't be a CLR enum. */
internal fun BirEmitter.isRichEnum(ec: IrClass): Boolean {
	if (ec.kind != ClassKind.ENUM_CLASS) return false
	// @ClrEnum is an exact source contract. sourceEnumDefinition validates it and emits either that native enum shape or a
	// source-located error; malformed input must never silently fall back to the rich reference-class representation.
	if (ec.isExplicitClrEnum()) return false
	// A CLR enum cannot implement an interface. Even a marker/default-only interface therefore requires the rich
	// class shape; checking only source members misses `enum class E : Marker { A }` because every inherited member is
	// synthetic in that declaration.
	val implementedInterfaces = ec.superTypes.any { st ->
		(st.classifierOrNull?.owner as? IrClass)?.kind == ClassKind.INTERFACE && birType(st) !is TypeNode.Fn
	}
	val ctorParams = ec.declarations.filterIsInstance<IrConstructor>()
		.any { c -> c.parameters.any { it.kind == IrParameterKind.Regular } }
	val userMethods = ec.declarations.filterIsInstance<IrSimpleFunction>()
		.any { it.origin.toString() == "DEFINED" && it.correspondingPropertySymbol == null &&
			(it.body != null || it.isExternal) }
	val entryBodies = ec.declarations.filterIsInstance<IrEnumEntry>().any { it.correspondingClass != null }
	// Property accessors and anonymous initializers are not counted by userMethods. Either needs the plain-class shape:
	// a source property may carry instance storage or a computed accessor, while a companion property needs a
	// non-literal static field (ECMA-335 II.14.3 permits a CLR enum only one instance field and static literal fields).
	// Match source properties by their declaration origin so synthetic `entries` does not make every enum rich.
	val userProperties = ec.declarations.filterIsInstance<IrProperty>()
		.any { it.origin.toString() == "DEFINED" && !it.isFakeOverride }
	val initializers = ec.declarations.any { it is IrAnonymousInitializer }
	return implementedInterfaces || ctorParams || userMethods || entryBodies || userProperties || initializers
}

/**
 * A rich enum -> a plain class with static singleton instances (JVM-style; Codex-confirmed). Fields:
 * `__name`/`__ordinal` (Kotlin Enum metadata) + user props; per-entry `static readonly` field initialized
 * in the `.cctor`; `toString`->`__name`; `values()`->fresh array; `valueOf(name)`->linear match.
 */
internal fun BirEmitter.sourceRichEnumDefinitions(ec: IrClass): List<BirClassDefinition> {
	val savedSemanticOwner = activeSemanticOwner
	val savedSemanticDeclaration = activeSemanticOwnerDeclaration
	activeSemanticOwnerDeclaration = ec
	activeSemanticOwner = typeName(ec)
	checkUnimplementedClrEvents(ec)
	val (clrEventBackings, clrEventMethods) = sourceClrEvents(ec)
	val (clrEventForwarders, clrEventForwardMethods) = sourceClrEventForwarders(ec)
	val name = typeName(ec)
	val entries = ec.declarations.filterIsInstance<IrEnumEntry>()
	val enumCtors = ec.declarations.filterIsInstance<IrConstructor>()
	val primaryCtor = enumCtors.first { it.isPrimary }
	val userParams = primaryCtor.parameters.filter(::isValueParameter)
	fun metadataParams(c: IrConstructor): Pair<BirLocalSlot, BirLocalSlot> {
		val used = c.parameters.filter(::isValueParameter).mapTo(HashSet()) { it.name.asString() }
		fun fresh(base: String): BirLocalSlot {
			var candidate = base
			while (!used.add(candidate)) candidate = "_$candidate"
			return BirLocalSlot(candidate)
		}
		return fresh("__name") to fresh("__ordinal")
	}
	val nameStorage = allocateSourceStorageId()
	val ordinalStorage = allocateSourceStorageId()
	// User properties follow the CLR property model exactly like sourceClassDefinition: the access site emits an explicit property
	// identity and role (there is no rich-enum special case for user props — only name/ordinal route to the
	// __name/__ordinal fields), so the class must carry real accessors plus a
	// `properties` entry, with private backing storage shared with ordinary classes. A bare public field alone crashes
	// ilemit with "<Enum>.get_<prop> not found".
	// Only REAL user properties: kotlin.Enum's `name`/`ordinal` ride along as body-less fake overrides and
	// `entries` as an IrSyntheticBody getter (bir2cir realizes its list-valued property operation);
	// emitting their accessors would produce empty methods (ilverify ReturnMissing). A source accessor is either a
	// concrete IrBlockBody or an abstract body-less declaration; no other body shape belongs in this class.
	// A `companion { }` property of an enum is a static of the enum class, not per-entry state: it keeps its own
	// storage and accessors (below) and never reaches the entry constructor.
	val userProps = ec.declarations.filterIsInstance<IrProperty>().filter { p ->
		if (isKotlinStaticProperty(p)) return@filter false
		if (!p.isFakeOverride) return@filter true
		// If every entry body implements an interface property, FIR materializes the still-unimplemented base slot as an
		// abstract fake override. Keep that declaration on the abstract enum base so each entry subclass has a CLR slot
		// to override. Concrete inherited implementations remain omitted exactly as on an ordinary class.
		listOfNotNull(p.getter, p.setter).any { accessor ->
			isInheritedSynthetic(accessor) && accessor.modality == Modality.ABSTRACT &&
				selectedInheritedImplementation(accessor) == null
		}
	}
	fun emitsAccessor(a: IrSimpleFunction?) = a != null &&
		(a.body is IrBlockBody || (a.body == null && a.modality == Modality.ABSTRACT))
	fun emitsGet(p: IrProperty) = emitsAccessor(p.getter) && !p.isConst && !isClrField(p) && hasOrdinaryPropertySlot(p)
	fun emitsSet(p: IrProperty) = emitsAccessor(p.setter) && !p.isConst && !isClrField(p) && !isClrEventProperty(p)
	val userFields = sourceInstanceStorageFields(ec)
	val propAccessors = userProps.flatMap { p ->
		listOfNotNull(
			p.getter?.takeIf { emitsGet(p) }?.let { sourceAccessor(it, p.name.asString(), true) },
			p.setter?.takeIf { emitsSet(p) }?.let { sourceAccessor(it, p.name.asString(), false) })
	}
	val propsList = userProps.filter { emitsGet(it) }.map { p -> sourcePropertyDeclaration(p, emitsSet(p)) }
	// ctor(__name, __ordinal, <user params>). The frontend-authored property initializers below exclusively store
	// constructor properties; a regular parameter that is not `val`/`var` has no field and remains available to later
	// property initializers and init blocks as a constructor local.
	val (ctorParams, ctorBody) = withLocalBindingFrame {
		val (enumName, ordinal) = metadataParams(primaryCtor)
		val params = listOf(enumName.parameter(TypeNode.Fqn("kotlin.String")),
			ordinal.parameter(TypeNode.Fqn("kotlin.Int"))) + sourceParameters(userParams)
		// Expand the frontend primary constructor's initializer call in that constructor's own binding frame.
		val body = listOf(
			BirSetField(TypeNode.Fqn(name), BirThis(), "__name", enumName.read(), sourceFieldId = nameStorage),
			BirSetField(TypeNode.Fqn(name), BirThis(), "__ordinal", ordinal.read(), sourceFieldId = ordinalStorage)) +
			instanceInitializerStatements(ec)
		params to body
	}
	// Per-entry bodies (`PLUS { override fun apply(…)=… }`) become subclasses, but their presence alone does not make
	// the enum base abstract: a body-less sibling still constructs that base directly. Only an actual abstract member
	// requires an abstract base; Kotlin then requires every entry to implement it. (T A-109, #279.)
	val hasPerEntry = entries.any { it.correspondingClass != null }
	val absMethods = ec.declarations.filterIsInstance<IrSimpleFunction>()
		.filter { it.correspondingPropertySymbol == null && it.body == null && it.modality == Modality.ABSTRACT }
	val hasAbstractAccessor = userProps.any { p ->
		listOfNotNull(p.getter, p.setter).any { it.body == null && it.modality == Modality.ABSTRACT }
	}
	val baseAbstract = absMethods.isNotEmpty() || hasAbstractAccessor
	// base ctor must be callable from the entry subclasses -> protected (was private for the flat form).
	val ctor = BirConstructor(ctorParams, null, ctorBody, declarationId = emittedConstructorDeclarationId(primaryCtor),
		declarationSourceName = ".ctor", thisArgs = BirField.Null, vis = if (hasPerEntry) "protected" else "private", primary = primaryCtor.isPrimary)
	// Every secondary enum constructor remains a real constructor on the rich class. Prefix the same synthesized
	// metadata parameters, then preserve the frontend-selected `this(...)` target and its complete argument plan.
	// This is declaration projection only: bir2cir resolves the exact physical constructor from delegationSig.
	fun secondaryCtor(c: IrConstructor): BirConstructor = withLocalBindingFrame {
		val body = c.body as? IrBlockBody
		val site = body?.delegationSite(allowEnumCall = true)
		val delegating = site?.call
		if (delegating == null || delegating.symbol.owner.parent !== ec) {
			invariantBroken(c, "a rich enum secondary constructor has no same-enum delegation target")
			return@withLocalBindingFrame BirConstructor(emptyList(), null, emptyList(), thisArgs = BirField.Null, vis = "private")
		}
		val sourceParams = c.parameters.filter(::isValueParameter)
		val (nameParam, ordinalParam) = metadataParams(c)
		val params = (listOf(
			nameParam.parameter(TypeNode.Fqn("kotlin.String")),
			ordinalParam.parameter(TypeNode.Fqn("kotlin.Int"))) + sourceParameters(sourceParams))
		val (plan, delegatedArgs) = withDelegationPlan(site) { delegatedCtorArgs(delegating) }
		val thisArgs = (listOf(
			nameParam.read(), ordinalParam.read()) + delegatedArgs)
		val targetTypes = delegating.symbol.owner.parameters.filter(::isValueParameter)
			.map { birType(it.type) }
		val delegationSig = listOf(TypeNode.Fqn("kotlin.String"), TypeNode.Fqn("kotlin.Int")) + targetTypes
		// The delegated target owns instance initialization. A secondary body emits only its own statements after the
		// delegation; expanding an IrInstanceInitializerCall here would initialize the enum twice.
		val ownStatements = body.statements.flatMap { statement ->
			when {
				statement === site.statement || statement is IrInstanceInitializerCall -> emptyList()
				else -> stmt(statement)
			}
		}
		val emittedBody = preconditionChecks(c) + sourceScopeStatements(ownStatements, sourceLocalScopes.scope(body))
		val bindings = plan.bindingFacts().takeIf { !plan.isEmpty }
		val targetIdentity = declarationIdForPhysicalAllocation(delegating.symbol.owner)
		BirConstructor(params, null, emittedBody, declarationId = emittedConstructorDeclarationId(c),
			declarationSourceName = ".ctor", thisArgs = BirField.Value(thisArgs), delegationSig = delegationSig,
			delegationDeclarationId = targetIdentity, delegationBindings = bindings, vis = if (hasPerEntry) "protected" else "private", primary = c.isPrimary)
	}
	val ctors = listOf(ctor) + enumCtors.filter { !it.isPrimary }.map(::secondaryCtor)
	// instance fields: metadata + user props.
	val fields = (listOf(
		BirFieldDeclaration("__name", TypeNode.Fqn("kotlin.String"), initOnly = true,
			declarationId = storageDeclarationId(ec, "enum-name"), sourceFieldId = nameStorage),
		BirFieldDeclaration("__ordinal", TypeNode.Fqn("kotlin.Int"), initOnly = true,
			declarationId = storageDeclarationId(ec, "enum-ordinal"), sourceFieldId = ordinalStorage)) + userFields).toMutableList()
	// per-entry static singleton, init = new <Enum-or-entry-subclass>("NAME", ordinal, <entry ctor args>).
	val subDefs = ArrayList<BirClassDefinition>()
	val nameOrd = { i: Int, ent: IrEnumEntry -> listOf(BirConstant(TypeNode.Fqn("kotlin.String"), BirLiteral.TextLiteral(ent.name.asString())),
		BirConstant(TypeNode.Fqn("kotlin.Int"), BirLiteral.IntegerLiteral(i.toLong()))) }
	entries.forEachIndexed { i, ent ->
		val cc = ent.correspondingClass
		val attrs = sourceAttributes(ent.annotations).takeIf { it.isNotEmpty() }
		if (cc != null) {
			// A body entry `NAME(args) { override … }` is its own subclass `<>Enum_NAME : Enum`. The enum-super
			// args (the `args`) are baked into the subclass's base() call; the entry field constructs it with
			// just (__name, __ordinal) so the subclass ctor is uniform regardless of user params.
			val sub = "<>${name}_${ent.name.asString()}"
			val entryConstructor = cc.declarations.filterIsInstance<IrConstructor>().singleOrNull()
			if (entryConstructor == null) {
				invariantBroken(cc, "a rich enum entry body must have exactly one constructor")
				return@forEachIndexed
			}
			val definition = sourceEnumEntrySubclass(sub, name, cc, entryConstructor)
			subDefs.add(definition)
			fields.add(BirFieldDeclaration(ent.name.asString(), TypeNode.Fqn(name), isStatic = true, initOnly = true,
				init = BirField.Value(BirNew(TypeNode.Fqn(sub), nameOrd(i, ent), argTypes = listOf(TypeNode.Fqn("kotlin.String"), TypeNode.Fqn("kotlin.Int")),
					constructorDeclarationId = checkNotNull(definition.ctors.single().declarationId))),
				attrs = attrs, declarationId = storageDeclarationId(ent, "enum-entry"), sourceFieldId = enumEntryStorageId(ent)))
		} else {
			val site = (ent.initializerExpression as? IrExpressionBody)?.expression?.enumEntrySite()
			if (site == null) {
				invariantBroken(ent, "a rich enum entry has no enum-constructor call")
				return@forEachIndexed
			}
			val ecc = site.call
			// An entry's `NAME(args)` is an omitting call site too (`R(1)` on `enum class Col(val rgb: Int, val
			// label: String = "c")`), so it fills omitted defaults like every other call shape — under its own
			// evaluation plan (§2.7), which rides a `callEval` around this initializer because a static field's
			// initializer IS an expression position.
			val (entryPlan, entryArgs) = withDelegationPlan(site) { filledArgs(ecc) }
			val newArgs = nameOrd(i, ent) + entryArgs
			val selectedCtor = ecc.symbol.owner
			val selectedTypes = selectedCtor.parameters.filter(::isValueParameter)
				.map { birType(it.type) }
			val entrySig = listOf(TypeNode.Fqn("kotlin.String"), TypeNode.Fqn("kotlin.Int")) + selectedTypes
			val newEntry = BirNew(TypeNode.Fqn(name), newArgs, argTypes = entrySig, memberSignature = entrySig,
				constructorDeclarationId = declarationIdForPhysicalAllocation(selectedCtor))
			val init = entryPlan.wrap(newEntry, TypeNode.Fqn(name))
			fields.add(BirFieldDeclaration(ent.name.asString(), TypeNode.Fqn(name), isStatic = true, initOnly = true,
				init = BirField.Value(init), attrs = attrs, declarationId = storageDeclarationId(ent, "enum-entry"),
				sourceFieldId = enumEntryStorageId(ent)))
		}
	}
	// methods: concrete user methods + abstract member decls + toString + values() + valueOf().
	// A `companion { }` member rides the same list, marked static from the frontend's own fact.
	val declaredMethods = ec.declarations.filterIsInstance<IrSimpleFunction>()
		// A frontend-generated class-delegation forwarder owns a real body and interface slot just like a source method.
		// Other synthetic enum helpers remain excluded and are emitted explicitly below.
		.filter { (it.isSourceOrVersionEntry() || it.origin == IrDeclarationOrigin.DELEGATED_MEMBER) &&
			it.correspondingPropertySymbol == null && (it.body != null || it.isExternal) }
	val userMethods = declaredMethods.map { sourceMethod(it, static = isKotlinStaticFunction(it)) } +
		absMethods.map { sourceMethod(it, static = false) }
	val declaresToString = (declaredMethods + absMethods).any {
		!isKotlinStaticFunction(it) && it.name.asString() == "toString" && isAnySlotMethod(it)
	}
	val sf = { e: IrEnumEntry -> BirStaticFieldGet(ownerType = TypeNode.Fqn(name), name = e.name.asString(),
		sourceFieldId = enumEntryStorageId(e)) }
	// The synthesized name reader implements the toString this enum inherits, so it carries that member's override
	// closure (through kotlin.Enum to kotlin.Any) exactly as a source `override fun toString()` would.
	val inheritedToString = if (declaresToString) null else ec.declarations.filterIsInstance<IrSimpleFunction>()
		.single { isInheritedSynthetic(it) && !isKotlinStaticFunction(it) && it.name.asString() == "toString" && isAnySlotMethod(it) }
	val toStr = BirFunctionDeclaration(emptyList(), TypeNode.Fqn("kotlin.String"),
		listOf(BirReturn(BirFieldGet(TypeNode.Fqn(name), BirThis(), "__name", sourceFieldId = nameStorage))),
		name = "toString", isStatic = false,
		isOverride = true, isVirtual = true, objectOverride = true, vis = "public",
		overrides = inheritedToString?.let { overrideDeclarations(it) })
	fun enumApi(kind: IrSyntheticBodyKind, params: List<BirParameter>, ret: TypeNode, body: List<BirStatement>): BirFunctionDeclaration {
		val declaration = ec.richEnumApi(kind)
		val sourceName = declaration.name.asString()
		return BirFunctionDeclaration(params, ret, body, name = sourceName, generated = true, isStatic = true,
			isOverride = false, isVirtual = false, vis = "public", declarationId = declarationId(declaration))
	}
	val valuesArr = kotc.bir.BirNewArray(elem = TypeNode.Fqn(name), elems = entries.map { sf(it) })
	val valuesM = enumApi(IrSyntheticBodyKind.ENUM_VALUES, emptyList(), TypeNode.Array(TypeNode.Fqn(name)), listOf(BirReturn(valuesArr)))
	val valueOfName = BirLocalSlot("name")
	val voBranches = entries.map { ent ->
		BirConditionalBranch(BirObjectEquals(valueOfName.read(), BirConstant(TypeNode.Fqn("kotlin.String"), BirLiteral.TextLiteral(ent.name.asString()))),
			listOf(BirReturn(sf(ent))))
	}
	// Kotlin's `Enum.valueOf` throws IllegalArgumentException on an unknown name (@ClrTypeAlias System.ArgumentException).
	val voThrow = BirThrowExpression(newExc("kotlin.IllegalArgumentException", "No enum constant $name"))
	// With no entries there is no conditional arm: emit the failure as the method's unconditional body. Besides being
	// the faithful control-flow shape, this avoids manufacturing an `if` whose interpolated branch list starts with a
	// comma. Non-empty enums retain the ordinary linear name match followed by the same failure path.
	val voBody = if (entries.isEmpty()) {
		kotc.bir.BirExpressionStatement(expr = voThrow)
	} else {
		BirIf(voBranches + BirElseBranch(listOf(BirExpressionStatement(voThrow))))
	}
	val valueOfM = enumApi(IrSyntheticBodyKind.ENUM_VALUEOF, listOf(valueOfName.parameter(TypeNode.Fqn("kotlin.String"))),
		TypeNode.Fqn(name), listOf(voBody))
	// A `companion { }` property of an enum: static storage (initialized in the type initializer, after the entry
	// singletons declared above, which is the order Kotlin specifies) plus its own static accessors and CLR property.
	val staticProps = ec.declarations.filterIsInstance<IrProperty>().filter { isKotlinStaticProperty(it) }
	fun emitsStaticGet(p: IrProperty) = p.getter?.body is IrBlockBody && !p.isConst && !isClrField(p) && hasOrdinaryPropertySlot(p)
	fun emitsStaticSet(p: IrProperty) = p.setter?.body is IrBlockBody && !p.isConst && !isClrField(p)
	fields.addAll(sourceStaticPropertyFields(ec))
	val staticPropAccessors = staticProps.flatMap { p ->
		listOfNotNull(
			p.getter?.takeIf { emitsStaticGet(p) }?.let { sourceAccessor(it, p.name.asString(), true) },
			p.setter?.takeIf { emitsStaticSet(p) }?.let { sourceAccessor(it, p.name.asString(), false) })
	}
	val staticPropsList = staticProps.filter { emitsStaticGet(it) }.map { p -> sourcePropertyDeclaration(p, emitsStaticSet(p), kotlinStatic = true) }
	val allPropsList = propsList + staticPropsList
	// The inherited Enum implementation supplies a name only when the enum has no authored override.
	val defaultToString = if (declaresToString) emptyList() else listOf(toStr)
	val methods = (userMethods + propAccessors + staticPropAccessors + clrEventMethods + clrEventForwardMethods +
		defaultToString + listOf(valuesM, valueOfM))
	val ifaces = sourceInterfaceSuperTypes(ec)
	// As for an ordinary class, inherited default members are frontend-selected implementations. Preserve that
	// choice so bir2cir can allocate an exact MethodImpl when an unrelated CLR-shaped method would otherwise capture
	// the interface slot.
	val inheritedDefaultAccessors = ec.declarations.filterIsInstance<IrProperty>().flatMap { p ->
		listOfNotNull(
			sourceInheritedDefaultAccessor(p, p.getter, "get"),
			sourceInheritedDefaultAccessor(p, p.setter, "set"))
	}
	val inheritedDefaultMethods = ec.declarations.filterIsInstance<IrSimpleFunction>()
		.mapNotNull(::sourceInheritedDefaultMethod)
	// `enumRich:true` — a FAITHFUL "this class originated from a Kotlin enum" fact (not a CLR-shape decision), so
	// bir2cir's EnumIntrinsicLowering can lower `enumValues<ThisEnum>()` to the synthesized static values()/valueOf()
	// rather than the System.Enum-reflection semantic node (a rich enum is a plain class, invisible to that reflection).
	// `richEnum` is the durable round-trip declaration fact: it explicitly relates each source entry to its physical
	// singleton field, the two instance metadata slots, and the two compiler-generated physical APIs. A downstream
	// compiler must not reconstruct
	// enum meaning from those members' spellings or signatures. sourceRichEnumDefinitions likewise does not flatten a companion's
	// declarations into the enum class.
	val richEnumEntries = entries.map { ent ->
		BirRichEnumEntry(ent.name.asString(), storageDeclarationId(ent, "enum-entry"))
	}
	val richEnum = BirRichEnumDeclaration(richEnumEntries, storageDeclarationId(ec, "enum-name"), storageDeclarationId(ec, "enum-ordinal"),
		checkNotNull(valuesM.declarationId), checkNotNull(valueOfM.declarationId))
	val baseDef = BirClassDefinition(name, null, ifaces, fields.toList(), ctors, methods, enumRich = true,
		definitionKey = classDefinitions[ec],
		isAbstract = baseAbstract, vis = sourceVisOf(ec), semanticOwner = semanticTypeOwner(ec), properties = allPropsList,
		inheritedDefaultAccessors = inheritedDefaultAccessors.takeIf { it.isNotEmpty() },
		inheritedDefaultMethods = inheritedDefaultMethods.takeIf { it.isNotEmpty() },
		inheritedClassMethods = sourceInheritedClassMethods(ec).takeIf { it.isNotEmpty() }, richEnum = richEnum,
		iteratorImplementation = sourceIteratorImplementation(ec),
		clrEvents = clrEventBackings.takeIf { it.isNotEmpty() }, clrEventForwarders = clrEventForwarders.takeIf { it.isNotEmpty() },
		attrs = sourceAttributes(ec.annotations))
	// Emit the base enum class first, then each per-entry subclass.
	val result = listOf(baseDef) + subDefs
	activeSemanticOwner = savedSemanticOwner
	activeSemanticOwnerDeclaration = savedSemanticDeclaration
	return result
}

private data class EnumSuperCall(
	val args: List<BirExpression>,
	val bindings: List<BirCallBinding>?,
	val parameterTypes: List<TypeNode>,
	val declarationId: String? = null,
	val statement: org.jetbrains.kotlin.ir.IrStatement? = null)

/** The exact enum-super call a per-entry body's anonymous subclass makes. Omitted defaults are filled like every
 * constructor call site, while the selected constructor's source parameter types preserve overload identity after
 * the synthesized name/ordinal parameters. These args ride the subclass ctor's `baseArgs`, a DECLARATION slot with
 * no wrapping expression, so the call plan rides `delegationBindings`; bir2cir lowers it to `preStmts` that ilemit
 * emits ahead of the base call. */
private fun BirEmitter.enumSuperCall(ctor: IrConstructor): EnumSuperCall {
	val site = (ctor.body as? IrBlockBody)?.statements?.firstNotNullOfOrNull { it.enumEntrySite() }
	if (site == null) {
		invariantBroken(ctor, "a rich enum entry body has no enum-constructor call")
		return EnumSuperCall(emptyList(), null, emptyList())
	}
	val call = site.call
	val (plan, args) = withDelegationPlan(site) { filledArgs(call) }
	val parameterTypes = call.symbol.owner.parameters.filter(::isValueParameter)
		.map { birType(it.type) }
	return EnumSuperCall(args, plan.bindingFacts().takeIf { !plan.isEmpty }, parameterTypes,
		declarationIdForPhysicalAllocation(call.symbol.owner), site.statement)
}

/** Instance storage authored by a Kotlin class body. Ordinary classes, rich enums and entry subclasses share this
 * declaration rule; only their constructor/base-call shapes differ. */
internal fun BirEmitter.sourceInstanceStorageFields(klass: IrClass): List<BirFieldDeclaration> {
	val propertyFields = klass.declarations.filterIsInstance<IrProperty>().mapNotNull { p ->
		// The no-argument `by clrEvent()` marker's fictional field is replaced by event synthesis, and a companion
		// property's storage belongs to the enclosing type rather than each instance.
		if (isFieldLikeClrEvent(p) || hasStaticPropertyStorage(klass, p)) return@mapNotNull null
		val bf = p.backingField ?: return@mapNotNull null
		// Accessor-routed storage is an implementation detail. @ClrField / const retain their declared
		// visibility; a plain field with a more restricted setter has a read-only projected surface.
		val routed = p.getter != null && !p.isConst && !isClrField(p)
		val visibility = if (routed) "private" else visOf(p)
		val readOnly = true.takeIf { !routed && (!p.isVar || (p.setter != null && visOf(p.setter!!) != visOf(p))) }
		val attrs = sourceAttributes(if (routed || klass.declaresClrClassAbi()) bf.annotations
			else bf.annotations + propertyBindingAnnotations(p))
		// This exact association distinguishes backing storage from a field
		// next to an unrelated property with the same name.
		val backingGetter = p.getter?.takeIf { routed }?.let { declarationIdForPhysicalAllocation(it) }
		// A full value class can also have one property, but it does not declare
		// an inline underlying property in Kotlin metadata.
		val valueClassStorage = (klass.valueClassRepresentation as? InlineClassRepresentation)
			?.underlyingPropertyName?.takeIf { it == p.name }?.asString()
		val fieldDeclaration = if (!routed && visibility != "private" && !klass.declaresClrClassAbi()) storageDeclarationId(p, "property") else null
		BirFieldDeclaration(bf.name.asString(), birType(bf.type), vis = visibility.takeUnless { it == "public" }, readOnly = readOnly,
			sourceFieldId = sourceFieldId(bf),
			declarationId = fieldDeclaration,
			executableFieldId = if (fieldDeclaration == null) executableStorageId(bf) else null,
			isLateinit = true.takeIf { p.isLateinit }, lateinitDeclarationId = if (p.isLateinit) declarationId(p.getter!!) else null,
			isVolatile = true.takeIf { isVolatile(p) }, attrs = attrs,
			ctxFnType = fieldContextFunctionCount(p),
			annotationBackingGetter = backingGetter,
			annotationBackingRole = backingGetter?.let { if (p.isDelegated) "delegate" else "field" },
			valueClassStorage = valueClassStorage)
	}
	// Standalone frontend-synthesized fields (chiefly class-delegation storage) follow the same instance-initializer
	// expansion below as property backing fields.
	return propertyFields + syntheticInstanceStorageFields(klass)
}

internal fun BirEmitter.annotatedBackingGetter(property: IrProperty, routed: Boolean, attrs: List<BirAttribute>): String? =
	if (routed && attrs.isNotEmpty()) property.getter?.let { declarationIdForPhysicalAllocation(it) } else null

/** Frontend-owned instance storage not associated with a Kotlin property, chiefly a `by`-delegation receiver. */
private fun BirEmitter.syntheticInstanceStorageFields(klass: IrClass): List<BirFieldDeclaration> =
	klass.declarations.filterIsInstance<IrField>()
		.filter { it.correspondingPropertySymbol == null && !it.isStatic }
		.map { f ->
			val visibility = visOf(f)
			BirFieldDeclaration(f.name.asString(), birType(f.type), vis = visibility.takeUnless { it == "public" },
				readOnly = true.takeIf { f.isFinal }, sourceFieldId = sourceFieldId(f), executableFieldId = executableStorageId(f))
		}

/** Expand one frontend [IrInstanceInitializerCall] in declaration order. The caller owns constructor delegation and
 * installs the concrete BIR type identity before invoking this helper. */
internal fun BirEmitter.instanceInitializerStatements(klass: IrClass): List<BirStatement> {
	val statements = ArrayList<BirStatement>()
	klass.declarations.forEach { d ->
		when (d) {
			is IrProperty -> if (!isFieldLikeClrEvent(d) && !hasStaticPropertyStorage(klass, d)) {
				d.backingField?.let { field -> field.initializer?.let { initializer ->
					val expression = (initializer as IrExpressionBody).expression
					sourcePoint(expression)?.let(statements::add)
					statements.add(withClonedLocalFunctionIds(expression) {
						BirSetField(TypeNode.Fqn(typeName(klass)), BirThis(), field.name.asString(), expr(expression),
							sourceFieldId = sourceFieldId(field))
					})
				} }
			}
			is IrField -> if (d.correspondingPropertySymbol == null && !d.isStatic) d.initializer?.let { initializer ->
				val expression = (initializer as IrExpressionBody).expression
				sourcePoint(expression)?.let(statements::add)
				statements.add(withClonedLocalFunctionIds(expression) {
					BirSetField(TypeNode.Fqn(typeName(klass)), BirThis(), d.name.asString(), expr(expression),
						sourceFieldId = sourceFieldId(d))
				})
			}
			is IrAnonymousInitializer -> withClonedLocalFunctionIds(d) {
				statements.addAll(sourceBodyStatements(d.body))
			}
			else -> {}
		}
	}
	return statements
}

/** A per-entry enum body `NAME(args) { override fun … }` -> a subclass `<>Enum_NAME : Enum` whose ctor takes only
 *  (__name, __ordinal) and forwards them plus the baked-in `args` to the base ctor; carries overriding members. */
private fun BirEmitter.sourceEnumEntrySubclass(subName: String, baseName: String, cc: IrClass,
		entryConstructor: IrConstructor): BirClassDefinition = withLocalBindingFrame {
	// The frontend's anonymous entry class has no stable source name. Pin every member-body owner reference to the
	// explicit BIR subclass identity chosen above, just as lifted anonymous classes do before emitting their bodies.
	anonNames[cc] = subName
	val superCall = enumSuperCall(entryConstructor)
	checkUnimplementedClrEvents(cc)
	val (clrEventBackings, clrEventMethods) = sourceClrEvents(cc)
	val overrides = cc.declarations.filterIsInstance<IrSimpleFunction>()
		.filter { (it.body != null || it.isExternal) && it.correspondingPropertySymbol == null }
		.map { sourceMethod(it, static = false, semanticOwnerOverride = subName) }
	val entryProps = cc.declarations.filterIsInstance<IrProperty>().filter { !it.isFakeOverride }
	fun emitsGet(p: IrProperty) = p.getter?.body is IrBlockBody && !p.isConst &&
		!isClrField(p) && hasOrdinaryPropertySlot(p)
	fun emitsSet(p: IrProperty) = p.setter?.body is IrBlockBody && !p.isConst &&
		!isClrField(p) && !isClrEventProperty(p)
	val accessors = entryProps.flatMap { p ->
		listOfNotNull(
			p.getter?.takeIf { emitsGet(p) }?.let { sourceAccessor(it, p.name.asString(), true) },
			p.setter?.takeIf { emitsSet(p) }?.let { sourceAccessor(it, p.name.asString(), false) })
	}
	val properties = entryProps.filter { emitsGet(it) }.map { p ->
		sourcePropertyDeclaration(p, emitsSet(p), overrides = overrideDeclarations(p.getter!!, ordinaryPropertySlots = true))
	}
	val fields = sourceInstanceStorageFields(cc)
	val savedSemanticOwner = activeSemanticOwner
	val savedSemanticDeclaration = activeSemanticOwnerDeclaration
	activeSemanticOwnerDeclaration = cc
	activeSemanticOwner = subName
	val ctorBody = ArrayList<BirStatement>()
	(entryConstructor.body as? IrBlockBody)
		?.statements?.forEach { statement ->
			if (statement === superCall.statement) return@forEach
			when (statement) {
				is IrInstanceInitializerCall -> ctorBody.addAll(instanceInitializerStatements(cc))
				else -> ctorBody.addAll(stmt(statement))
			}
		}
	activeSemanticOwner = savedSemanticOwner
	activeSemanticOwnerDeclaration = savedSemanticDeclaration
	val enumName = BirLocalSlot("__name")
	val ordinal = BirLocalSlot("__ordinal")
	val baseArgs = listOf(enumName.read(), ordinal.read()) + superCall.args
	val delegationSig = (listOf(TypeNode.Fqn("kotlin.String"), TypeNode.Fqn("kotlin.Int")) +
		superCall.parameterTypes)
	val subCtor = BirConstructor(listOf(enumName.parameter(TypeNode.Fqn("kotlin.String")), ordinal.parameter(TypeNode.Fqn("kotlin.Int"))),
		baseArgs, ctorBody.toList(), declarationId = declarationId(entryConstructor), thisArgs = BirField.Null, delegationSig = delegationSig,
		delegationDeclarationId = superCall.declarationId, delegationBindings = superCall.bindings, vis = "public")
	// An enum-entry body is an anonymous subclass semantically owned by the enum declaration. Keep that fact explicit;
	// bir2cir chooses its physical nesting just like it does for an object expression or local class.
	BirClassDefinition(subName, TypeNode.Fqn(baseName), emptyList(), fields, listOf(subCtor), overrides + accessors + clrEventMethods,
		generated = true, isAbstract = false, vis = "public", semanticOwner = baseName,
		properties = properties, clrEvents = clrEventBackings.takeIf { it.isNotEmpty() })
}

/** Nested non-inner user classes inside [c] (recursively); excludes companion/inner/anonymous/@Clr. */
internal fun BirEmitter.nestedClasses(c: IrClass): List<IrClass> {
	val out = ArrayList<IrClass>()
	c.declarations.filterIsInstance<IrClass>()
		.filter { !it.isCompanion && !isExternalNetType(it) && it.name.asString() != "<no name provided>" }
		.forEach {
			if (it.kind == ClassKind.CLASS && !it.isInner) out.add(it)
			out.addAll(nestedClasses(it))
		}
	c.declarations.filterIsInstance<IrClass>().filter { it.isCompanion }.forEach { out.addAll(nestedClasses(it)) }
	return out
}

/** Nested singleton objects inside a class/object/interface (`TimeSource.Monotonic`). */
internal fun BirEmitter.nestedObjects(c: IrClass): List<IrClass> {
	val out = ArrayList<IrClass>()
	c.declarations.filterIsInstance<IrClass>()
		.filter { !it.isCompanion && !isExternalNetType(it) && it.name.asString() != "<no name provided>" }
		.forEach {
			if (it.kind == ClassKind.OBJECT) out.add(it)
			out.addAll(nestedObjects(it))
		}
	c.declarations.filterIsInstance<IrClass>().filter { it.isCompanion }.forEach { out.addAll(nestedObjects(it)) }
	return out
}

/** Nested enum classes inside a class/object/interface (`Base64.PaddingOption`). */
internal fun BirEmitter.nestedEnums(c: IrClass): List<IrClass> {
	val out = ArrayList<IrClass>()
	c.declarations.filterIsInstance<IrClass>()
		.filter { !isExternalNetType(it) && it.name.asString() != "<no name provided>" }
		.forEach { if (it.kind == ClassKind.ENUM_CLASS) out.add(it); out.addAll(nestedEnums(it)) }
	return out
}

/** Nested interfaces (recursively) inside a class OR interface (`TimeSource.WithComparableMarks`); emitted as real
 *  nested types so a supertype reference to the bare name resolves. */
internal fun BirEmitter.nestedInterfaces(c: IrClass): List<IrClass> {
	val out = ArrayList<IrClass>()
	c.declarations.filterIsInstance<IrClass>()
		.filter { !isExternalNetType(it) && it.name.asString() != "<no name provided>" }
		.forEach { if (it.kind == ClassKind.INTERFACE) out.add(it); out.addAll(nestedInterfaces(it)) }
	return out
}

/** Nested annotation classes (recursively) inside a class/object/interface. */
internal fun BirEmitter.nestedAnnotationClasses(c: IrClass): List<IrClass> {
	val out = ArrayList<IrClass>()
	c.declarations.filterIsInstance<IrClass>()
		.filter { !isExternalNetType(it) && it.name.asString() != "<no name provided>" }
		.forEach {
			if (it.kind == ClassKind.ANNOTATION_CLASS) out.add(it)
			out.addAll(nestedAnnotationClasses(it))
		}
	return out
}

/** Inner declarations below any named classifier, including classes owned by companions and objects. */
internal fun BirEmitter.innerClasses(c: IrClass): List<IrClass> {
	val out = ArrayList<IrClass>()
	c.declarations.filterIsInstance<IrClass>()
		.filter { !isExternalNetType(it) && it.name.asString() != "<no name provided>" }
		.forEach { if (it.kind == ClassKind.CLASS && it.isInner) out.add(it); out.addAll(innerClasses(it)) }
	return out
}

/** Complete enclosing declaration frame, outermost owner first, including a lifted owner's lexical captures. */
internal fun BirEmitter.innerEnclosingTypeParams(klass: IrClass): List<org.jetbrains.kotlin.ir.declarations.IrTypeParameter> {
	if (!klass.isInner) return emptyList()
	val result = mutableListOf<org.jetbrains.kotlin.ir.declarations.IrTypeParameter>()
	var p = klass.parent as? IrClass
	while (p != null) {
		result.addAll(0, p.typeParameters + liftedTypeParameters(p))
		p = if (p.isInner) p.parent as? IrClass else null
	}
	return result
}

/** Enclosing parameters in Kotlin inner-application order: immediate owner first, then each owner moving outward. */
internal fun BirEmitter.innerSemanticEnclosingTypeParams(
	klass: IrClass,
): List<org.jetbrains.kotlin.ir.declarations.IrTypeParameter> {
	if (!klass.isInner) return emptyList()
	val result = mutableListOf<org.jetbrains.kotlin.ir.declarations.IrTypeParameter>()
	var child = klass
	while (child.isInner) {
		val parent = child.parent as? IrClass ?: break
		result.addAll(parent.typeParameters)
		child = parent
	}
	return result
}

/** Close the inner declaration's complete semantic application from the frontend arguments and lifted-owner facts. */
internal fun BirEmitter.innerTypeArguments(klass: IrClass, arguments: List<TypeNode>): List<TypeNode> {
	val own = klass.typeParameters.mapIndexed { index, parameter ->
		arguments.getOrNull(index) ?: typeArgSubst[parameter] ?: tvOf(parameter)
	}
	val selected = innerSemanticEnclosingTypeParams(klass).zip(arguments.drop(own.size)).toMap()
	val enclosing = ArrayList<TypeNode>()
	var child = klass
	while (child.isInner) {
		val parent = child.parent as? IrClass ?: break
		for (parameter in parent.typeParameters + liftedTypeParameters(parent))
			enclosing.add(selected[parameter] ?: typeArgSubst[parameter] ?: tvOf(parameter))
		child = parent
	}
	return own + enclosing
}

internal fun BirEmitter.innerEnclosingBindings(
	inner: IrClass, immediateReceiver: kotc.bir.BirExpression,
): List<Pair<IrValueDeclaration, kotc.bir.BirExpression>> {
	var owner = inner.parent as? IrClass ?: return emptyList()
	var receiver = immediateReceiver
	val result = mutableListOf<Pair<IrValueDeclaration, kotc.bir.BirExpression>>()
	while (true) {
		owner.thisReceiver?.let { result.add(it to receiver) }
		// A lifted owner stores free lexical values too. An inner declaration reaches those values through the
		// same enclosing instance, not through its own `this` or a no-longer-live function local.
		for ((declaration, field) in captureFieldPairs(owner, localClassCaptures[owner].orEmpty()))
			result.add(declaration to kotc.bir.BirFieldGet(ownerType = birType(owner.defaultType), recv = receiver, name = field,
				memberVisibility = "private", sourceFieldId = captureStorageId(owner, declaration)))
		if (!owner.isInner) break
		val parent = owner.parent as? IrClass ?: break
		// This lexical capture is private storage. A carried default can move its read into another module;
		// bir2cir then selects the access mechanism from this privilege and the referenced field declaration.
		receiver = kotc.bir.BirFieldGet(ownerType = birType(owner.defaultType), recv = receiver, name = "__outer", outer = true,
			memberVisibility = "private", sourceFieldId = parent.thisReceiver?.let { captureStorageId(owner, it) })
		owner = parent
	}
	return result
}

internal fun BirEmitter.sourceInnerClassDefinition(inner: IrClass): BirClassDefinition {
	val outerThis = (inner.parent as? IrClass)?.thisReceiver
		?: return sourceClassDefinition(inner)
	// An inner class can name every enclosing instance, not just its immediate owner. Author the complete receiver
	// chain while rendering the declaration: Leaf.this.__outer reaches Middle, and another __outer reaches Outer.
	// Each edge is an explicit Kotlin inner relation; bir2cir later supplies the constructed CLR owner TypeSpecs.
	val saved = java.util.IdentityHashMap<IrValueDeclaration, SelectedValueBinding?>()
	val immediate = kotc.bir.BirFieldGet(ownerType = birType(inner.defaultType), recv = kotc.bir.BirThis(), name = "__outer", outer = true,
		memberVisibility = "private", sourceFieldId = captureStorageId(inner, outerThis))
	for ((declaration, receiver) in innerEnclosingBindings(inner, immediate)) {
		saved[declaration] = captureSubst[declaration]
		captureSubst[declaration] = SelectedValueBinding.CaptureOrReceiver(receiver)
	}
	return try {
		sourceClassDefinition(inner, listOf(outerThis to "__outer"))
	} finally {
		for ((declaration, prior) in saved) {
			if (prior != null) captureSubst[declaration] = prior else captureSubst.remove(declaration)
		}
	}
}

/** `@kotlin.clr.ClrField` opt-out: emit this property as a plain (public) CLR FIELD, no accessor/property. */
internal fun BirEmitter.isClrField(p: IrProperty): Boolean =
	p.annotations.any { it.type.classFqName?.asString() == "kotlin.clr.ClrField" }

/** `@kotlin.concurrent.Volatile` on a `var`'s backing field: a pure Kotlin-language fact (like `suspend`/
 *  `@Synchronized`, NOT a `@Clr*` binding). Emit a `"volatile":true` FIELD flag; bir2cir threads it through and
 *  ilemit lowers it to a CLR volatile field (`modreq(IsVolatile)` + `volatile.` prefix — the C# `volatile` shape).
 *  Matched by the field's OR the property's annotations (the FIELD-targeted annotation can land on either IR node). */
internal fun BirEmitter.isVolatile(p: IrProperty): Boolean {
	fun hasVol(anns: List<IrConstructorCall>) =
		anns.any { it.type.classFqName?.asString() == "kotlin.concurrent.Volatile" }
	return hasVol(p.annotations) || (p.backingField?.let { hasVol(it.annotations) } ?: false)
}

/** The standard KLIB IS_LATEINIT flag can live on the lazy FIR declaration even when Kotlin 2.4's static-property
 * fake-override wrapper does not copy it onto the materialized IrProperty. Read the declaration-owned fact from
 * either representation; this is still Kotlin metadata, not a CLR-layout inference. */
internal fun BirEmitter.isLateinitProperty(p: IrProperty): Boolean =
	p.isLateinit ||
		(p as? org.jetbrains.kotlin.fir.lazy.Fir2IrLazyProperty)?.fir?.isLateInit == true

/** An event declaration, not an ordinary property storing a first-class ClrEvent handle. The projection marker
 *  and overridden declarations preserve that role through fake overrides and class delegation. */
internal fun BirEmitter.isClrEventProperty(p: IrProperty): Boolean {
	val seen = HashSet<IrProperty>()
	fun event(property: IrProperty): Boolean = seen.add(property) && (
		property.annotations.any { it.type.classFqName?.asString() == "kotlin.clr.ClrEventDeclaration" } ||
		clrEventDelegateCall(property) != null || property.overriddenSymbols.any { event(it.owner) })
	return event(p)
}

/** Event accessors do not replace an ordinary Kotlin property slot in the override closure. */
internal fun BirEmitter.hasOrdinaryPropertySlot(p: IrProperty): Boolean {
	val seen = HashSet<IrProperty>()
	fun ordinary(property: IrProperty): Boolean = seen.add(property) &&
		(!isClrEventProperty(property) || property.overriddenSymbols.any { ordinary(it.owner) })
	return ordinary(p)
}

/** The direct `clrEvent(...)` delegate-initializer call (§4.2/§5 of design-clr-event-model.md), or
 *  null. A DELEGATED property whose delegate expression is a call to `kotlin.clr.clrEvent` — the marker "synthesize the
 *  field-like .NET event impl here" (a backing delegate field + add_/remove_/raise_ accessors). Distinguished from the
 *  ELIDE case (isClrEventProperty, a CONCRETE fake-override inherited from a .NET base) by BEING delegated with this
 *  initializer: a fake-override is not delegated and has no clrEvent() initializer. A supplied policy is real storage. */
internal fun BirEmitter.clrEventDelegateCall(p: IrProperty): IrCall? {
	if (!p.isDelegated) return null
	val init = (p.backingField?.initializer as? IrExpressionBody)?.expression as? IrCall ?: return null
	return if (init.symbol.owner.fqNameWhenAvailable?.asString() == "kotlin.clr.clrEvent") init else null
}

/** Only the no-argument marker has fictional storage. A policy is a real
 * delegate value, initialized once at the property's ordinary Kotlin position. */
internal fun BirEmitter.isFieldLikeClrEvent(p: IrProperty): Boolean =
	clrEventDelegateCall(p)?.let { call -> call.symbol.owner.parameters.none(::isValueParameter) } == true

/** Declared native-event implementations require `by clrEvent()` or `by clrEvent(policy)`; an ordinary handle-valued
 *  property cannot supply add/remove accessors. Abstract containers and abstract fake accessors defer implementation
 *  to concrete classes/enum entries, whose missing abstract members are rejected by the Kotlin frontend. An enum can
 *  retain an abstract fake accessor even when its Kotlin modality is not ABSTRACT; sourceRichEnumDefinitions preserves that obligation.
 *  Concrete fake overrides inherit the projected Kotlin declaration, including native default interface events.
 *  Physical interface satisfaction belongs to bir2cir; the Kotlin frontend checks abstract getter obligations. */
internal fun BirEmitter.checkUnimplementedClrEvents(klass: IrClass) {
	for (p in klass.declarations.filterIsInstance<IrProperty>()) {
		if (!isClrEventProperty(p) || p.isFakeOverride || p.getter?.modality == Modality.ABSTRACT ||
			clrEventDelegateCall(p) != null ||
			p.origin == IrDeclarationOrigin.DELEGATED_MEMBER) continue
		hadError = true
		messageCollector?.report(CompilerMessageSeverity.ERROR,
			"event '${p.name.asString()}' requires `by clrEvent()` or `by clrEvent(policy)`; " +
				"an ordinary handle-valued property does not implement CLR event accessors", locationOf(p))
	}
}

private fun BirEmitter.clrEventOverrideProperties(property: IrProperty): List<IrProperty> =
	property.overriddenSymbols.map { it.owner }.filter(::isClrEventProperty).flatMap { inherited ->
		if (selectedClrEvent(inherited) != null) listOf(inherited)
		else inherited.getter?.collectRealOverrides().orEmpty().mapNotNull { it.correspondingPropertySymbol?.owner }
			.filter(::isClrEventProperty)
	}.distinctBy { it.symbol }

private fun BirEmitter.clrEventOverride(property: IrProperty, target: IrProperty, kind: String, classOverride: Boolean = false): BirOverride {
	val selected = selectedClrEvent(target)
	val declaration = selected?.first ?: target
	val owner = declaration.parent as IrClass
	return BirOverride(overrideOwnerType(property.getter!!, owner), declaration.name.asString(), kind, 1,
		nativeClassEventOverride = true.takeIf { classOverride && selected != null },
		nativeEvent = selected?.second, eventDeclarationId = if (selected == null) eventDeclarationId(declaration) else null)
}

internal fun BirEmitter.selectedLocalEvent(property: IrProperty): IrProperty? {
	val original = property.takeUnless { it.isFakeOverride }
		?: property.getter?.resolveFakeOverride()?.correspondingPropertySymbol?.owner
		?: return null
	return original.takeIf { clrEventDelegateCall(it) != null ||
		it.origin == IrDeclarationOrigin.DELEGATED_MEMBER && isClrEventProperty(it) }
}

internal fun BirEmitter.eventDeclarationId(property: IrProperty): String =
	requireNotNull(property.getter?.let(::declarationIdForPhysicalAllocation)) {
		"Local event '${property.name}' has no declaration identity"
	}

/** Synthesize event backing directives and accessor shells for `val E by clrEvent()` on [klass].
 *  The shells preserve the Kotlin override edges and any imported add/remove selections.
 *  bir2cir chooses the concrete delegates and emits the CLR implementation slots. */
internal fun BirEmitter.sourceClrEvents(klass: IrClass): Pair<List<BirClrEventBacking>, List<BirFunctionDeclaration>> {
	val backings = ArrayList<BirClrEventBacking>()
	val methods = ArrayList<BirFunctionDeclaration>()
	val unit = TypeNode.Fqn("kotlin.Unit")
	for (p in klass.declarations.filterIsInstance<IrProperty>()) {
		val delegateCall = clrEventDelegateCall(p) ?: continue
		val name = p.name.asString()
		val isStatic = isKotlinStaticProperty(p)
		val kotlinStatic = true.takeIf { isStatic }
		// `var E by clrEvent()` is a hard error — an event is a read-only handle (subscribe/unsubscribe/raise, never reassign).
		if (p.isVar) {
			hadError = true
			messageCollector?.report(CompilerMessageSeverity.ERROR,
				"an event must be declared `val`, not `var` (`val $name by clrEvent()`) — an event handle is subscribed/raised, never reassigned",
				locationOf(p))
			continue
		}
		val handlerArg = (p.getter?.returnType as? IrSimpleType)?.arguments?.firstOrNull() as? IrTypeProjection
		if (handlerArg?.type == null) {
			hadError = true
			messageCollector?.report(CompilerMessageSeverity.ERROR,
				"cannot infer the event handler type for `val $name by clrEvent()`; annotate it `ClrEvent<(…) -> Unit>`",
				locationOf(p))
			continue
		}
		val handler = birType(handlerArg.type)
		// The Kotlin override edge selects the event. Its projected metadata
		// keeps the actual MethodSemantics, including inherited CLR applications.
		val overridden = clrEventOverrideProperties(p)
		val classEdge = overridden.firstOrNull {
			val kind = ((selectedClrEvent(it)?.first ?: it).parent as? IrClass)?.kind
			kind == ClassKind.CLASS || kind == ClassKind.ENUM_CLASS
		}
		val localClassEdge = classEdge?.takeUnless { selectedClrEvent(it) != null }
		val classOverride = (localClassEdge?.parent as? IrClass)?.let { overrideOwnerType(p.getter!!, it) }
		val baseEventId = localClassEdge?.takeIf { clrEventDelegateCall(it) != null }?.let(::eventDeclarationId)
		val eventId = eventDeclarationId(p)
		fun overridesFor(kind: String) = overridden.takeIf { it.isNotEmpty() }?.map { clrEventOverride(p, it, kind, it === classEdge) }
		val visibility = visOf(p)
		val publishedApi = sourceAttributes(p.annotations.filter { it.type.classFqName?.asString() == "kotlin.PublishedApi" })
		fun accessor(mname: String, kind: String, ov: List<BirOverride>?) =
			BirFunctionDeclaration(listOf(BirLocalSlot("value").parameter(handler)), unit, listOf(BirClrEventAccessor(kind, eventId)),
				name = mname, isStatic = isStatic, kotlinStatic = kotlinStatic, isOverride = false, isVirtual = false,
				isAbstract = false, objectOverride = false, vis = visibility, attrs = publishedApi, overrides = ov)
		val policyField = if (delegateCall.symbol.owner.parameters.any(::isValueParameter)) {
			val field = p.backingField ?: error("custom CLR event '$name' has no Kotlin delegate field")
			field.name.asString()
		} else null
		backings.add(BirClrEventBacking(name, isStatic, propertyAssociation(p), handlerType = handler, modality = p.modality.name.lowercase(),
			eventDeclarationId = eventId,
			classOverrideOwner = classOverride, classOverrideEventDeclarationId = baseEventId, policyField = policyField))
		// Preserve source override owners and modality; bir2cir selects native slot reuse, delegate signatures and
		// whether a referenced event has a raise slot at all. These shells do not choose that physical representation.
		methods.add(accessor("add_$name", kind = "add", ov = overridesFor("event-add")))
		methods.add(accessor("remove_$name", kind = "remove", ov = overridesFor("event-remove")))
		methods.add(accessor("raise_$name", kind = "raise", ov = null))
	}
	return backings to methods
}

/** #186 — a CLR interface event reached through Kotlin class delegation (`class A : B by c`) is represented in IR as
 *  a DELEGATED_MEMBER `ClrEvent<T>` property whose getter forwards to the synthesized `$$delegate_N` field. A CLR event
 *  is not a real Kotlin getter, so emit add_/remove_ declaration shells plus a pure BIR forwarding directive instead.
 *  The directive carries only facts already present in Kotlin IR; bir2cir resolves the CLR delegate/accessors. */
internal fun BirEmitter.sourceClrEventForwarders(klass: IrClass): Pair<List<BirClrEventForwarder>, List<BirFunctionDeclaration>> {
	val forwards = ArrayList<BirClrEventForwarder>()
	val methods = ArrayList<BirFunctionDeclaration>()
	val unit = TypeNode.Fqn("kotlin.Unit")
	for (p in klass.declarations.filterIsInstance<IrProperty>()) {
		if (p.origin != IrDeclarationOrigin.DELEGATED_MEMBER || !isClrEventProperty(p)) continue
		val getter = p.getter ?: continue
		val ret = (getter.body as? IrBlockBody)?.statements?.singleOrNull() as? IrReturn ?: continue
		val targetCall = ret.value as? IrCall ?: continue
		val target = dispatchReceiver(targetCall) ?: continue
		val handlerArg = (getter.returnType as? IrSimpleType)?.arguments?.firstOrNull() as? IrTypeProjection
		val handlerType = handlerArg?.type ?: continue
		val name = p.name.asString()
		val handler = birType(handlerType)
		val eventId = eventDeclarationId(p)
		val overridden = clrEventOverrideProperties(p)
		fun overridesFor(kind: String) = overridden.takeIf { it.isNotEmpty() }?.map { clrEventOverride(p, it, kind) }
		fun accessor(kind: String) =
			BirFunctionDeclaration(listOf(BirLocalSlot("value").parameter(handler)), unit, listOf(BirClrEventAccessor(kind, eventId)),
				name = "${kind}_$name", isStatic = false, isOverride = false, isVirtual = true, isAbstract = false,
				objectOverride = false, vis = "public", overrides = overridesFor("event-$kind"))

		val targetProperty = targetCall.symbol.owner.correspondingPropertySymbol?.owner
		val selected = targetProperty?.let(::selectedClrEvent)
		val localTarget = if (selected == null) targetProperty?.let(::selectedLocalEvent) else null
		val owner = (selected?.first ?: localTarget)?.parent as? IrClass
		val declarationType = owner?.let { selectedMemberOwner(it, target.type) } ?: birType(target.type)
		forwards.add(BirClrEventForwarder(name, propertyAssociation(p), eventId, declarationType, expr(target),
			targetEventDeclarationId = localTarget?.let(::eventDeclarationId), nativeEvent = selected?.second))
		methods.add(accessor("add"))
		methods.add(accessor("remove"))
	}
	return forwards to methods
}

/** STEP-1 (kotc->bir2cir clrName migration) — a PURE-KOTLIN override marker for an emitted member: the transitive
 *  closure of interface/base members it overrides, each as {owner FQN, Kotlin member name, kind, arity}. NO CLR
 *  knowledge (no @ClrIntrinsic read, no BCL name). bir2cir (Step 2) consumes this + the ref.dll @ClrIntrinsic to
 *  derive the BCL slot name. bir2cir consumes and strips the transient `overrides` key before the CIR boundary.
 *  `member` is the property name
 *  for an accessor (kind getter/setter) so bir2cir can resolve the external Property/MethodSemantics slot. */
private fun IrSimpleFunction.overrideReceiver(): IrType? {
	val owner = (parent as? IrClass) ?: (correspondingPropertySymbol?.owner?.parent as? IrClass) ?: return null
	// An anonymous object's this type can omit lexical parameters. Supertype traversal
	// expects the complete declaration frame, not the subset captured in the lifted BIR class.
	return owner.symbol.typeWithParameters(extractTypeParameters(owner))
}

private fun BirEmitter.overrideOwnerType(fn: IrSimpleFunction, owner: IrClass): TypeNode {
	// The constructed supertype is a frontend type-system fact. Preserve it when available so bir2cir can distinguish
	// CLR generic definitions that share a source-facing FQN and can compare the inherited declaration in the
	// overriding class's type frame. A missing type-system answer stays a bare identity; do not invent type arguments.
	// Use the frontend's constructed supertype itself. External IR stubs may not expose their declaration type
	// parameters even though the subclass supertype carries concrete arguments; ownerSpec intentionally treats such
	// declarations as non-generic and would discard those arguments.
	return fn.overrideReceiver()?.let { correspondingSupertypeApplications(it, owner).singleOrNull() }
		?.let(::birType) ?: classifierHead(owner)
}

private fun BirEmitter.inheritedOverrideTargets(declaration: IrSimpleFunction, owner: IrType,
	onApplication: ((IrSimpleFunction, IrType) -> Unit)?): List<BirInheritedOverrideTarget>? {
	val seen = HashSet<Triple<IrSimpleFunction, IrType, Boolean>>()
	val selected = LinkedHashMap<Triple<TypeNode, String, String?>, BirInheritedOverrideTarget>()
	fun walk(fn: IrSimpleFunction, application: IrType, indirect: Boolean) {
		if (!seen.add(Triple(fn, application, indirect))) return
		onApplication?.invoke(fn, application)
		val declared = !isInheritedSynthetic(fn)
		if (fn !== declaration && (declared || ownsInheritedAbstractDeclaration(fn))) {
			// A declared ancestor is either a Kotlin declaration or an imported CLR MethodDef. Both are the lineage's
			// identity; a native one is named by its MethodDef key because it has no Kotlin declaration ID.
			val id = declarationIdForPhysicalAllocation(fn)
			val nativeKey = if (id == null && declared) nativeDeclarationKey(fn, "methodKey") else null
			// An imported iteration or await view has no MethodDef; its projection identity names it.
			val iteratorProtocol = if (id == null && nativeKey == null && declared) clrExternalMember(fn)?.iteratorProtocol else null
			val awaitBridge = id == null && nativeKey == null && iteratorProtocol == null && declared && isClrAwaitBridge(fn)
			val nativeEvent = if (id == null && nativeKey == null && iteratorProtocol == null && !awaitBridge && declared)
				importedEventView(fn) else null
			if (id != null || nativeKey != null || iteratorProtocol != null || awaitBridge || nativeEvent != null) {
				val target = birType(application)
				val projected = nativeKey?.let { clrExternalMember(fn)?.owner }
				val identity = id ?: nativeKey?.let { "native:$it" } ?: iteratorProtocol?.let { "iterator:$it" }
					?: nativeEvent?.let { "event:${it.addKey}" } ?: "await:${fn.name}"
				val key = Triple(target, identity, projected)
				val throughDeclaration = indirect || !declared
				if (!throughDeclaration || key !in selected)
					selected[key] = BirInheritedOverrideTarget(target, declarationId = id, nativeMethodKey = nativeKey,
						projectedDeclaringOwner = projected,
						iteratorProtocol = iteratorProtocol, awaitBridge = true.takeIf { awaitBridge }, nativeEvent = nativeEvent,
						indirect = true.takeIf { throughDeclaration })
			}
		}
		for (edge in fn.overriddenSymbols) {
			val parent = edge.owner
			val ownerClass = parent.parent as? IrClass ?: continue
			val unique = correspondingSupertypeInstantiation(application, ownerClass,
				allowCapturedArguments = true, skipAmbiguous = true)
			if (unique != null) {
				walk(parent, unique, indirect || declared)
				continue
			}
			// IR's open symbol alone cannot distinguish multiple constructions.
			// FIR's owning view retains the exact substituted override edges.
			val frame = fn.parent as? IrClass ?: continue
			val parameters = frame.typeParameters + innerSemanticEnclosingTypeParams(frame)
			val arguments = (application as? IrSimpleType)?.arguments ?: continue
			if (parameters.size != arguments.size) continue
			val substitution = if (parameters.isEmpty()) null else org.jetbrains.kotlin.ir.types.IrTypeSubstitutor(
				parameters.map { it.symbol }, arguments, true)
			for (edgeApplication in constructedOverrides?.forInheritedView(fn).orEmpty()) {
				if (edgeApplication.declaration.symbol !== parent.symbol) continue
				val selectedApplication = substitution?.substitute(edgeApplication.owner) ?: edgeApplication.owner
				walk(parent, selectedApplication, indirect || declared)
			}
		}
	}
	walk(declaration, owner, false)
	return selected.values.toList().takeIf { it.isNotEmpty() }
}

/** Every override fact names the base declaration it selects. A declared base is named by its Kotlin declaration ID,
 *  its imported MethodDef key, its imported field key (a CLR field projected as a Kotlin property), its imported
 *  event (an accessor of the event's Kotlin view), or its imported iteration or await view; an inherited view (fake override) is named by the declarations its lineage reaches. A fact
 *  without one of those is a producer defect: no consumer may recover it from the member's name or shape. */
private fun BirEmitter.overrideEdge(declaration: IrSimpleFunction, owner: TypeNode, member: String, kind: String, arity: Int,
	ownerApplication: IrType? = null, onApplication: ((IrSimpleFunction, IrType) -> Unit)? = null): BirOverride {
	val selected = declaration.takeUnless(::isInheritedSynthetic)
	val key = selected?.let { nativeDeclarationKey(it, "methodKey") }
	val owned = selected ?: declaration.takeIf(::ownsInheritedAbstractDeclaration)
	val declarationId = owned?.let(::declarationIdForPhysicalAllocation)
	val anonymous = selected?.takeIf { key == null && declarationId == null }
	val fieldKey = anonymous?.let { nativeDeclarationKey(it.correspondingPropertySymbol?.owner ?: it, "fieldKey") }
	val iteratorProtocol = anonymous?.takeIf { fieldKey == null }?.let(::clrExternalMember)?.iteratorProtocol
	val awaitBridge = anonymous?.takeIf { fieldKey == null && iteratorProtocol == null }?.let(::isClrAwaitBridge) == true
	// An accessor of an imported CLR event's Kotlin view owns no MethodDef; the event's own add/remove keys name it.
	val nativeEvent = anonymous?.takeIf { fieldKey == null && iteratorProtocol == null && !awaitBridge }?.let(::importedEventView)
	val inheritedTargets = if (selected == null) inheritedOverrideTargets(declaration, ownerApplication
		?: error("inherited override view '${declaration.name}' has no constructed owner application"), onApplication) else {
		// A declared MethodDef is still an intermediate step on a selected
		// override path. Its own identity doesn't replace its ancestors' paths.
		if (ownerApplication != null && onApplication != null)
			inheritedOverrideTargets(declaration, ownerApplication, onApplication)
		null
	}
	if (declarationId == null && key == null && fieldKey == null && iteratorProtocol == null && !awaitBridge && nativeEvent == null
		&& inheritedTargets.isNullOrEmpty())
		error("override of '${(owner as? TypeNode.Fqn)?.name}.$member' ($kind) selects no declaration identity")
	return BirOverride(owner, member, kind, arity,
		declarationId = declarationId, nativeMethodKey = key,
		inheritedTargets = inheritedTargets,
		projectedDeclaringOwner = selected?.takeIf { key != null }?.let(::clrExternalMember)?.owner,
		nativeFieldKey = fieldKey, iteratorProtocol = iteratorProtocol, awaitBridge = true.takeIf { awaitBridge },
		nativeEvent = nativeEvent)
}

/** The imported event an accessor of its Kotlin view stands for: the view owns no MethodDef of its own. */
private fun BirEmitter.importedEventView(fn: IrSimpleFunction): kotc.bir.BirNativeEventBinding? =
	fn.correspondingPropertySymbol?.owner?.takeIf(::isClrEventProperty)?.let(::selectedClrEvent)?.second

private fun isClrAwaitBridge(fn: IrSimpleFunction): Boolean =
	fn.annotations.any { it.type.classFqName?.asString() == "kotlin.clr.ClrAwaitBridge" }

internal fun BirEmitter.methodOverrideEdge(declaration: IrSimpleFunction, owner: TypeNode, ownerApplication: IrType?): BirOverride =
	overrideEdge(declaration, owner, declaration.name.asString(), "method", emittedParamCount(declaration), ownerApplication)

private data class OverrideSourceEdge(val declaration: IrSimpleFunction, val member: String, val kind: String, val arity: Int)

private fun BirEmitter.methodOverrideSource(declaration: IrSimpleFunction) =
	OverrideSourceEdge(declaration, declaration.name.asString(), "method", emittedParamCount(declaration))

private fun BirEmitter.emitOverrideClosure(receiver: IrType?, edges: List<OverrideSourceEdge>,
	selected: List<kotc.frontend.FirOverrideConstructions.Entry> = emptyList(),
	root: Pair<IrSimpleFunction, TypeNode>? = null,
	finalClassViews: Set<IrSimpleFunction> = emptySet()): List<BirOverride> {
	val reached = mutableMapOf<IrSimpleFunction, LinkedHashSet<IrType>>()
	fun record(declaration: IrSimpleFunction, application: IrType) {
		reached.getOrPut(declaration) { linkedSetOf() }.add(application)
	}
	val direct = selected.groupBy({ it.declaration }, { it.owner })
	val applications = edges.map { edge ->
		val owner = edge.declaration.parent as IrClass
		direct[edge.declaration] ?: receiver?.let {
			if (it.classifierOrNull == owner.symbol) listOf(it) else correspondingSupertypeApplications(it, owner)
		}.orEmpty()
	}
	val needsLineage = edges.indices.any { edges[it].declaration !in direct && applications[it].size > 1 }
	fun emit(edge: OverrideSourceEdge, application: IrType?): BirOverride {
		val owner = root?.takeIf { it.first === edge.declaration }?.second
			?: application?.let(::birType) ?: classifierHead(edge.declaration.parent as IrClass)
		return overrideEdge(edge.declaration, owner, edge.member, edge.kind, edge.arity, application,
			if (needsLineage) ::record else null).let {
				if (edge.declaration in finalClassViews) it.copy(finalClassImplementation = true) else it
			}
	}
	// Compute unambiguous views first. A flattened edge can name an open
	// MethodDef reached in several forms; its selected occurrences are in
	// the actual override paths, not in the receiver's set of supertypes.
	val fixed = edges.mapIndexed { i, edge ->
		val types = applications[i]
		if (edge.declaration in direct) types.map { emit(edge, it) }
		else if (types.size <= 1) listOf(emit(edge, types.singleOrNull()))
		else null
	}
	val projectedMethods = fixed.filterNotNull().flatten().mapNotNull {
		it.nativeMethodKey?.takeIf { _ -> it.projectedDeclaringOwner != null }
	}.toSet()
	return edges.flatMapIndexed { i, edge ->
		fixed[i] ?: run {
			val selectedApplications = reached[edge.declaration]
			// A declared KLIB view can already carry the exact MethodDef
			// and its constructed owner. The flattened IR ancestor adds
			// no authority; do not invent another construction for it.
			if (selectedApplications.isNullOrEmpty() &&
				nativeDeclarationKey(edge.declaration, "methodKey") in projectedMethods)
				return@flatMapIndexed emptyList()
			check(!selectedApplications.isNullOrEmpty()) {
				"override of '${(edge.declaration.parent as IrClass).fqNameWhenAvailable}.${edge.member}' has no selected owner application"
			}
			selectedApplications.toList().map { emit(edge, it) }
		}
	}.distinct()
}

internal fun BirEmitter.liftedOverrideDeclarations(slot: IrSimpleFunction, receiver: IrType, receiverType: TypeNode): List<BirOverride> {
	val declarations = LinkedHashSet<IrSimpleFunction>()
	fun collect(declaration: IrSimpleFunction) {
		if (declarations.add(declaration)) declaration.overriddenSymbols.forEach { collect(it.owner) }
	}
	collect(slot)
	val root = (slot.parent as IrClass).symbol.takeIf { it == receiver.classifierOrNull }?.let { slot to receiverType }
	return emitOverrideClosure(receiver, declarations.map(::methodOverrideSource), root = root)
}

internal fun BirEmitter.overrideDeclarations(fn: IrSimpleFunction, ordinaryPropertySlots: Boolean = false): List<kotc.bir.BirOverride>? {
	val prop = fn.correspondingPropertySymbol?.owner
	val selected = constructedOverrides?.forMethod(fn).orEmpty()
	val originals = selected.map { it.declaration }.toSet()
	val selectedIds = originals.mapNotNull(::declarationIdForPhysicalAllocation).toSet()
	fun replaced(target: IrSimpleFunction): Boolean = target in originals ||
		declarationIdForPhysicalAllocation(target) in selectedIds ||
		(target.isFakeOverride && target.overriddenSymbols.any { replaced(it.owner) })
	val items = if (prop != null) {
		// An ACCESSOR: walk the PROPERTY's override closure (the setter of a `var size` overriding a `val size` has
		// NO own overriddenSymbols, but the PROPERTY overrides — so use the property chain, tagged with this accessor's
		// kind). bir2cir resolves that semantic identity against exact property metadata.
		val kind = if (fn === prop.getter) "getter" else "setter"
		val ordered = LinkedHashSet<org.jetbrains.kotlin.ir.declarations.IrProperty>()
		fun walkP(p: org.jetbrains.kotlin.ir.declarations.IrProperty) { for (ov in p.overriddenSymbols) { val o = ov.owner; if (ordered.add(o)) walkP(o) } }
		walkP(prop)
		// `arity` is the count of EMITTED parameters of this accessor — `[__self?] + contexts + regulars` ([isValueParameter],
		// the same sequence `sourceAccessor`/`sourceTopLevelAccessor` lay out) — because every consumer compares it against a
		// physical parameter count (DeclarationRename compares it against the @ClrIntrinsic arity). A plain `val`
		// override still reports 0 and a plain `var`
		// setter 1, exactly as the emitted accessors have.
		val accArity = emittedParamCount(fn)
		// A Kotlin field-only declaration has no accessor slot. FIR can include it in a
		// mixed property override chain even when another ancestor supplies the virtual getter.
		fun supported(target: IrProperty) = !ordinaryPropertySlots ||
			!target.isConst && !isClrField(target) && hasOrdinaryPropertySlot(target) &&
			!(isClrEventProperty(target) && (target.parent as? IrClass)?.kind == ClassKind.INTERFACE &&
				target.getter?.let(::isInheritedSynthetic) == true)
		val direct = ordered.filter(::supported).mapNotNull { p ->
			// A `var` overriding a `val` has a setter that overrides nothing: the base property declares no setter.
			val target = (if (kind == "getter") p.getter else p.setter)
				?.takeIf { it.parent is IrClass && (selected.isEmpty() || !replaced(it)) } ?: return@mapNotNull null
			OverrideSourceEdge(target, p.name.asString(), kind, accArity)
		}
		val selectedEdges = originals.mapNotNull { original ->
			original.correspondingPropertySymbol?.owner?.takeIf(::supported)?.let {
				OverrideSourceEdge(original, it.name.asString(), kind, accArity)
			}
		}
		emitOverrideClosure(fn.overrideReceiver(), direct + selectedEdges, selected)
	} else {
		val ordered = LinkedHashSet<IrSimpleFunction>()
		fun walk(f: IrSimpleFunction) { for (ov in f.overriddenSymbols) { val o = ov.owner; if (ordered.add(o)) walk(o) } }
		walk(fn)
		val direct = ordered.filter { it.parent is IrClass && !(selected.isNotEmpty() && replaced(it)) }
		// Follow the selected class override path through fake overrides only. A
		// closer declared member (including a Kotlin interface reimplementation)
		// owns a new override relation; the flattened ancestor list alone does not.
		val finalClassViews = mutableSetOf<IrSimpleFunction>()
		val seen = mutableSetOf<IrSimpleFunction>()
		fun classTarget(target: IrSimpleFunction) {
			if (!seen.add(target) || (target.parent as? IrClass)?.kind != ClassKind.CLASS) return
			if (isInheritedSynthetic(target)) target.overriddenSymbols.forEach { classTarget(it.owner) }
			else if (hasFinalClassImplementation(target)) finalClassViews += target
		}
		fn.overriddenSymbols.forEach { classTarget(it.owner) }
		emitOverrideClosure(fn.overrideReceiver(), (direct + originals).map(::methodOverrideSource), selected,
			finalClassViews = finalClassViews)
	}
	return items.takeIf { it.isNotEmpty() }
}

private fun BirEmitter.accessorEventRead(acc: IrSimpleFunction): BirEventGet? {
	val property = acc.correspondingPropertySymbol?.owner
	if (property != null && acc === property.getter && isClrEventProperty(property)) {
		val selected = selectedInheritedImplementation(acc)?.correspondingPropertySymbol?.owner ?: property
		val event = selectedClrEvent(selected)
		val local = if (event == null) selectedLocalEvent(selected) else null
		val declaration = event?.first ?: local ?: selected
		val owner = declaration.parent as IrClass
		val receiver = acc.parameters.first { it.kind == IrParameterKind.DispatchReceiver }
		val ownerType = correspondingSupertypeInstantiation(receiver.type, owner)?.let(::birType)
			?: ownerSpec(owner, receiver.type)
		return BirEventGet(type = ownerType, name = declaration.name.asString(), isStatic = false,
			recv = BirField.Value(BirThis()), sty = birType(acc.returnType), memberVisibility = visOf(declaration),
			nativeEvent = event?.second, eventDeclarationId = local?.let(::eventDeclarationId))
	}
	return null
}

private fun BirEmitter.accessorBodyStmts(acc: IrSimpleFunction, eventRead: BirEventGet? = accessorEventRead(acc)): List<BirStatement> {
	if (eventRead != null) return listOf(BirReturn(eventRead))
	val render = {
		withReturnPostcondition(acc) { sourceBodyStatements(acc.body) }
	}
	return if (acc.origin == IrDeclarationOrigin.DEFAULT_PROPERTY_ACCESSOR) withoutSourcePoints(render) else render()
}

/** A top-level property's static accessor declaration in Kotlin vocabulary (extension receiver -> `__self`).
 *  Used for extension properties (`val T.p`) and computed top-level properties (no backing field). */
internal fun BirEmitter.sourceTopLevelAccessor(acc: IrSimpleFunction, propName: String, isGetter: Boolean): BirFunctionDeclaration = withCallableBindings(acc) { receiver ->
	val extRecv = extensionReceiverParam(acc)
	// #6 non-null parameter PRECONDITIONS + getter return POSTCONDITION, gated on the accessor's real IR visibility.
	val bodyStmts = accessorBodyStmts(acc)
	val body = preconditionChecks(acc) + bodyStmts
	val selfParam = extRecv?.let { receiver!!.parameter(birType(it.type), mods = BirModifiers(isExtensionReceiver = true),
		attrs = sourceAttributes(it.annotations)) }
	val ps = listOfNotNull(selfParam) + sourceParameters(acc.parameters)
	val kind = if (isGetter) "get" else "set"
	val ret = if (isGetter) birType(acc.returnType) else TypeNode.Fqn("kotlin.Unit")
	val property = acc.correspondingPropertySymbol?.owner
		?: error("top-level accessor '$propName' has no corresponding property")
	val identity = declarationIdForPhysicalAllocation(acc)
	recordEditDeclaration(acc, identity)
	val explicitName = explicitClrNameValue(acc)
	val association = propertyAssociation(property)
	val parameters = typeParameterDeclarations(acc.typeParameters, includeAnnotations = true).takeIf { it.isNotEmpty() }
	val companionReceiver = companionReceiverType(acc)
	BirFunctionDeclaration(name = propName, declarationId = identity, explicitClrName = explicitName,
		collectionReceiverView = true.takeIf { collectionReceiverDeclaration(acc) != null },
		propertyName = property.name.asString(), propertyAccessor = kind, propertyAssociation = association,
		isStatic = true, isOverride = false, isVirtual = false, isAbstract = false, objectOverride = false,
		vis = visOf(acc), typeParams = parameters, companionReceiver = companionReceiver,
		companionMemberKind = kind.takeIf { companionReceiver != null }, companionSourceName = propName.takeIf { companionReceiver != null },
		params = ps, ret = ret, retCtxFnType = returnContextFunctionCount(acc), mods = functionModifiers(acc),
		body = body, attrs = sourceAttributes(acc.annotations + propertyBindingAnnotations(property)))
}

internal fun BirEmitter.sourceAccessor(acc: IrSimpleFunction, propName: String, isGetter: Boolean): BirFunctionDeclaration = withCallableBindings(acc) { receiver ->
	val savedSemanticOwner = activeSemanticOwner
	val savedSemanticDeclaration = activeSemanticOwnerDeclaration
	activeSemanticOwnerDeclaration = acc
	activeSemanticOwner = semanticOwnerName(acc)
	val kind = if (isGetter) "get" else "set"
	// A MEMBER extension property (`class C { val T.p get() }`) has BOTH a dispatch and an extension receiver -> the
	// extension receiver rides a leading `__self` param (mirrors a member extension function); body refs to it
	// resolve by declaration identity (so the extension receiver cannot be confused with the dispatch `<this>`).
	val extRecv = extensionReceiverParam(acc)
	val selfParam = extRecv?.let { receiver!!.parameter(birType(it.type), mods = BirModifiers(isExtensionReceiver = true),
		attrs = sourceAttributes(it.annotations)) }
	// [isValueParameter], not `Regular`: `context(c: Ctx) val C.p get() = c.n` carries its context parameter as an
	// ordinary slot here exactly as the top-level accessor path does, so the accessor's arity matches its call sites'.
	// The `mods.context` marker rides with it for the cross-module restore ([KotlinContextParameter]).
	val ps = (listOfNotNull(selfParam) + acc.parameters.filter { isValueParameter(it) }
		.map {
			val ctxMod = if (it.kind == IrParameterKind.Context) BirModifiers(isContext = true) else null
			// A setter's `value` slot can itself BE a context function type (`var p: context(A) () -> Unit`); its arity
			// rides here exactly as it does on an ordinary parameter, via the property fallback in [ctxFnCountFor].
			val ctxFn = ctxFnCountFor(it).takeIf { count -> count > 0 }
			localBinding(it).parameter(birType(it.type), ctxFnType = ctxFn, mods = ctxMod,
				attrs = sourceAttributes(it.annotations))
		})
	val isAbstract = acc.modality == Modality.ABSTRACT && acc.body == null
	// #6 non-null parameter PRECONDITIONS (a setter's `value` param) at entry + a getter's non-null return POSTCONDITION
	// (a setter returns Unit -> naturally out of scope). An abstract accessor declares only a slot: it has no entry at
	// which a precondition can run, and its BIR body must remain empty all the way to ilemit.
	val eventRead = if (isAbstract) null else accessorEventRead(acc)
	val bodyStmts = if (isAbstract) emptyList() else accessorBodyStmts(acc, eventRead)
	val body = if (isAbstract) emptyList() else preconditionChecks(acc) + bodyStmts
	activeSemanticOwner = savedSemanticOwner
	activeSemanticOwnerDeclaration = savedSemanticDeclaration
	val ret = if (isGetter) birType(acc.returnType) else TypeNode.Fqn("kotlin.Unit")
	// An `override val/var` whose accessor overrides a base CLASS/ENUM_CLASS accessor must REUSE that base virtual
	// slot (`override`, not a fresh NewSlot) — EXACTLY like an overriding method (see method()'s `isOverride`).
	// Otherwise a concrete subclass leaves the base's abstract accessor slot unfilled -> TypeLoadException at load
	// ("get_X ... does not have an implementation"). This mirrors method() so property accessors and methods agree.
	// Interface members bind by name/signature (ilemit's DefineMethodOverride pass) so they don't need this flag;
	// use the accessor's OWN overriddenSymbols (a setter that ADDS to a base `val` has none -> stays a NewSlot).
	// A `companion { }` property's accessors carry the property's static fact: fir2ir omits their dispatch receiver
	// exactly as it does for a companion-block function. A static member occupies no virtual slot, so it can be
	// neither virtual nor an override — the frontend cannot produce one, and the flags are pinned here so the two
	// facts cannot disagree.
	val isStatic = acc.isStaticMethodOfClass
	val isOverrideClass = !isStatic && acc.overriddenSymbols.any {
		it.owner.correspondingPropertySymbol?.owner?.let(::hasOrdinaryPropertySlot) != false &&
			(it.owner.parent as? IrClass)?.kind.let { k -> k == ClassKind.CLASS || k == ClassKind.ENUM_CLASS }
	}
	val virtual = !isStatic && (acc.modality == Modality.OPEN || acc.modality == Modality.ABSTRACT || acc.overriddenSymbols.isNotEmpty())
	val vis = visOf(acc)
	// Emit the PROPERTY's annotations (e.g. @ClrIntrinsic) onto its accessor method — the SAME unconditional
	// pass-through method()/ifaceMethod already do for plain methods (kotc does not filter/select annotations;
	// sourceAttributes doctrine). The @ClrIntrinsic is on the property (`@ClrIntrinsic("Length") val length`), so read it
	// from the corresponding property. bir2cir consumes it from the explicitly associated accessor (TryMemberIntrinsic /
	// DeclarationRename) to lower a `.length` read to clrPropGet Length. In a stdlib build the ref.dll carries the
	// binding; the rt build strips ALL metadata downstream (ilemit under `--build-stdlib=runtime`) so the rt.dll
	// never carries it. In an app build these attrs simply ride the accessor as ordinary metadata.
	val kotlinStatic = true.takeIf { isStatic && acc.correspondingPropertySymbol?.owner?.let { isKotlinStaticProperty(it) } == true }
	val property = acc.correspondingPropertySymbol?.owner
		?: error("accessor '$propName' has no corresponding property")
	val accAttrs = sourceAttributes(acc.annotations + propertyBindingAnnotations(property))
	val inheritedEvent = true.takeIf { isClrEventProperty(property) && isInheritedSynthetic(acc) }
	// An abstract class can materialize an inherited property just like an interface.
	// The accessor represents its selected override lineage, not a new declaration.
	val inheritedSlot = isAbstract && inheritedEvent != true && isInheritedSynthetic(acc)
	// The synthetic getter's body and its declaration view use one selection.
	val inheritedGetter = if (inheritedEvent != true || !isGetter) null else when {
		eventRead?.nativeEvent != null -> kotc.bir.BirInheritedEventGetter("native", eventRead.nativeEvent.addKey)
		eventRead?.eventDeclarationId != null -> kotc.bir.BirInheritedEventGetter("local", eventRead.eventDeclarationId)
		isAbstract -> kotc.bir.BirInheritedEventGetter("abstract")
		else -> error("Inherited event getter '${property.name}' has no selected event")
	}
	val identity = declarationIdForPhysicalAllocation(acc)
	recordEditDeclaration(acc, identity)
	BirFunctionDeclaration(name = propName, declarationId = identity, explicitClrName = explicitClrNameValue(acc),
		propertyName = property.name.asString(), propertyAccessor = kind, propertyAssociation = propertyAssociation(property),
		isStatic = isStatic, kotlinStatic = kotlinStatic, isOverride = isOverrideClass, isVirtual = virtual, isAbstract = isAbstract,
		objectOverride = false, vis = vis,
		typeParams = typeParameterDeclarations(acc.typeParameters, includeAnnotations = true).takeIf { it.isNotEmpty() },
		params = ps, ret = ret, retCtxFnType = returnContextFunctionCount(acc), mods = functionModifiers(acc), body = body,
		inheritedEventGetter = inheritedGetter, fakeOverride = true.takeIf { inheritedSlot || inheritedEvent == true },
		attrs = accAttrs, overrides = overrideDeclarations(acc, ordinaryPropertySlots = true))
}

/** A user `annotation class Ann(val v: Int, …)` retains its Kotlin constructor, property/accessor identities and
 *  backing fields, plus the pure-Kotlin `"annotation":true` flag. "This is an annotation" is a Kotlin-language fact; "annotations extend
 *  System.Attribute on the CLR" is the Kotlin<->CLR relation, so kotc emits ONLY the flag (base:null) and
 *  bir2cir DERIVES `base = System.Attribute` from it (annotation-base-lowering-to-bir2cir, USER 2026-07-02).
 *  kotc names NO CLR base type here. */
internal fun BirEmitter.sourceAnnotationDefinition(klass: IrClass): BirClassDefinition {
	rejectClrEnumOnNonEnum(klass)
	val primary = klass.declarations.filterIsInstance<IrConstructor>().singleOrNull { it.isPrimary }
	val sourceProperties = klass.declarations.filterIsInstance<IrProperty>()
	val accessors = sourceProperties.filter { it.getter != null && !isClrField(it) }
	val methods = accessors.map { sourceAccessor(it.getter!!, it.name.asString(), true) }
	val properties = accessors.map { property -> sourcePropertyDeclaration(property, false) }
	val fields = sourceInstanceStorageFields(klass)
	// An expect annotation without a source constructor uses the synthesized empty constructor;
	// only an actual IR constructor owns a declaration identity.
	val ctor = primary?.let { sourceConstructor(klass, it) }
		?: BirConstructor(emptyList(), emptyList(), emptyList(), thisArgs = BirField.Null, vis = "public")
	val visibility = sourceVisOf(klass).takeUnless { it == "public" }
	val interfaces = klass.superTypes.filter { (it.classifierOrNull?.owner as? IrClass)?.kind == ClassKind.INTERFACE }
		.map { birType(it) }
	return BirClassDefinition(typeName(klass), null, interfaces, fields, listOf(ctor), methods,
		definitionKey = classDefinitions[klass],
		semanticOwner = semanticTypeOwner(klass), mods = classModifiers(annotation = true), vis = visibility,
		isAbstract = false, properties = properties, attrs = sourceAttributes(klass.annotations))
}

internal fun IrConstructorCall.isClrAttributeNamedArgument(): Boolean =
	type.classFqName?.asString() == "kotlin.clr.ClrAttributeNamedArgument"

// Compiler binding and visibility directives govern the accessor MethodDef even when written on the
// Kotlin property. Ordinary property annotations belong to the property, never to its getter or setter.
internal fun propertyBindingAnnotations(property: IrProperty): List<IrConstructorCall> = property.annotations.filter {
	val name = it.type.classFqName?.asString()
	name == "kotlin.PublishedApi" || name?.startsWith("kotlin.clr.") == true
}

internal fun IrConstructorCall.isSourceOnlyAnnotation(): Boolean {
	val ac = symbol.owner.parent as? IrClass ?: return false
	if (ac.fqNameWhenAvailable?.asString()?.startsWith("kotlin.clr.") == true) return false
	return ac.annotations.any { meta ->
		meta.type.classFqName?.asString() == "kotlin.annotation.Retention" &&
			(meta.arguments.singleOrNull() as? IrGetEnumValue)?.symbol?.owner?.name?.asString() == "SOURCE"
	}
}

/** The `attrs` JSON for a declaration: each annotation -> a .NET custom attribute application. The `attr` type is a
 *  structured `{t:fqn}` identity node (#48), projected from the selected classifier just as in a signature.
 *  bir2cir derives a local annotation's `: System.Attribute` base from the `"annotation":true` flag on the class def. An imported .NET
 *  attribute (a dll2klib-projected annotation class) is named by its real .NET FQN and flagged `"attrClr":true` (a
 *  frontend origin fact carried by KLIB, via clrName); bir2cir consumes that flag into the
 *  `attrExternal` bit so ilemit binds the existing .NET constructor (#54/#48). kotc emits no `clr:` marker.
 *
 *  kotc preserves every emitted annotation application and the compiler's binding directives.
 *  SOURCE retention is a Kotlin fact: the application does not cross the source compilation boundary.
 *  The ref.dll consumer (bir2cir) is the CLR layer that decides what to do with each attribute. (The old keep-list —
 *  drop `kotlin.*` except @ClrIntrinsic — was a kotc-side SELECT and is removed: a
 *  metadata-selection policy must NOT live in kotc.) If emitting some Kotlin-internal annotation type breaks
 *  downstream (its `: System.Attribute` type or an arg type being unresolvable at ilemit), that is a bir2cir/ilemit
 *  concern, NOT a reason to re-introduce a kotc filter. */
internal fun BirEmitter.sourceAttributes(anns: List<IrConstructorCall>): List<BirAttribute> {
	// kotc emits ONE BIR for every build: annotations ride EVERY build's BIR verbatim (ref/app/rt identical here).
	// Runtime metadata filtering is downstream in bir2cir (RoundtripMetadata.CompleteMetadata) and is SELECTIVE — it drops
	// the compile-time-only carriers (`DotKt.Runtime.CompilerServices.*` round-trip attrs / `kotlin.clr.*` @Clr binding
	// / NRT) but KEEPS the user's own annotations (kotlin.Deprecated / SinceKotlin / …) on the shipping rt.dll (#47).
	return anns.mapNotNull { ann ->
		val ac = ann.symbol.owner.parent as? IrClass ?: return@mapNotNull null
		if (ac.kind != ClassKind.ANNOTATION_CLASS) return@mapNotNull null
		if (ann.isSourceOnlyAnnotation()) return@mapNotNull null
		val clr = clrName(ac)
		val attrClr = true.takeIf { clr != null }
		fun namedRole(parameter: IrValueParameter): Pair<String, String>? {
			val markers = parameter.annotations.filter { it.isClrAttributeNamedArgument() }
			if (markers.isEmpty()) return null
			if (markers.size != 1) {
				invariantBroken(parameter,
					"a projected CLR attribute named argument carries multiple role markers")
				return null
			}
			val marker = markers.single()
			val values = regularArgs(marker).map { (it as? IrConst)?.value as? String }
			if (values.size != 2 || values.any { it == null }) {
				invariantBroken(parameter, "a projected CLR attribute named argument has a malformed role marker")
				return null
			}
			return values[0]!! to values[1]!!
		}
		val types = mutableListOf<TypeNode>()
		val args = mutableListOf<BirExpression>()
		val named = mutableListOf<BirAttributeNamedArgument>()
		for ((index, parameter) in ann.symbol.owner.parameters.withIndex()) {
			if (!isValueParameter(parameter)) continue
			val supplied = ann.arguments.getOrNull(index)
			val role = namedRole(parameter)
			if (role != null) {
				if (supplied != null) named += BirAttributeNamedArgument(role.first, role.second, birType(parameter.type), expr(supplied))
				continue
			}
			val value = supplied ?: parameter.defaultValue?.expression
			args += when {
				value is org.jetbrains.kotlin.ir.expressions.IrErrorExpression -> BirDefaultArgument()
				value != null -> expr(value)
				else -> omittedVararg(ann, parameter, null) ?: BirDefaultArgument()
			}
			types += birType(parameter.type)
		}
		BirAttribute(attr = birType(ac.defaultType), attrClr = attrClr,
			argTypes = types, args = args,
			namedArgs = named.takeIf { it.isNotEmpty() }?.toList(),
			constructorDeclarationId = declarationIdForPhysicalAllocation(ann.symbol.owner),
			constructorNativeKey = nativeConstructorKey(ann.symbol.owner))
	}
}

internal data class LiftedClassFrame(
	val parameters: Set<IrTypeParameter>, val staticOwner: String?, val ownerCount: Int,
)

// A field, accessor or member reference can mention an anonymous classifier before
// the object expression itself. Discover its declaration frame once, independently
// of construction, and render the arguments in each use site's own context.
internal fun BirEmitter.liftedTypeParameters(klass: IrClass): Set<IrTypeParameter> {
	liftedClassFrames[klass]?.let { return it.parameters }
	if (!klass.isAnonymousObject) return emptySet()
	return declaredLiftedFrame(klass, capturedVarsForObject(klass)).parameters
}

private fun lexicalClassOwner(klass: IrClass): IrClass? {
	var parent: Any? = klass.parent
	while (parent is IrDeclaration) {
		if (parent is IrClass) return parent
		parent = parent.parent
	}
	return null
}

private fun BirEmitter.declaredLiftedFrame(klass: IrClass, captures: List<IrValueDeclaration>) =
	liftedClassFrames.getOrPut(klass) {
		// Only declaration discovery populates the cache. Recursive operand scans
		// below are dependency queries and must not publish a partial child frame.
		lexicalClassOwner(klass)?.let(::liftedTypeParameters)
		withDefaultTypeFrame(DefaultTypeFrame()) { liftedClassFrame(klass, captures, ::bodyTypeOperands) }
	}

internal fun BirEmitter.liftedClassFrame(
	klass: IrClass, captures: List<IrValueDeclaration>, operands: (IrFunction) -> List<IrType>,
): LiftedClassFrame {
	// The class and every enclosing lift need the same lexical parameters.
	// Inspect declaration types and executable operands, never a selected callee's
	// own signature (its type variables belong to the callee).
	val ownTps = innerEnclosingTypeParams(klass) + klass.typeParameters
	val ownParameterSet = ownTps.toSet()
	val capturedTpParams = LinkedHashSet<org.jetbrains.kotlin.ir.declarations.IrTypeParameter>()
	// A lifted implementation type retains its lexical class owner as a Kotlin semantic fact. Record the complete
	// owner-generic correspondence even when this particular body does not otherwise mention every owner parameter:
	// bir2cir may choose CLR nesting, where a call moved back onto that owner still needs a valid constructed owner.
	// The parameters remain after the implementation type's own parameters in BIR; outerTypeParamOffset below tells
	// bir2cir where the semantic owner segment begins, without kotc choosing CLR generic-slot order.
	val staticSemanticOwner = staticSemanticTypeOwner(klass)
	val lexicalOwner = lexicalClassOwner(klass)
	val staticOwnerTps = if (staticSemanticOwner != null && lexicalOwner != null)
		(innerEnclosingTypeParams(lexicalOwner) + lexicalOwner.typeParameters +
			liftedClassFrames[lexicalOwner]?.parameters.orEmpty()).toSet()
	else emptySet()
	val liftedOwnerTps = if (staticSemanticOwner == null) lexicalOwner?.let { owner ->
		(innerEnclosingTypeParams(owner) + owner.typeParameters + liftedClassFrames[owner]?.parameters.orEmpty()).distinct()
	}.orEmpty() else emptyList()
	run {
		capturedTpParams.addAll(liftedOwnerTps)
		fun scan(t: IrType, excluded: Set<org.jetbrains.kotlin.ir.declarations.IrTypeParameter>) {
			val cls = t.classifierOrNull
			if (cls is org.jetbrains.kotlin.ir.symbols.IrTypeParameterSymbol) {
				// Capture a param that is (a) NOT inline-substituted, OR (b) substituted to an unresolved ENCLOSING
				// type var. Case (b) is the object literal produced by INLINING a generic fn: `Sequence<T>{...}`
				// inlined into `asSequence<T>` maps the callee's `T` to the CALLER's method-scoped `tv` in
				// typeArgSubst, which cannot resolve once the anon is flattened to a standalone generic class
				// (ilemit falls the unresolvable `!!method` to `object` -> `IEnumerable<object>` vs the real
				// value-type `Iterator<int>` -> EntryPointNotFound). So a `tv`-valued subst still needs the param
				// declared on THIS class + instantiated at the `new` site; a subst to a CONCRETE type resolves fine.
				val subst = typeArgSubst[cls.owner]
				if ((subst == null || containsTv(subst)) && cls.owner !in staticOwnerTps &&
					cls.owner !in excluded)
					capturedTpParams.add(cls.owner)
				return
			}
			(t as? IrSimpleType)?.arguments?.forEach { (it as? IrTypeProjection)?.type?.let { at -> scan(at, excluded) } }
		}
		// Supertypes, own type-param bounds, and captured-var field types can only reference ENCLOSING params.
		klass.superTypes.forEach { scan(it, ownParameterSet) }
		klass.typeParameters.forEach { tp -> tp.superTypes.forEach { scan(it, ownParameterSet) } }
		captures.forEach { scan(it.type, ownParameterSet) }
		fun scanDeclaration(d: IrDeclaration, excluded: Set<org.jetbrains.kotlin.ir.declarations.IrTypeParameter>) {
			when (d) {
				// A member/ctor may ALSO reference an enclosing param in its signature or a reified body operand (`is R`);
				// exclude that member's OWN type params (a generic method's `<U>` is not a class capture).
				is IrSimpleFunction -> {
					val excl = excluded + d.typeParameters
					d.parameters.forEach { scan(it.type, excl) }
					scan(d.returnType, excl)
					operands(d).forEach { scan(it, excl) }
				}
				is IrConstructor -> {
					d.parameters.forEach { scan(it.type, excluded) }
					operands(d).forEach { scan(it, excluded) }
				}
				is IrProperty -> {
					d.backingField?.let { scan(it.type, excluded) }
					d.getter?.let { scan(it.returnType, excluded) }
				}
				is IrClass -> if (d.isInner) {
					val innerExcluded = excluded + d.typeParameters
					d.superTypes.forEach { scan(it, innerExcluded) }
					d.typeParameters.forEach { tp -> tp.superTypes.forEach { scan(it, innerExcluded) } }
					d.declarations.forEach { scanDeclaration(it, innerExcluded) }
				}
				else -> {}
			}
		}
		klass.declarations.forEach { scanDeclaration(it, ownParameterSet) }
		// A captured param's own BOUND can name a FURTHER enclosing param (`<T, U> where T : Box<U>`): this class
		// re-declares the bound along with the param, so it must re-declare that one too or the constraint references a
		// variable the flattened class does not have. Close the set (worklist — a bound can pull in a param whose own
		// bound pulls in another; `capturedTpParams` is a set, so a cyclic bound terminates).
		val pending = ArrayDeque(capturedTpParams)
		while (pending.isNotEmpty()) {
			val before = capturedTpParams.size
			pending.removeFirst().superTypes.forEach { scan(it, ownParameterSet) }
			if (capturedTpParams.size != before) pending.addAll(capturedTpParams.drop(before))
		}
	}
	return LiftedClassFrame(capturedTpParams, staticSemanticOwner, liftedOwnerTps.size)
}

internal fun BirEmitter.sourceClassDefinition(klass: IrClass, captures: List<Pair<IrValueDeclaration, String>> = emptyList(), isObject: Boolean = false, captureEnclosingGenerics: Boolean = false, generated: Boolean = false): BirClassDefinition {
	rejectClrEnumOnNonEnum(klass)
	val baseType = klass.superTypes
		.firstOrNull { val k = it.classifierOrNull?.owner as? IrClass; k != null && k.kind == ClassKind.CLASS && k.fqNameWhenAvailable?.asString() != "kotlin.Any" }
	val base = baseType?.classifierOrNull?.owner as? IrClass
	val ownTps = innerEnclosingTypeParams(klass) + klass.typeParameters
	val frame = if (captureEnclosingGenerics) declaredLiftedFrame(klass, captures.map { it.first }) else null
	val capturedTpParams = frame?.parameters.orEmpty()
	val staticSemanticOwner = frame?.staticOwner
	// Install the enclosing→own-generic-space remap for the captured params BEFORE any member is rendered.
	val savedCaptureSubst = HashMap<org.jetbrains.kotlin.ir.declarations.IrTypeParameter, TypeNode?>()
	capturedTpParams.forEachIndexed { i, tp ->
		savedCaptureSubst[tp] = typeArgSubst[tp]
		typeArgSubst[tp] = TypeNode.Tv("type", ownTps.size + i)
	}
	// A capture read names the selected field in this class's own completed type
	// frame. The enclosing frame still supplies the capture values at construction.
	val savedClassCaptures = if (captureEnclosingGenerics && captures.isNotEmpty()) {
		val self = ownerSpec(klass, klass.defaultType)
		captures.associate { (declaration, name) ->
			val prior = captureSubst.put(declaration, SelectedValueBinding.CaptureOrReceiver(BirFieldGet(self, BirThis(), name,
				sourceFieldId = captureStorageId(klass, declaration))))
			declaration to prior
		}
	} else emptyMap()
	// File-level discovery cannot see member declarations of a lifted local/object class. Register this owner's
	// complete generic frame first, then emit its inner declarations before any body can construct them.
	if (captureEnclosingGenerics)
		for (inner in innerClasses(klass)) liftedTypes.add(sourceInnerClassDefinition(inner))
	// A companion reaches BIR as its own representation-neutral semantic type. Its declaration visibility belongs
	// to that type; each member retains its own Kotlin visibility. The CLR nested TypeDef therefore gates the whole
	// companion without incorrectly turning a source-public member into a Family member of the carrier itself.
	// #187: a class DIRECTLY implementing a .NET interface event must `override val E by clrEvent()` (else invalid type).
	checkUnimplementedClrEvents(klass)
	// `override val E by clrEvent()` synthesis (§4.2): the field-like event impl (backing directive + add_/remove_/raise_).
	val (clrEventBackings, clrEventMethods) = sourceClrEvents(klass)
	// `class A : B by c` over a CLR event synthesizes forwarding add_/remove_ accessors (no backing field, no raise).
	val (clrEventForwarders, clrEventForwardMethods) = sourceClrEventForwarders(klass)
	val instStorageFields = sourceInstanceStorageFields(klass)
	val staticPropFields = sourceStaticPropertyFields(klass)
	// A capturing object literal carries its captured outer values as extra instance fields.
	val capFields = captures.mapIndexed { slot, (decl, fname) ->
		BirFieldDeclaration(fname, captureFieldType(decl), vis = "private", outer = true.takeIf { isExactOuterDeclaration(decl) },
			sourceFieldId = captureStorageId(klass, decl),
			executableFieldId = storageDeclarationId(klass, "capture:${typeName(klass)}:$slot"))
	}
	// `object` singleton: a static `INSTANCE` field initialized to `new Foo()` (run in the .cctor) — same shape
	// as an enum entry. `IrGetObjectValue` loads it; member access then routes as normal instance access.
	val instanceField = if (isObject && !klass.isCompanion) {
		val constructor = requireNotNull(klass.primaryConstructor) { "object ${typeName(klass)} has no primary constructor" }
		val constructorId = requireNotNull(declarationIdForPhysicalAllocation(constructor)) {
			"object ${typeName(klass)} has no primary constructor identity"
		}
		listOf(BirFieldDeclaration("INSTANCE", TypeNode.Fqn(typeName(klass)), isStatic = true,
			declarationId = storageDeclarationId(klass, "object-instance"),
			sourceFieldId = objectStorageId(klass), objectSingleton = true,
			init = BirField.Value(BirNew(TypeNode.Fqn(typeName(klass)), emptyList(), argTypes = emptyList(),
				constructorDeclarationId = constructorId))))
	} else emptyList()
	val fields = instStorageFields + staticPropFields + capFields + instanceField
	val ctors = klass.declarations.filterIsInstance<IrConstructor>().map { sourceConstructor(klass, it, captures) }
	// `companion { fun f() }` is a static member of THIS type; every other member is an instance one. The partition
	// is the frontend's static fact ([isKotlinStaticFunction]), not a shape guess.
	val instMethods = klass.declarations.filterIsInstance<IrSimpleFunction>()
		// Include `abstract fun`s (body == null): they emit as CLR abstract methods so subclass overrides bind
		// and a base-typed call (`shape.area()`) resolves to the slot.
		// Abstract inherited obligations retain the frontend's selected signature too. A fake override can combine
		// a wide class declaration with a narrower interface result; dropping it loses the Kotlin contract.
		.filter { it.correspondingPropertySymbol == null && (!it.isFakeOverride || it.modality == Modality.ABSTRACT) &&
			(it.body != null || it.modality == Modality.ABSTRACT || it.isExternal || hasCompilerSuppliedOverrideBody(it)) }
		// The method twin of `inheritedStatic` below: a static of a BASE type has nothing to emit here.
		.filter { !isInheritedStaticFunction(it) }
		.map { sourceMethod(it, static = isKotlinStaticFunction(it)) }
	// User custom and frontend-generated delegated accessors become explicit accessor declarations.
	// A property optimizes to a plain field; but one implementing a Kotlin interface property must emit an accessor
	// METHOD to bind the interface slot (property-accessor analog of the method-side overridesIface fix; e.g.
	// ComparableRange.start over ClosedRange.start). See design-clr-property-model.md. This is ALSO the sole producer
	// of accessors that OVERRIDE a .NET base-CLASS virtual property (`override val Message` over System.Exception):
	// sourceAccessor emits the source property identity/role plus the `overrides` marker; bir2cir derives the
	// `clrOverride` field from that marker (kotc emits no clrOverride — A2 / #73 M4.3).
	fun ovIface(a: IrSimpleFunction) = a.overriddenSymbols.any { (it.owner.parent as? IrClass)?.kind == ClassKind.INTERFACE }
	// A FAKE-OVERRIDE property whose implementation is INHERITED FROM A BASE CLASS (`name` in `Sq : Shape("sq")`)
	// or from a CLR default interface property has accessors with NO body. Emitting such an accessor creates a new,
	// empty override (returning the CLR default value) and shadows the inherited implementation. An ABSTRACT
	// fake-override resolved only to an INTERFACE member (AbstractMutableList.size over MutableList.size) is KEPT:
	// the CLR requires the (abstract) class to re-declare the unimplemented interface slot.
	fun implementationInherited(a: IrSimpleFunction?): Boolean {
		val resolved = a?.let(::selectedInheritedImplementation) ?: return false
		return (resolved.parent as? IrClass)?.kind == ClassKind.CLASS || resolved.modality != Modality.ABSTRACT
	}
	fun dropFake(a: IrSimpleFunction?): Boolean {
		if (a?.let(::isInheritedSynthetic) != true || !implementationInherited(a)) return false
		return !ownsInheritedOrdinaryGetter(a)
	}
	fun inheritedStatic(p: IrProperty) = isInheritedStaticProperty(p)
	// A native event needs a getter only when its override closure also contains an ordinary property slot.
	fun emitsGet(p: IrProperty) = p.getter != null && !p.isConst && !isClrField(p) && !dropFake(p.getter) && hasOrdinaryPropertySlot(p) && !inheritedStatic(p)
	fun emitsSet(p: IrProperty) = p.setter != null && !p.isConst && !isClrField(p) && !dropFake(p.setter) && !isClrEventProperty(p) && !inheritedStatic(p)
	val inheritedDefaultAccessors = klass.declarations.filterIsInstance<IrProperty>().flatMap { p ->
		listOfNotNull(
			sourceInheritedDefaultAccessor(p, p.getter, "get"),
			sourceInheritedDefaultAccessor(p, p.setter, "set"))
	}
	val inheritedDefaultMethods = klass.declarations.filterIsInstance<IrSimpleFunction>()
		.mapNotNull(::sourceInheritedDefaultMethod)
	val userAccessors = klass.declarations.filterIsInstance<IrProperty>().flatMap { p ->
		listOfNotNull(
			p.getter?.takeIf { emitsGet(p) }?.let { sourceAccessor(it, p.name.asString(), true) },
			p.setter?.takeIf { emitsSet(p) }?.let { sourceAccessor(it, p.name.asString(), false) })
	}
	// Real CLR properties: a `properties` entry per accessor-bearing property -> ilemit DefineProperty's it over
	// the associated accessor methods, so a C#/reflection consumer sees a property. (Full "every property -> CLR property +
	// @ClrField opt-out" is the next phase; field-backed props keep their backing field for now.)
	val propsList = klass.declarations.filterIsInstance<IrProperty>().filter { emitsGet(it) }.map { p ->
		sourcePropertyDeclaration(p, emitsSet(p), kotlinStatic = true.takeIf { isKotlinStaticProperty(p) },
			overrides = overrideDeclarations(p.getter!!, ordinaryPropertySlots = true))
	}
	val methods = instMethods + userAccessors + clrEventMethods + clrEventForwardMethods
	// A .NET base class (`: System.Exception(...)`, incl. a generic `: Collection<Int>()`) -> a `clr:`/`clrg:`
	// type spec (via birType) that ilemit resolves by reflection; a Kotlin-user base emits its bare FQN identity
	// carrying its ACTUAL constructed type arguments.
	val sourceBase = base?.let {
		// A projected .NET base carries its full constructed identity (birType). A Kotlin-user/stdlib base emits its
		// IDENTITY via `ownerSpec` — the base supertype's OWN resolved type arguments: the subclass's type params as
		// `tv` when the base is over them (`ArrayList<E> : AbstractList<E>` -> `AbstractList<tv E>`), the enclosing
		// args for an inner-class base, AND CONCRETE types when the subclass supplies them (a non-generic `object Key :
		// AbstractCoroutineContextKey<ContinuationInterceptor, CoroutineDispatcher>` -> the base carries both concrete
		// args). ilemit constructs the generic base via `MakeGenericType` — a positional-params-only emission would
		// SILENTLY DROP concrete base args (an external generic stdlib base then failed to resolve by bare name).
		// BaseName stays the bare FQN (SlotName reads `.name`) so the base-chain walk still keys by bare name.
		// (bir2cir substitutes stdlib bases.)
		if (isExternalNetType(it)) birType(baseType!!)
		else ownerSpec(it, baseType)
	}
	// Stdlib interface supertypes (Iterator, Iterable, Read(Write)Property) -> the REAL generic identity;
	// a user generic interface `Container<Int>` -> the constructed spec `Container[int]` (ownerSpec).
	val ifaces = sourceInterfaceSuperTypes(klass)
	// Anonymous objects are synthetic implementation types and remain public. Lifted companions also use anonNames
	// for their physical name, but their source visibility is authoritative: widening a private companion here makes
	// its carrier an ordinary public CLR/KLIB type on re-import.
	val vis = if (anonNames.containsKey(klass) && !klass.isCompanion) "public" else sourceVisOf(klass)
	val isAbstract = klass.modality == Modality.ABSTRACT || klass.modality == Modality.SEALED
	// Preserve Kotlin ownership only. bir2cir decides how this semantic child is represented in CLR metadata.
	val semanticOwner = semanticTypeOwner(klass)
	val outerTypeParamCount = frame?.ownerCount ?: innerEnclosingTypeParams(klass).size
	// Round-trip: a Kotlin `sealed` class lowers to a CLR abstract class (loses the sealed modality) — carry the fact
	// so a re-consuming Kotlin module restores `sealed`. `value` (inline class) is
	// likewise carried as a mod — the 2.4.0 frontend no longer surfaces its `@JvmInline` annotation, so this modifier
	// is bir2cir's sole value-class signal for the erase-to-underlying lowering (see classModifiers).
	val mods = classModifiers(
		open = klass.modality == Modality.OPEN,
		sealed = klass.modality == Modality.SEALED,
		value = klass.isValue,
		data = klass.isData,
		objectSingleton = isObject && !klass.isCompanion,
		inner = klass.isInner
	)
	// typeParams = the anon/class's own params PLUS the captured enclosing params (scanned + installed at the top).
	// The captured ones go through the SAME renderer as the class's own, so they keep their BOUNDS: emitting them as
	// bare names dropped every constraint, and a member that needs one (`v.get()` on a `T : Box<U>` capture) then has no
	// constraint to dispatch through — a silently wrong signature, not a diagnostic. Their bounds render through the
	// typeArgSubst installed above, so a bound naming another captured param resolves in THIS class's space.
	val typeParameters = typeParameterDeclarations(innerEnclosingTypeParams(klass)) +
		typeParameterDeclarations(klass.typeParameters, includeAnnotations = !generated) +
		typeParameterDeclarations(capturedTpParams.toList())
	// #68: a compiler-generated synthetic (a lifted anon-object / local class) carries `generated:true` — a STRUCTURAL
	// fact (no `<>` CLR-unspeakability marker; that is ilemit's concern). ilemit reads it to stamp [CompilerGenerated].
	// #275: preserve the KOTLIN companion association independently of its CLR representation.
	// bir2cir owns turning this semantic fact into the physical round-trip metadata carrier. In particular, no consumer
	// may infer either the association or the source name from the `<Name>CompanionObject` CLR spelling.
	val kotlinCompanion = when {
		klass.isCompanion -> {
			val outer = (klass.parent as? IrClass)
				?: error("companion '${klass.name}' has no Kotlin class owner")
			sourceKotlinCompanion(outer, klass)
		}
		else -> null
	}
	// `clrEvents` (§4.2): per-event backing directives for the `by clrEvent()` synthesis — bir2cir's ClrEventImplBinding
	// turns each into a real `<E>$delegate : D` field + a type-level `clrEventDecl` (the `.event` metadata record).
	val result = BirClassDefinition(typeName(klass), sourceBase, ifaces, fields, ctors, methods,
		definitionKey = classDefinitions[klass],
		localClassifierName = if (captureEnclosingGenerics) (if (klass.name.isSpecial) "" else klass.name.asString()) else null,
		isAbstract = isAbstract, vis = vis, semanticOwner = semanticOwner, staticSemanticOwner = staticSemanticOwner,
		outerTypeParamCount = outerTypeParamCount.takeIf { it != 0 },
		outerTypeParamOffset = ownTps.size.takeIf { outerTypeParamCount != 0 && captureEnclosingGenerics },
		mods = mods, typeParams = typeParameters.takeIf { it.isNotEmpty() }, generated = true.takeIf { generated },
		kotlinCompanion = kotlinCompanion, properties = propsList,
		inheritedDefaultAccessors = inheritedDefaultAccessors.takeIf { it.isNotEmpty() },
		inheritedDefaultMethods = inheritedDefaultMethods.takeIf { it.isNotEmpty() },
		inheritedClassMethods = sourceInheritedClassMethods(klass).takeIf { it.isNotEmpty() },
		iteratorImplementation = sourceIteratorImplementation(klass),
		clrEvents = clrEventBackings.takeIf { it.isNotEmpty() }, clrEventForwarders = clrEventForwarders.takeIf { it.isNotEmpty() },
		attrs = sourceAttributes(klass.annotations.filterNot { it.isClrClassAnnotation() }), pos = sourcePosition(klass),
		clrClassAbi = true.takeIf { klass.declaresClrClassAbi() })
	// Restore the captured-param remap installed at the top.
	savedCaptureSubst.forEach { (tp, prev) -> if (prev != null) typeArgSubst[tp] = prev else typeArgSubst.remove(tp) }
	savedClassCaptures.forEach { (declaration, prior) ->
		if (prior != null) captureSubst[declaration] = prior else captureSubst.remove(declaration)
	}
	return result
}

private data class DelegationSite(
	val statement: org.jetbrains.kotlin.ir.IrStatement,
	val call: IrFunctionAccessExpression,
	val temporaries: List<IrVariable>,
)

private inline fun org.jetbrains.kotlin.ir.IrStatement.constructorSite(
	accept: (IrFunctionAccessExpression) -> Boolean,
): DelegationSite? {
	val reorder = (this as? IrBlock)?.takeIf { it.origin == IrStatementOrigin.ARGUMENTS_REORDERING_FOR_CALL }
	val call = (reorder?.statements?.lastOrNull() ?: this) as? IrFunctionAccessExpression ?: return null
	if (!accept(call)) return null
	val temporaries = reorder?.statements?.dropLast(1).orEmpty().map {
		(it as? IrVariable)?.takeIf { v -> !v.isVar && v.initializer != null } ?: return null
	}
	return DelegationSite(this, call, temporaries)
}

private fun org.jetbrains.kotlin.ir.IrStatement.enumEntrySite() = constructorSite { it is IrEnumConstructorCall }

private fun IrBlockBody.delegationSite(allowEnumCall: Boolean = false): DelegationSite? =
	statements.firstNotNullOfOrNull { it.constructorSite { call ->
		call is IrDelegatingConstructorCall || allowEnumCall && call is IrEnumConstructorCall
	} }

// The prefix evaluates in source order; the selected call reads its values in parameter order.
// Keep those evaluations inside the same plan as default arguments and the enclosing receiver.
private fun <T> BirEmitter.withDelegationPlan(site: DelegationSite, emit: () -> T): Pair<CallPlan, T> =
	withCallPlan(site.call) {
		if (site.temporaries.isEmpty()) return@withCallPlan emit()
		val saved = site.temporaries.associateWith { valSubst[it] }
		try {
			val plan = callPlan(site.call)
			for (temp in site.temporaries) {
				val init = temp.initializer!!
				val location = markerAddress(init)
				val rendered = location ?: expr(init)
				valSubst[temp] = if (location != null)
					plan.bind("arg", "address", isStableLocation(init), birType(temp.type), "delegating constructor argument", rendered)
				else plan.bind("arg", "value", isStableValue(init), birType(temp.type), "delegating constructor argument", rendered)
			}
			emit()
		} finally {
			saved.forEach { (temp, old) -> if (old != null) valSubst[temp] = old else valSubst.remove(temp) }
		}
	}

private fun BirEmitter.emittedConstructorDeclarationId(ctor: IrConstructor): String? =
	declarationIdForPhysicalAllocation(ctor).also { editOrigins?.recordConstructor(ctor, it) }

internal fun BirEmitter.sourceConstructor(klass: IrClass, ctor: IrConstructor, captures: List<Pair<IrValueDeclaration, String>> = emptyList()): BirConstructor = withLocalBindingFrame {
	val savedSemanticOwner = activeSemanticOwner
	val savedSemanticDeclaration = activeSemanticOwnerDeclaration
	activeSemanticOwnerDeclaration = klass
	activeSemanticOwner = typeName(klass)
	// Captured outer values arrive as leading ctor params and are stored into the capture fields first
	// (the instance initializers below read them, e.g. `var cur = from` -> `this.__outer.from`).
	val captureBindings = captures.map { (declaration, field) -> Triple(declaration, field, BirLocalSlot(field)) }
	val capParams = captureBindings.map { (decl, _, binding) ->
		binding.parameter(captureFieldType(decl), outer = true.takeIf { isExactOuterDeclaration(decl) })
	}
	val capAssigns = captureBindings.map { (decl, fname, binding) ->
		val outer = true.takeIf { isExactOuterDeclaration(decl) }
		BirSetField(ownerSpec(klass, klass.defaultType), BirThis(), fname, binding.read(outer = outer), outer = outer,
			sourceFieldId = captureStorageId(klass, decl))
	}
	// `ctor` as the owner so its defaulted params carry `@KotlinDefault` (the cross-module splice source), exactly as a
	// carrying function's do — a re-consumed constructor's non-constant default has no other carrier. NOT for a lifted
	// LOCAL/anonymous class: its `capParams` are extra leading args the stamped index does not count (only an inner
	// class's single `__outer` lines up, via `extOffset`), and its default expression reads those captures as
	// `this.<field>` — an unbindable carrier. A local class has no cross-module call site to carry anything for.
	val carrierOwner = ctor.takeIf { captures.isEmpty() || klass.isInner }
	val params = capParams + sourceParameters(ctor.parameters, carrierOwner)
	val body = ctor.body as? IrBlockBody
	val site = body?.delegationSite()
	val delegating = site?.call
	val delegateClass = delegating?.symbol?.owner?.parent as? IrClass
	// `constructor(...) : this(...)` delegates to a sibling ctor; `: super(...)` / implicit -> base.
	val isThisDelegate = delegating != null && delegateClass == klass
	// A delegation is an ordinary omitting call site (`: this(3)` on `class D(val a: Int, val b: Int = a * 2)`), so its
	// args run through the SAME default-filling pass every other call shape uses — dropping the omitted slot instead
	// would slide every later arg into the wrong parameter.
	//   The delegation is emitted BEFORE the ctor body, where the capture FIELDS are not yet stored (capAssigns above
	// run as the body's first statements): while emitting its args, every captured value must read the leading capture
	// PARAM instead of `this.<field>` — the enclosing instance of an inner class included, whose class-body binding is
	// the `__outer` FIELD. A lifted local class's captures are also leading params of the TARGET sibling ctor, so a
	// `: this(...)` passes them along (an inner class's enclosing instance is the delegation's dispatch-receiver arg
	// instead, prepended by `delegatedCtorArgs`).
	val savedCapSubst = java.util.IdentityHashMap<IrValueDeclaration, SelectedValueBinding?>()
	captureBindings.forEach { (d, _, binding) ->
		savedCapSubst[d] = captureSubst[d]
		captureSubst[d] = SelectedValueBinding.CapturedLocal(binding, outer = true.takeIf { isExactOuterDeclaration(d) })
	}
	if (klass.isInner) {
		val outerThis = (klass.parent as? IrClass)?.thisReceiver
		captures.firstOrNull { (declaration, _) -> declaration === outerThis }?.let { (declaration, _) ->
			// Every farther enclosing receiver must share the parameter-rooted chain during delegation.
			// Replacing only the immediate capture leaves the pre-rendered ancestor chains rooted at this.
			for ((enclosing, receiver) in innerEnclosingBindings(klass, captureSubst.getValue(declaration).operand)) {
				if (!savedCapSubst.containsKey(enclosing)) savedCapSubst[enclosing] = captureSubst[enclosing]
				captureSubst[enclosing] = SelectedValueBinding.CaptureOrReceiver(receiver)
			}
		}
	}
	val capForwardArgs = if (klass.isInner) emptyList() else captureBindings.map { (decl, _, binding) ->
		binding.read(outer = true.takeIf { isExactOuterDeclaration(decl) })
	}
	// A delegation is an ordinary call site with its own EVALUATION PLAN (§2.7), but it is not an expression — it rides
	// the ctor declaration, ahead of the body — so there is no wrapping `valueBlock` to lower the plan into. The
	// bindings ride the declaration instead, as `delegationBindings`; bir2cir's CallEvalLowering turns them into
	// `preStmts`, which ilemit emits before the `this`/`base` call itself. At most one delegation exists per
	// constructor, so the two arms below share the one slot.
	var delegationBindings: List<BirCallBinding>? = null
	val thisArgs = if (isThisDelegate) withDelegationPlan(site!!) {
		capForwardArgs + delegatedCtorArgs(site.call)
	}.let { (plan, a) ->
		delegationBindings = plan.bindingFacts().takeIf { !plan.isEmpty }
		a
	} else null
	val baseArgs: List<BirExpression>? = if (!isThisDelegate) delegating?.let { d ->
		val targetFq = delegateClass?.fqNameWhenAvailable?.asString()
		if (targetFq != "kotlin.Any") {
			// A CAPTURING local base took its captures as hidden leading ctor parameters when lifted. The derived
			// local class supplies them either directly or through its enclosing instance. Both paths are bound above
			// to THIS ctor's parameters, not its uninitialized capture fields, before the base call.
			val baseCaptureArgs = delegateClass?.let { localClassCaptures[it] }.orEmpty().map { baseCapture ->
				captureSubst[baseCapture]?.operand
					?: return@let listOf(invariantBroken(delegating,
						"a local base class's capture is not a capture of the derived local class"))
			}
			withDelegationPlan(site) { baseCaptureArgs + delegatedCtorArgs(d) }
				.let { (plan, a) ->
					delegationBindings = plan.bindingFacts().takeIf { !plan.isEmpty }
					a
				}
		}
		else null
	} else null
	savedCapSubst.forEach { (d, prev) -> if (prev != null) captureSubst[d] = prev else captureSubst.remove(d) }
	val stmts = ArrayList<BirStatement>()
	stmts.addAll(capAssigns)   // store captures before instance initializers, which may read them
	// FIR2IR can initialize fields before super (observable through virtual
	// dispatch from the base initializer). Preserve that boundary explicitly.
	val beforeDelegation = ArrayList<BirStatement>()
	var beforeCall = site != null
	body?.statements?.forEach { s ->
		when {
			s === site?.statement -> beforeCall = false
			beforeCall -> beforeDelegation.addAll(stmt(s))
			s is IrInstanceInitializerCall -> stmts.addAll(instanceInitializerStatements(klass))
			else -> stmts.addAll(stmt(s))
		}
	}
	// Constructor delegation carries the frontend-selected declaration signature just like an ordinary call's `sig`.
	// The target emitter may LINK this exact identity, but must not choose among same-arity CLR constructors from the
	// reflection enumeration order. Include every physical leading slot authored here: captures forwarded to a lifted
	// local target, or the enclosing-instance receiver of an inner target.
	val hiddenDelegationSig = when {
		delegating == null -> emptyList()
		isThisDelegate && !klass.isInner -> captures.map { (decl, _) -> captureFieldType(decl) }
		!isThisDelegate -> delegateClass?.let { localClassCaptures[it] }.orEmpty()
			.map { captureFieldType(it) }
		else -> emptyList()
	}
	val delegationSig = delegating?.let { d ->
		val enclosing = d.symbol.owner.parameters.filter { it.kind == IrParameterKind.DispatchReceiver }
			.map { birType(it.type) }
		val declared = d.symbol.owner.parameters.filter { it.kind == IrParameterKind.Regular }
			.map { birType(it.type) }
		hiddenDelegationSig + enclosing + declared
	}
	val delegationOuterSlot = delegating?.let { d ->
		dispatchReceiver(d)?.let { hiddenDelegationSig.size }
	}
	val delegationIdentity = delegating?.takeIf { baseArgs != null || thisArgs != null }?.symbol?.owner?.let { declarationIdForPhysicalAllocation(it) }
	// #6 non-null parameter PRECONDITIONS at entry. They land AFTER the base/`this` ctor delegation (baseArgs/thisArgs
	// ride a separate field), so a null user param dereferenced by a base-ctor arg NREs before this friendly NPE — an
	// accepted ordering deviation from JVM's before-super() insertion (docs/dotkt-semantics.md).
	val ctorBody = preconditionChecks(ctor) + sourceScopeStatements(stmts, body?.let { sourceLocalScopes.scope(it) })
	activeSemanticOwner = savedSemanticOwner
	activeSemanticOwnerDeclaration = savedSemanticDeclaration
	// Constructor annotations are declaration metadata just like method annotations. In particular, trusted CLR
	// binding annotations on an alias constructor must reach bir2cir before the alias TypeDef is hoisted away; omitting
	// this slot makes a consumer unable to distinguish a Kotlin copy contract from the physical CLR constructor shape.
	BirConstructor(params = params, declarationId = emittedConstructorDeclarationId(ctor), declarationSourceName = ".ctor",
		versionOverload = true.takeIf { ctor.origin == IrDeclarationOrigin.VERSION_OVERLOAD_WRAPPER },
		preStmts = beforeDelegation.takeIf { it.isNotEmpty() },
		baseArgs = baseArgs, thisArgs = thisArgs?.let { BirField.Value(it) } ?: BirField.Null,
		delegationSig = delegationSig, delegationDeclarationId = delegationIdentity, delegationOuterSlot = delegationOuterSlot,
		delegationNativeKey = delegating?.takeIf { baseArgs != null && !isThisDelegate }?.symbol?.owner?.let { nativeConstructorKey(it) },
		delegationBindings = delegationBindings, vis = visOf(ctor), body = ctorBody, attrs = sourceAttributes(ctor.annotations), primary = ctor.isPrimary)
}

internal fun BirEmitter.sourceMethod(fn: IrSimpleFunction, static: Boolean, semanticOwnerOverride: String? = null): BirFunctionDeclaration = withCallableBindings(fn) { receiver ->
	validatePInvokeDeclaration(fn, static)
	val savedSemanticOwner = activeSemanticOwner
	val savedSemanticDeclaration = activeSemanticOwnerDeclaration
	activeSemanticOwnerDeclaration = fn
	// A synthesized BIR declaration can have a different identity from the FIR class that supplied its members. Rich
	// enum entry bodies are the concrete case: FIR calls the class `E.ENTRY`, while BIR explicitly declares the entry
	// subclass as `<>E_ENTRY`. The body must own further declarations under the BIR declaration being emitted; this is
	// still a Kotlin/BIR ownership fact, not a CLR placement decision.
	activeSemanticOwner = semanticOwnerOverride ?: semanticOwnerName(fn)
	// An override of a CLASS or ENUM_CLASS member (the latter: a per-entry enum body overriding an abstract enum
	// member) reuses the base virtual slot. (Interface members bind by name/signature, handled elsewhere.)
	// A static member occupies no virtual slot: it cannot override and cannot be overridden. Kotlin still reports the
	// default modality of the enclosing declaration (an interface member is `open` unless written otherwise), so pin
	// both flags off `static` here rather than letting a default modality contradict the static fact.
	val isOverride = !static && fn.overriddenSymbols.any { (it.owner.parent as? IrClass)?.kind.let { k -> k == ClassKind.CLASS || k == ClassKind.ENUM_CLASS } }
	// A method that implements/overrides a Kotlin INTERFACE member must be virtual on the CLR to bind the interface
	// slot — even when it is Kotlin-`final` (final override -> CLR `virtual final` = sealed). Otherwise the type
	// fails to load with "must be virtual to implement a method on an interface or super type" (e.g. Enum.compareTo,
	// the primitive Iterator.next).
	val overridesIface = !static && fn.overriddenSymbols.any { (it.owner.parent as? IrClass)?.kind == ClassKind.INTERFACE }
	val isVirtual = !static && (fn.modality == Modality.OPEN || fn.modality == Modality.ABSTRACT || overridesIface)
	// An extension function `fun T.f()` -> static method whose first param `__self` is the receiver;
	// body references to the receiver resolve to `__self` (via valSubst).
	val extRecv = extensionReceiverParam(fn)
	// (No fun-interface SAM param-erasure here: kotc reads NEITHER @ClrTypeAlias NOR @ClrIntrinsic — foundational
	// invariant.) A fun interface aliased to a NON-generic BCL interface would be derived in bir2cir off the ref.dll;
	// but the stdlib no longer aliases any `fun interface` to a BCL interface — Comparator is a plain Kotlin fun
	// interface (see ComparatorClr.kt: the old @ClrIntrinsic("System.Collections.IComparer") erasure was a misdiagnosis,
	// fixed at the ilemit `unbox.any` source), so no object-erasure bridge is needed on the Kotlin side.
	// `tailrec` tail-call optimization (§2b): if this is a `tailrec` fn with an actual self-tail-call, install a
	// TailrecCtx so each tail call emits a back-jump (tailrecJump) instead of recursing, and prefix the body with
	// the entry label the jumps target. The frontend already validated the tail positions; we reuse its own
	// collectTailRecursionCalls. Restored after the body so a nested/sibling fn is unaffected.
	val savedTailrec = tailrecCtx
	val isAbstract = fn.modality == Modality.ABSTRACT && fn.body == null
	val compilerSuppliedBody = hasCompilerSuppliedOverrideBody(fn)
	val tailrecStart: Int? = if (!isAbstract && fn.isTailrec) {
		val tc = collectTailRecursionCalls(fn, { false }, { false }).ir
		if (tc.isNotEmpty()) cfgFresh().also { tailrecCtx = BirEmitter.TailrecCtx(tc, it, fn) } else null
	} else null
	// #6 the return POSTCONDITION (if any) is registered on fn's return-target symbol for the body emission, so a
	// genuine `return v` wraps v in a non-null bind-check-throw (BirEmitterStatements.kt IrReturn).
	val bodyStmts = if (isAbstract) emptyList() else {
		// Kotlin synthesizes the peer classifier check and backing-field comparison for data-class and value-class
		// equality. Preserve that frontend-owned origin fact: if the classifier is generic, bir2cir must route the
		// successful erased peer through its existential getter rather than applying a field token owned by G<T>.
		val savedGeneratedEqualsFieldRead = activeGeneratedEqualsFieldRead
		val generatedOwner = fn.parent as? IrClass
		activeGeneratedEqualsFieldRead = fn.name.asString() == "equals" && when (fn.origin) {
			IrDeclarationOrigin.GENERATED_DATA_CLASS_MEMBER -> generatedOwner?.isData == true
			IrDeclarationOrigin.GENERATED_INLINE_CLASS_MEMBER,
			IrDeclarationOrigin.GENERATED_FULL_VALUE_CLASS_MEMBER -> generatedOwner?.isValue == true
			else -> false
		}
		try {
			withReturnPostcondition(fn) { sourceBodyStatements(fn.body) }
		} finally {
			activeGeneratedEqualsFieldRead = savedGeneratedEqualsFieldRead
		}
	}
	tailrecCtx = savedTailrec
	val coreBody = if (tailrecStart != null) listOf(BirLabel(tailrecStart)) + bodyStmts else bodyStmts
	// #6 non-null parameter PRECONDITIONS run at entry, BEFORE the tailrec label so a self-tail-jump does not re-check.
	// An abstract declaration has no entry at which they can run. Keep its BIR body empty, symmetrically with
	// sourceAccessor, rather than asking ilemit to discard executable statements from an abstract CLR slot.
	val body = if (isAbstract || compilerSuppliedBody) emptyList() else preconditionChecks(fn) + coreBody
	val selfParam = extRecv?.let { receiver!!.parameter(birType(it.type), mods = BirModifiers(isExtensionReceiver = true),
		attrs = sourceAttributes(it.annotations)) }
	val ps = listOfNotNull(selfParam) + sourceParameters(fn.parameters, ownerFn = fn)
	activeSemanticOwner = savedSemanticOwner
	activeSemanticOwnerDeclaration = savedSemanticDeclaration
	// `override fun toString()/equals()/hashCode()` emits the KOTLIN name + `objectOverride:true` (a pure-Kotlin
	// fact); bir2cir binds it to the exact System.Object slot as a MethodImpl so CLR virtual dispatch
	// (Console.WriteLine, structural `==`) finds the override.
	val isAnySlot = isAnySlotMethod(fn)
	val emitName = fn.name.asString()
	val isOvr = isOverride || isAnySlot
	// Object-overrides / interface members must stay public for virtual dispatch. Every other declaration keeps its
	// Kotlin visibility; bir2cir authors caller-side UnsafeAccessors for valid file-private edges split across TypeDefs.
	val declaredVis = if (isAnySlot) "public" else visOf(fn)
	val vis = declaredVis
	// Carry Kotlin modifiers into BIR. bir2cir decides which need member metadata and which CLR expresses natively.
	// Inline bodies needed across modules use KotlinInline. Suspend is a source fact: kotc emits the body,
	// its Kotlin result type and suspend call facts; bir2cir owns state-machine and Task-ABI lowering.
	val mods = functionModifiers(fn, isInlineWithLambda(fn))
	// Return nullability (`fun f(): String?`) rides the `ret` type node (`{t:nullable,of:...}` from the uniform
	// birType) — the decl-level `retNullable` flag is RETIRED. bir2cir/ilemit derive .NET NRT from the type node.
	val kotlinStatic = true.takeIf { static && isKotlinStaticFunction(fn) }
	val identity = declarationIdForPhysicalAllocation(fn)
	recordEditDeclaration(fn, identity)
	val explicitName = explicitClrNameValue(fn)
	val parameters = typeParameterDeclarations(fn.typeParameters, includeAnnotations = !isInheritedSynthetic(fn)).takeIf { it.isNotEmpty() }
	val suspendRet = if (fn.isSuspend) birType(fn.returnType) else null
	val companionReceiver = companionReceiverType(fn)
	BirFunctionDeclaration(name = emitName, declarationId = identity, explicitClrName = explicitName,
		collectionReceiverView = true.takeIf { collectionReceiverDeclaration(fn) != null },
		versionOverload = true.takeIf { fn.origin == IrDeclarationOrigin.VERSION_OVERLOAD_WRAPPER },
		isStatic = static, kotlinStatic = kotlinStatic, isOverride = isOvr, isVirtual = isVirtual, isAbstract = isAbstract,
		objectOverride = isAnySlot, vis = vis, typeParams = parameters, mods = mods, suspendRet = suspendRet,
		companionReceiver = companionReceiver, companionMemberKind = "function".takeIf { companionReceiver != null },
		companionSourceName = fn.name.asString().takeIf { companionReceiver != null }, params = ps, ret = birType(fn.returnType),
		retCtxFnType = returnContextFunctionCount(fn), body = body, attrs = sourceAttributes(fn.annotations),
		overrides = overrideDeclarations(fn), pos = sourcePosition(fn), compilerSuppliedBody = true.takeIf { compilerSuppliedBody })
}

private fun BirEmitter.reportPInvokeError(fn: IrSimpleFunction, detail: String) {
	hadError = true
	messageCollector?.report(
		CompilerMessageSeverity.ERROR,
		"malformed CLR P/Invoke declaration '${fn.name.asString()}': $detail",
		locationOf(fn),
	)
}

/** An `external` CLR function is a P/Invoke import. Validate only its Kotlin declaration facts here; which applied
 *  attribute is the core library's DllImportAttribute is a CLR identity question that bir2cir answers against the
 *  selected reference assemblies, together with the DllImport arguments and the CLR ABI. */
private fun BirEmitter.validatePInvokeDeclaration(fn: IrSimpleFunction, static: Boolean) {
	if (!fn.isExternal) return
	if (!static)
		reportPInvokeError(fn, "only top-level or otherwise static functions are supported")
	if (fn.isSuspend)
		reportPInvokeError(fn, "a P/Invoke function cannot be suspend")
	if (fn.typeParameters.isNotEmpty())
		reportPInvokeError(fn, "a P/Invoke function cannot declare type parameters")
}

/** Structured declaration-modifier object (spec §2.1): a single `"mods":{name:true,…}` carrying ONLY the set flags
 *  (absent key = not set), replacing the order-dependent `$kmods$inlineFlag$suspendField` fragment concatenation.
 *  `inline` = the "inline body must travel" fact (isInlineWithLambda), the only inline shape ilemit splices. */
internal fun BirEmitter.functionModifiers(fn: IrSimpleFunction, inline: Boolean = false): kotc.bir.BirModifiers? {
	val inlineOnly = fn.annotations.any { it.type.classFqName?.asString() == "kotlin.internal.InlineOnly" }
	val overrides = fn.overriddenSymbols.isNotEmpty() || !constructedOverrides?.forMethod(fn).isNullOrEmpty()
	val open = fn.modality == Modality.OPEN
	if (!inline && !inlineOnly && !fn.isInfix && !fn.isOperator && !fn.isSuspend && !fn.isExternal && !overrides && !open) return null
	return kotc.bir.BirModifiers(isInline = true.takeIf { inline }, isInlineOnly = true.takeIf { inlineOnly },
		isInfix = true.takeIf { fn.isInfix }, isOperator = true.takeIf { fn.isOperator },
		isSuspend = true.takeIf { fn.isSuspend }, isExternal = true.takeIf { fn.isExternal },
		isOverride = true.takeIf { overrides }, isOpen = true.takeIf { open })
}

/** Structured class-modifier object (spec §2.1): `"mods":{name:true,…}` for class-nature Kotlin facts
 *  (`fun`-interface, `sealed`, `annotation`, `value`, …) — only the set flags, absent = not set.
 *  `value` = a Kotlin `value`/inline class (`IrClass.isValue`). It USED to reach bir2cir via the
 *  `@kotlin.jvm.JvmInline` class annotation, but the 2.4.0 frontend no longer materializes that
 *  (OptionalExpectation `expect` annotation with no non-JVM actual) on kotc's metadata/native sessions —
 *  so the value-class fact must be carried as this pure-Kotlin modifier instead. bir2cir keys single-field
 *  value-class erasure off it (it owns the single-vs-multi-field lowering decision). */
internal fun BirEmitter.classModifiers(fnIface: Boolean = false, sealed: Boolean = false,
	annotation: Boolean = false, value: Boolean = false, objectSingleton: Boolean = false, inner: Boolean = false,
	data: Boolean = false, open: Boolean = false): BirModifiers? {
	if (!fnIface && !sealed && !annotation && !value && !objectSingleton && !inner && !data && !open) return null
	return BirModifiers(isOpen = true.takeIf { open }, isAnnotation = true.takeIf { annotation }, isFun = true.takeIf { fnIface },
		isSealed = true.takeIf { sealed }, isValue = true.takeIf { value },
		isObject = true.takeIf { objectSingleton }, isInner = true.takeIf { inner }, isData = true.takeIf { data })
}

/** An `inline fun` with at least one function-typed parameter (AXIS ①: `Fn`, INCLUDING `noinline` AND `crossinline`)
 *  — the inline shape whose body must travel for cross-module consumption, so it carries its `[KotlinInline]` inlineBir
 *  payload. Matches `callNeedsSplice`'s AXIS-① trigger: ANY lambda arg splices the fn, so its body (which references
 *  EVERY function param — a noinline one as a delegate temp, a normal/crossinline one via a spliced carrier) must be
 *  available. The per-arg carrier-vs-delegate split (AXIS ②) is decided in the emitters, not here. Lambda-less inline
 *  funs degrade to ordinary calls (the JIT inlines those). */
internal fun BirEmitter.isInlineWithLambda(fn: IrSimpleFunction): Boolean =
	fn.isInline && fn.parameters.any { it.isRegularFunctionParameter() }

// ===== Coroutine SUSPEND FACTS (kotc emits facts only; ALL coroutine lowering is bir2cir's) =====
// kotc does NO coroutine lowering. A `suspend fun`/lambda body emits PLAINLY: decls carry `"suspend":true`
// (+ `resultType`), suspend call sites carry `"suspendCall":true`, and a suspend lambda emits `newSuspendLambda`.
// bir2cir consumes those facts to build the `ContinuationImpl` state machine + the public `Task<T>` bridge; kotc
// bakes NO coroutine ABI. Platform await declarations arrive from reference KLIBs and therefore are never emitted as
// source declarations; their selected `ClrAwaitBridge` protocol is copied onto the suspend call for bir2cir.

/**
 * The source declaration's generic frame. Every slot is a declaration record;
 * references use positional TypeNode.Tv values rather than declaration names.
 * Only the implicit nullable top bound `kotlin.Any?` is omitted.
 */
internal fun BirEmitter.typeParameterDeclarations(
	tps: List<org.jetbrains.kotlin.ir.declarations.IrTypeParameter>,
	includeAnnotations: Boolean = false,
): List<TypeParameterDeclaration> =
	tps.map { tp ->
		// kotc emits the PURE-KOTLIN bound in EVERY build (#66): the `kotlin.Comparable` upper-bound DROP is a
		// SUBSTITUTION CONSEQUENCE (a substituted BCL primitive has no kotlin.Comparable bound), so it belongs to
		// bir2cir (StdlibSubstituteTypeParams, rt-build only), NOT here. Non-null Any is a real source
		// restriction; only nullable Any is the implicit unconstrained upper bound.
		val bounds = withDefaultTypeFrame(defaultTypeFrame.boundsFrame(tp)) {
			tp.superTypes.filterNot {
				it.classFqName?.asString() == "kotlin.Any" && it.isMarkedNullable()
			}.map { birType(it) }
		}
		// Declaration-site variance `out`/`in` -> CLR covariant/contravariant (ilemit applies it only on
		// interfaces, where the CLR allows variance; on classes it's Kotlin-level only — dropped).
		val variance = when (tp.variance) {
			org.jetbrains.kotlin.types.Variance.OUT_VARIANCE -> "out"
			// `in` (contravariant) is emitted verbatim here in EVERY build. The runtime DROP of `in` (the CLR's
			// variance-validity check is stricter than Kotlin's, e.g. Continuation<in T>.resumeWith(Result<out T>)) is
			// bir2cir's (StdlibSubstituteTypeParams, rt-build only).
			org.jetbrains.kotlin.types.Variance.IN_VARIANCE -> "in"
			else -> null
		}
		TypeParameterDeclaration(
			name = tp.name.asString(),
			reified = true.takeIf { tp.isReified },
			variance = variance,
			attrs = if (includeAnnotations) sourceAttributes(tp.annotations).takeIf { it.isNotEmpty() } else null,
			constraints = bounds.takeIf { it.isNotEmpty() },
		)
	}

internal fun BirEmitter.typeParamDeclarationsJson(tps: List<org.jetbrains.kotlin.ir.declarations.IrTypeParameter>): String =
	typeParameterDeclarations(tps).joinToString(",", "[", "]") { it.toJson() }

internal fun BirEmitter.typeParamsJson(
	tps: List<org.jetbrains.kotlin.ir.declarations.IrTypeParameter>,
	mapBound: (TypeNode) -> TypeNode,
): String = if (tps.isEmpty()) "" else typeParameterDeclarations(tps)
	.joinToString(",", ""","typeParams":[""", "]") {
		it.copy(constraints = it.constraints?.map(mapBound)).toJson()
	}

/** THE single projection predicate: a parameter that occupies a POSITIONAL slot in the emitted method. Kotlin has four
 *  `IrParameterKind`s and DotKt gives each exactly one physical form:
 *    - `DispatchReceiver` -> the CLR call receiver (`{k:this}` in the body), never a parameter slot;
 *    - `ExtensionReceiver` -> the LEADING `__self` parameter, prepended by each declaration site;
 *    - `Context` and `Regular` -> ordinary positional value parameters, in `IrFunction.parameters` order (so every
 *      context parameter precedes every regular one, matching fir2ir's ordering).
 *  So the emitted physical sequence of ANY function is `[__self?] + contexts + regulars`, and the declaration's `params`,
 *  the call's `args`, its signature, and the `@KotlinDefault` index all count that ONE sequence. A
 *  `Regular`-only filter is correct ONLY for a fact that is genuinely about regular parameters (can carry a default,
 *  `vararg`, `noinline`, the `main` entry-point shape) — never for building a parameter, argument, signature or index
 *  vector, where dropping a context parameter on one side and not the other is what makes a call miscompile. */
internal fun BirEmitter.isValueParameter(p: IrValueParameter): Boolean =
	p.kind == IrParameterKind.Regular || p.kind == IrParameterKind.Context

/** The context-function-type arity of a declaration slot — N = how many of that
 *  function type's LEADING physical arguments are contexts (`context(A) B.(D) -> E` is
 *  `@ExtensionFunctionType Function3<A,B,D,E>`, so N=1: contexts first, then the receiver, then the value params).
 *
 *  It is a SLOT fact rather than a field of the type node because a type node is rebuilt by a dozen bir2cir passes
 *  (ReferenceNullableStrip, NullableGenericErasure, …), any of which would silently drop it — the same reason
 *  `suspendFnType`/`retNullableFlags` are slot facts. A direct FIR type already carries this count;
 *  bir2cir only needs a separate ABI fact for a slot whose count is unavailable or different.
 *
 *  fir2ir ERASES the arity: `context(A) B.(D) -> E` and `B.(A, D) -> E` are the SAME IrType, so the number cannot be
 *  read off `IrType` at all. It comes from the FIR capture ([kotc.frontend.ClrContextFnTypes]), keyed by this slot's
 *  source offset (fir2ir copies the same PSI offsets onto the IR declaration). Zero for every ordinary slot.
 *  Parameter slots use the property's fact as a fallback for a default SETTER.
 *
 *  A default accessor's IR range is the property HEADER (fir2ir deliberately excludes the initializer), so a default
 *  setter's `value` parameter has no range of its own that matches what the capture recorded, and
 *  `var block: context(A) () -> Unit` lost the fact on `set_block` while `get_block` kept it (the return path already
 *  falls back to the property). The setter's parameter type IS the property's type, so the property's own fact is the
 *  right answer rather than an approximation. */
internal fun BirEmitter.ctxFnCountFor(p: IrValueParameter): Int {
	val own = kotc.frontend.ClrContextFnTypes.contextCountAt(sourcePathOf(p), p.startOffset, p.endOffset)
	if (own > 0) return own
	val fn = p.parent as? IrSimpleFunction ?: return 0
	val prop = fn.correspondingPropertySymbol?.owner ?: return 0
	if (prop.setter !== fn) return 0
	return propertyContextFunctionCount(prop)
}

private fun BirEmitter.propertyContextFunctionCount(prop: IrProperty): Int =
	kotc.frontend.ClrContextFnTypes.propertyContextCountAt(sourcePathOf(prop), prop.startOffset, prop.endOffset)

internal fun BirEmitter.fieldContextFunctionCount(prop: IrProperty): Int? =
	if (isClrField(prop) && !prop.isDelegated) propertyContextFunctionCount(prop).takeIf { it > 0 } else null

/** The return-position twin of [ctxFnCountFor], for a declaration whose return type is a
 *  context function type (`fun make(): context(A) B.() -> C`, and a property accessor's restored type). A property
 *  accessor is keyed by its OWN source offset when it has one and by the property's otherwise — a default accessor
 *  is synthesized and carries the property's. */
internal fun BirEmitter.returnContextFunctionCount(fn: IrFunction): Int? {
	val own = kotc.frontend.ClrContextFnTypes.returnContextCountAt(sourcePathOf(fn), fn.startOffset, fn.endOffset)
	// A property's own range answers for its GETTER, whose Kotlin return type IS the property's. A SETTER returns
	// Unit, so it must never inherit that fact — the fallback is gated on the accessor actually being the getter.
	val prop = (fn as? IrSimpleFunction)?.correspondingPropertySymbol?.owner
	val n = if (own > 0) own
		else if (prop != null && prop.getter === fn) propertyContextFunctionCount(prop)
		else 0
	return n.takeIf { it > 0 }
}

/** The source file an IR declaration came from, as the FIR capture recorded it — the file half of the
 *  [kotc.frontend.ClrContextFnTypes] key. Null for a synthetic declaration with no source (which has no fact). */
internal fun BirEmitter.sourcePathOf(node: IrElement): String? {
	// A referenced declaration may belong to another source file. locationOf() is relative to the file
	// currently being emitted, so using it for declarations can alias unrelated FIR facts by offset.
	if (node is IrDeclaration) {
		var owner = node.parent
		while (owner is IrDeclaration) owner = owner.parent
		return (owner as? IrFile)?.fileEntry?.name
	}
	return kotc.frontend.PluginCallSites.sourceOf(locationOf(node)?.path, node)
}

/** The `companionReceiver` declaration field for a Kotlin 2.4 COMPANION EXTENSION (`companion fun C.foo()`,
 *  `companion val C.bar`): the type the receiverless static declaration is semantically associated with.
 *
 *  Like `ctxFnType`, this is NOT read off IR — fir2ir drops the extension-receiver parameter of a companion
 *  extension entirely, so the fact comes from the FIR capture ([kotc.frontend.ClrCompanionExtensions]), keyed by
 *  this declaration's source path and END offset. Empty for every declaration that is not one, which is nearly all
 *  of them.
 *
 *  It is a Kotlin fact only — WHICH CLR type physically hosts the declaration stays the next layer's decision.
 *
 *  This is frozen source metadata: the association names a Kotlin type
 *  and must survive CLR type lowering untouched. A `companion fun String.f()`
 *  has to still read `kotlin.String` when the consuming module restores it, not `System.String`. */
internal fun BirEmitter.companionReceiverType(decl: org.jetbrains.kotlin.ir.IrElement): TypeNode? {
	val own = kotc.frontend.ClrCompanionExtensions.receiverTypeAt(sourcePathOf(decl), decl.endOffset)
	if (own != null) return own
	val property = (decl as? IrSimpleFunction)?.correspondingPropertySymbol?.owner ?: return null
	return kotc.frontend.ClrCompanionExtensions.receiverTypeAt(sourcePathOf(property), property.endOffset)
}

/** Same-module use-site identity for a receiverless companion extension call. fir2ir can replace the resolved
 * declaration with a synthetic wrapper that has no source slot, so fall back to the FIR-captured use expression. */
internal fun BirEmitter.companionReceiverCallType(
	decl: org.jetbrains.kotlin.ir.IrElement,
	use: org.jetbrains.kotlin.ir.IrElement? = null,
): TypeNode? {
	val receiver = companionReceiverType(decl)
		?: (decl as? org.jetbrains.kotlin.ir.declarations.IrDeclaration)
			?.let { companionExtensionReceiverType(it) }
			?.let { birType(it) }
		?: use?.let {
		kotc.frontend.ClrCompanionExtensions.receiverTypeAtUse(sourcePathOf(it), it.startOffset, it.endOffset)
	}
	return receiver
}

/** How many parameters `fn` EMITS: the [isValueParameter] physical sequence with the extension receiver's leading
 *  `__self` counted first. The one number to hand any consumer that compares against a .NET parameter count. */
internal fun BirEmitter.emittedParamCount(fn: org.jetbrains.kotlin.ir.declarations.IrFunction): Int =
	(if ((extensionReceiverParam(fn) != null)) 1 else 0) +
		fn.parameters.count { isValueParameter(it) }

/** THE 2-TIER default-argument test (docs/dotkt-semantics.md): can the parameter's OWN CLR type carry its default as
 *  a `[DefaultParameterValue]` constant? TRUE (Tier 1) — a primitive/char/bool const on its primitive param, a String
 *  const on a `String` param, or a null const on any nullable/reference param → native `[Optional]`+`[DefaultParameterValue]`.
 *  FALSE (Tier 2) — a String const on a NON-String reference param (`CharSequence`: a string constant cannot sit on an
 *  interface-typed param), or ANY non-constant default → `@KotlinDefault(bir)` + a REQUIRED param (a kcc consumer
 *  splices the expression, a C# consumer passes the arg explicitly). */
internal fun BirEmitter.isMetadataRepresentableDefault(p: org.jetbrains.kotlin.ir.declarations.IrValueParameter): Boolean {
	val expression = p.defaultValue?.expression ?: return false
	if (expression is IrGetEnumValue) {
		val enumClass = expression.symbol.owner.parent as? IrClass ?: return false
		return !isRichEnum(enumClass)
	}
	val def = expression as? org.jetbrains.kotlin.ir.expressions.IrConst ?: return false
	val v = def.value
	return when {
		v == null -> true                                                   // null fits any nullable/reference param (ldnull)
		v is String -> p.type.classFqName?.asString() == "kotlin.String"    // a string const only fits a String param
		else -> true                                                        // a primitive/char/bool const on its primitive param
	}
}

/** Supply the source expression for every defaulted regular parameter, including constructors. A consuming
 *  kotc sees only default availability and emits a placeholder; bir2cir uses the expression or an equivalent
 *  CLR constant on the exact physical parameter to fill it. Only bir2cir can decide whether to omit the
 *  metadata carrier after representation selection: even a Kotlin `= 0` need not inhabit a CLR int32 slot. */
internal fun BirEmitter.carriesKotlinDefault(fn: org.jetbrains.kotlin.ir.declarations.IrFunction): Boolean =
	fn.parameters.any { it.kind == IrParameterKind.Regular && it.defaultValue != null }

private fun readsDefaultInput(read: IrGetValue, function: IrFunction, parameter: IrValueParameter): Boolean =
	function.parameters.takeWhile { it !== parameter }.any { it.symbol == read.symbol }
		|| (function.parent as? IrClass)?.thisReceiver?.symbol == read.symbol

/** A closed composition of public calls can use the caller's ordinary operand plan. In particular, the
 *  application selected by an earlier argument is not erased by giving it a separate evaluator signature. */
private fun BirEmitter.publicDefaultComposition(
	expression: IrExpression, function: IrFunction, parameter: IrValueParameter,
): Boolean {
	val visitingBounds = mutableSetOf<IrTypeParameter>()
	fun publicType(type: IrType): Boolean {
		val simple = type as? IrSimpleType ?: return false
		val accessible = when (val classifier = simple.classifier.owner) {
			is IrClass -> publiclyAccessible(classifier)
			is IrTypeParameter -> if (!visitingBounds.add(classifier)) true else {
				try { classifier.superTypes.all(::publicType) } finally { visitingBounds.remove(classifier) }
			}
			else -> false
		}
		return accessible && simple.arguments.all { it !is IrTypeProjection || publicType(it.type) }
	}
	fun publicExpression(value: IrExpression): Boolean {
		if (!publicType(value.type)) return false
		val target = when (value) {
			is IrConst -> return true
			is IrGetValue -> return readsDefaultInput(value, function, parameter)
			is IrTypeOperatorCall -> return (value.operator == IrTypeOperator.IMPLICIT_CAST || value.operator == IrTypeOperator.IMPLICIT_NOTNULL)
				&& publicType(value.typeOperand) && publicExpression(value.argument)
			is IrCall -> {
				if (value.superQualifierSymbol != null) return false
				callableDeclaration(selectedCallTarget(value).declaration)
			}
			is IrConstructorCall -> value.symbol.owner
			else -> return false
		}
		val call = value as IrFunctionAccessExpression
		return publiclyAccessible(target) && !target.isInline && (target as? IrSimpleFunction)?.isSuspend != true
			&& (!target.origin.isSynthetic || clrExternalOwnerType(target) != null)
			&& publicType(target.returnType) && target.parameters.all { publicType(it.type) }
			&& call.typeArguments.all { it != null && publicType(it) }
			&& call.arguments.all { it != null && publicExpression(it) }
	}
	return publicExpression(expression)
}

/** Executable defaults on callable declarations own their implementation just like ordinary callable bodies.
 * Inline defaults still need their call-site bindings; attribute defaults are typed declaration constants. */
internal fun BirEmitter.declarationOwnedDefault(parameter: IrValueParameter): Boolean {
	val expression = parameter.defaultValue?.expression ?: return false
	if (expression is org.jetbrains.kotlin.ir.expressions.IrErrorExpression || isMetadataRepresentableDefault(parameter)) return false
	val function = parameter.parent as IrFunction
	if (function.isInline || !isPublicSurface(function)) return false
	val owner = function.parent
	if (owner is IrClass && (owner.kind == ClassKind.ANNOTATION_CLASS || function is IrConstructor && owner.kind == ClassKind.ENUM_CLASS)) return false
	if (expression is IrGetValue && readsDefaultInput(expression, function, parameter)) return false
	var lexical = owner
	while (lexical is IrClass) {
		if (!isPublicSurface(lexical)) return false
		lexical = lexical.parent
	}
	return lexical is IrFile && !publicDefaultComposition(expression, function, parameter)
}

/** The SYNTHETIC `copy` of a data class — the one whose source defaults are `this.<field>` by construction.
 *  Name + `isData` parent is NOT enough: only the generated SIGNATURE is reserved, so a data class may also declare a
 *  differently-signed `copy` OVERLOAD of its own (`data class D(val x: Int) { fun copy(tag: String, z: Int = x * 2) }`
 *  compiles and runs), whose defaults are ordinary expressions and are NOT field reads. The generated one mirrors the
 *  primary constructor parameter-for-parameter, name-for-name AND type-for-type (both signatures are written in the
 *  class's own type-parameter frame, so the `birType` identities compare directly). This identifies the generated
 *  source defaults while rendering IR and its KotlinDefault carriers; imported calls consume those carriers.
 *  DLL round-trip coverage in tests/special/data-class-identity exercises both the generated copy and a declared
 *  overload with an ordinary receiver-dependent default. */
internal fun BirEmitter.isDataClassCopy(fn: org.jetbrains.kotlin.ir.declarations.IrSimpleFunction): Boolean {
	if (fn.name.asString() != "copy") return false
	val cls = fn.parent as? IrClass ?: return false
	if (!cls.isData) return false
	val ctorParams = cls.primaryConstructor?.parameters?.filter { it.kind == IrParameterKind.Regular } ?: return false
	val copyParams = fn.parameters.filter { it.kind == IrParameterKind.Regular }
	return ctorParams.size == copyParams.size && ctorParams.indices.all {
		ctorParams[it].name == copyParams[it].name && birType(ctorParams[it].type) == birType(copyParams[it].type)
	}
}

/** #146: the @KotlinDefault carrier BIR for a default expression, made CLOSED so bir2cir can re-emit it at a
 *  cross-module omitted call site. A constant / simple call (`= emptyList()`) emits no lifted method and its closed
 *  BIR expression is carried directly. A NON-CAPTURING lambda default (`= {}`, the
 *  Avalonia `configure: Panel.() -> Unit = {}` idiom) lifts a generated static method into THIS file's `liftedMethods`
 *  and returns a `newDelegate` referencing it — an OPEN term (the method is library-local). Detach that lift DELTA from
 *  this library's file class (it is dead here — only the default's call sites materialize it) and wrap it with its
 *  `newDelegate` in a `defaultCarrier` envelope; bir2cir's DefaultArgSplice re-hoists the carried method app-local (fresh
 *  name) at the consumer. Capturing closures, SAMs and suspend lambdas already carry their raw synthesis facts on their
 *  construction node (`synthClass`, captures/body, or suspend-lambda descriptor), so they need no second envelope.
 *
 *  Receiver reads are closed by [sourceParameters] before this renderer runs. The carrier therefore contains explicit
 *  `{k:defaultArgReceiver,kind:dispatch|extension|enclosing}` leaves rather than the ambiguous ordinary BIR `{k:this}`.
 *  A nested closure/SAM/suspend-lambda's OWN `{k:this}` remains ordinary BIR and is never mistaken for the callee's
 *  receiver by the consumer-side token substitution. */
internal fun BirEmitter.defaultCarrierBir(
	def: org.jetbrains.kotlin.ir.expressions.IrExpression,
	dataClassCopyDefault: Boolean = false,
): kotc.bir.BirExpression {
	val before = liftedMethods.size
	// This is a second declaration projection, independent of a same-module call site's projection of the same IR.
	// Give lexical local functions fresh ids here; the primary ids remain installed for the executable expression.
	val savedCopyDefault = activeDataClassCopyDefault
	activeDataClassCopyDefault = dataClassCopyDefault
	val bir = try {
		withClonedLocalFunctionIds(def) { expr(def) }
	} finally {
		activeDataClassCopyDefault = savedCopyDefault
	}
	val delta = if (liftedMethods.size > before) {
		val d = ArrayList(liftedMethods.subList(before, liftedMethods.size))
		while (liftedMethods.size > before) liftedMethods.removeAt(liftedMethods.size - 1)
		d
	} else emptyList()
	if (delta.isEmpty()) return bir
	return kotc.bir.BirDefaultCarrier(bir, delta)
}

internal fun BirEmitter.sourceParameters(params: List<IrValueParameter>, ownerFn: IrFunction? = null): List<BirParameter> {
	// State the source expression and its argument position (extension receiver first, if any). bir2cir freezes this
	// fact before representation lowering and selects the physical versioned metadata carrier. All qualifying defaults
	// use the same splice source; kotc emits the same source facts for reference, runtime and application builds.
	val emitKotlinDefault = ownerFn != null && carriesKotlinDefault(ownerFn)
	// The stamped `index` is the param's position in the EMITTED call's arg array, so whatever rides ahead of the
	// value args counts first: an extension receiver (`__self`), or — for an INNER-class ctor — the enclosing
	// instance the `new` passes as its leading arg. (Context parameters need no offset: they ARE value params here,
	// numbered in place ahead of the regulars, and [filledArgs] emits them in the same positions.)
	val extOffset = when {
		ownerFn?.parameters?.any { it.kind == IrParameterKind.ExtensionReceiver } == true -> 1
		ownerFn is IrConstructor && (ownerFn.parent as? IrClass)?.isInner == true -> 1
		else -> 0
	}
	val valueParams = params.filter { isValueParameter(it) }
	valueParams.forEach { bindLocalParameter(it) }
	// Close every declaration-scoped value a carrier may read into an EXPLICIT call-site token. Parameters use their
	// emitted position. Receiver kinds do not: a member extension has BOTH dispatch and extension receivers, while an
	// inner constructor has an enclosing instance but no constructed `this` yet. Collapsing those facts into ordinary
	// `{k:this}` was the common cause of #34/#42.
	//
	// An inner/member body reaches an OUTER `this` through an ambient captureSubst such as
	// `field(recv=this,name=__outer)`. Rewrite only that ROOT `this` to the dispatch token while carrying the default;
	// nested closure/SAM bodies keep their own ordinary `{k:this}` untouched. For an INNER constructor the immediate
	// outer instance is already the hidden leading argument: root the whole enclosing chain at `enclosing`.
	val savedCarrierSubst = java.util.IdentityHashMap<IrValueDeclaration, SelectedValueBinding?>()
	fun installCarrierSubst(d: org.jetbrains.kotlin.ir.declarations.IrValueDeclaration, value: BirExpression) {
		if (!savedCarrierSubst.containsKey(d)) savedCarrierSubst[d] = captureSubst[d]
		captureSubst[d] = SelectedValueBinding.CaptureOrReceiver(value)
	}
	if (emitKotlinDefault) {
		valueParams.forEachIndexed { valueIdx, vp ->
			installCarrierSubst(vp, BirDefaultParameter(valueIdx + extOffset))
		}
		ownerFn.parameters.firstOrNull { it.kind == IrParameterKind.DispatchReceiver }?.let {
			installCarrierSubst(it, BirDefaultReceiver("dispatch"))
		}
		extensionReceiverParam(ownerFn)?.let {
			installCarrierSubst(it, BirDefaultReceiver("extension"))
		}
		val ownerClass = ownerFn.parent as? IrClass
		if (ownerFn is IrConstructor && ownerClass?.isInner == true) {
			for ((declaration, receiver) in innerEnclosingBindings(
				ownerClass, BirDefaultReceiver("enclosing"),
			)) {
				installCarrierSubst(declaration, receiver)
			}
		}
		var p: IrClass? = ownerClass
		while (p != null) {
			p.thisReceiver?.let { recv ->
				val prior = captureSubst[recv]
				when {
					p === ownerClass && prior == null ->
						installCarrierSubst(recv, BirDefaultReceiver("dispatch"))
					prior != null -> installCarrierSubst(recv, prior.operand.withDefaultDispatchRoot())
				}
			}
			p = p.parent as? IrClass
		}
	}
	val result = try { valueParams
		.mapIndexed { valueIdx, it ->
			// `vararg xs: T` -> mark the param so ilemit stamps [ParamArray] (native .NET varargs; a cross-module
			// consumer can then call `f(1, 2, 3)`). `context` marks a Kotlin CONTEXT parameter: physically an ordinary
			// positional parameter, but a consuming Kotlin module must restore it AS a context parameter, else the callee's
			// SOURCE shape changes at the module boundary (`with(s) { f(1) }` would have to become `f(s, 1)`). bir2cir turns
			// the flag into the `[KotlinContextParameter]` marker dll2klib reads back. Param nullability rides the `type`
			// node itself (`{t:nullable,of:...}` from the uniform birType) — the decl-level `nullable` flag is RETIRED.
			val modifiers = if (it.varargElementType != null || it.kind == IrParameterKind.Context)
				BirModifiers(isVararg = true.takeIf { _ -> it.varargElementType != null },
					isContext = true.takeIf { _ -> it.kind == IrParameterKind.Context }) else null
			// TIER 1 — a metadata-representable default -> carry it so ilemit stamps [Optional]+[DefaultParameterValue]
			// (a C# OR kcc caller can omit the arg; ilemit's EmitDefaultArg fills it from the .NET metadata). A TIER-2
			// default carries NO `default` field, so the param is emitted REQUIRED (no [Optional]) — a C# caller must
			// pass it; a kcc caller relies on the @KotlinDefault splice below.
			val default = if (isMetadataRepresentableDefault(it)) expr(it.defaultValue!!.expression) else null
			// PARAMETER-level annotations -> .NET custom attributes on the emitted parameter (e.g. @ClrRefArgument,
			// which bir2cir reads from the ref.dll to pass the arg by reference). sourceAttributes is stripped in the runtime
			// build (`--build-stdlib=runtime`), so param attrs ride only the ref.dll — exactly bir2cir's read surface.
			val srcAttrs = sourceAttributes(it.annotations)
			val defaultBir = if (emitKotlinDefault) it.defaultValue?.expression?.let { def ->
				// BIR of the default (real IR — the callee's own build), CLOSED for cross-module splice.
				val bir = defaultCarrierBir(def, ownerFn is IrSimpleFunction && isDataClassCopy(ownerFn))
				BirDefaultBody(valueIdx + extOffset, bir, declarationOwned = true.takeIf { _ -> declarationOwnedDefault(it) })
			} else null
			val ctxFn = ctxFnCountFor(it).takeIf { count -> count > 0 }
			localBinding(it).parameter(birValueParameterType(it), mods = modifiers, defaultValue = default,
				defaultBir = defaultBir, ctxFnType = ctxFn, attrs = srcAttrs.takeIf { attrs -> attrs.isNotEmpty() })
		}
	} finally {
		savedCarrierSubst.forEach { (d, prev) ->
			if (prev != null) captureSubst[d] = prev else captureSubst.remove(d)
		}
	}
	return result
}

/** The frontend-resolved declaration's typed parameter vector, carried as BIR's signature fact.
 *  Preserve it for every callee, not only overloaded ones. bir2cir projects this fact into the physical CIR member
 *  descriptor; ilemit only links that descriptor. The signature
 *  matches how [sourceMethod] lays out the declaration's parameters — the [isValueParameter] sequence `[ext receiver?] +
 *  contexts + regulars`, each projected with `birType`. Omitting the context parameters
 *  here used to make the descriptor one arity short and let the old emitter's name fallback emit a short argument list
 *  (invalid IL); the resolved-CIR contract now rejects such an incomplete identity. */
internal fun BirEmitter.overloadSignature(fn: org.jetbrains.kotlin.ir.declarations.IrFunction): List<TypeNode> {
	fun signature(): List<TypeNode> {
		val ext = extensionReceiverParam(fn)?.let { birType(it.type) }
		val vals = fn.parameters.filter { isValueParameter(it) }.map { birValueParameterType(it) }
		return listOfNotNull(ext) + vals
	}
	// Local functions carry their separately authored dense capture frame until hoisting.
	return if (fn.parent is org.jetbrains.kotlin.ir.declarations.IrClass ||
		fn.parent is org.jetbrains.kotlin.ir.declarations.IrPackageFragment)
		inMemberDeclarationFrame(fn) { signature() }
	else signature()
}

/** True iff `fn` is an override of one of kotlin.Any's three universal methods (the CLR System.Object slots) —
 *  toString()/hashCode() (arity 0) or equals(Any?) (arity 1) with a dispatch receiver and no extension receiver. The
 *  BCL slot NAME (ToString/GetHashCode/Equals) is bir2cir's concern (ObjectSlotRename); kotc emits only this fact.
 *  Only a REAL instance-member override qualifies. A top-level / EXTENSION function named `hashCode`/`toString`
 *  (e.g. `Any?.hashCode()`, `Any?.toString()`) is NOT an Object override — if it were later renamed to the slot
 *  name it would make a STATIC method on the file class collide with the inherited Object slot (TypeLoad "do not
 *  match", e.g. HashCodeKt/LibraryKt). Require a dispatch receiver + no extension receiver. */
internal fun BirEmitter.isAnySlotMethod(fn: IrSimpleFunction): Boolean {
	val hasDispatch = fn.parameters.any { it.kind == IrParameterKind.DispatchReceiver }
	val hasExt = (extensionReceiverParam(fn) != null)
	if (!hasDispatch || hasExt) return false
	// [isValueParameter], not `Regular`: `context(c: C) fun toString(): String` is legal Kotlin and is NOT the
	// universal slot — it takes an argument on the CLR. Counting only the regular parameters made it `reg == 0`,
	// renaming `ToString(C)` onto System.Object's slot (the exact arity gate bir2cir's AnySlotRebind relies on).
	val reg = fn.parameters.count { isValueParameter(it) }
	val slotShape = when (fn.name.asString()) {
		"toString", "hashCode" -> reg == 0
		"equals" -> reg == 1
		else -> false
	}
	if (!slotShape) return false
	// An overload with the same name and arity is not an Any slot. Preserve the
	// frontend's actual override ancestry, rather than inferring it from a name.
	val seen = mutableSetOf<IrSimpleFunction>()
	fun overridesAny(candidate: IrSimpleFunction): Boolean {
		if (!seen.add(candidate)) return false
		if ((candidate.parent as? IrClass)?.fqNameWhenAvailable?.asString() == "kotlin.Any") return true
		return candidate.overriddenSymbols.any { overridesAny(it.owner) }
	}
	return overridesAny(fn)
}
