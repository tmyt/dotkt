@file:OptIn(
	org.jetbrains.kotlin.fir.symbols.SymbolInternals::class,
	org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI::class,
)

package kotc.frontend

import org.jetbrains.kotlin.fir.FirElement
import org.jetbrains.kotlin.descriptors.ClassKind
import org.jetbrains.kotlin.descriptors.Visibilities
import org.jetbrains.kotlin.fir.backend.Fir2IrComponents
import org.jetbrains.kotlin.fir.declarations.FirDeclarationOrigin
import org.jetbrains.kotlin.fir.declarations.FirFile
import org.jetbrains.kotlin.fir.expressions.FirCallableReferenceAccess
import org.jetbrains.kotlin.fir.expressions.FirOperation
import org.jetbrains.kotlin.fir.expressions.FirQualifiedAccessExpression
import org.jetbrains.kotlin.fir.expressions.FirTypeOperatorCall
import org.jetbrains.kotlin.fir.references.FirResolvedNamedReference
import org.jetbrains.kotlin.fir.resolve.providers.symbolProvider
import org.jetbrains.kotlin.fir.symbols.impl.FirCallableSymbol
import org.jetbrains.kotlin.fir.symbols.impl.FirNamedFunctionSymbol
import org.jetbrains.kotlin.fir.symbols.impl.FirPropertySymbol
import org.jetbrains.kotlin.fir.symbols.impl.FirRegularClassSymbol
import org.jetbrains.kotlin.fir.unwrapFakeOverrides
import org.jetbrains.kotlin.fir.unwrapSubstitutionOverrides
import org.jetbrains.kotlin.fir.symbols.impl.FirIntersectionOverrideFunctionSymbol
import org.jetbrains.kotlin.fir.FirSession
import org.jetbrains.kotlin.fir.resolve.ScopeSession
import org.jetbrains.kotlin.fir.resolve.scope
import org.jetbrains.kotlin.fir.scopes.CallableCopyTypeCalculator
import org.jetbrains.kotlin.fir.scopes.FirTypeScope
import org.jetbrains.kotlin.fir.scopes.ProcessorAction
import org.jetbrains.kotlin.fir.scopes.impl.FirClassSubstitutionScope
import org.jetbrains.kotlin.fir.declarations.FirResolvePhase
import org.jetbrains.kotlin.fir.types.ConeClassLikeType
import org.jetbrains.kotlin.fir.types.lowerBoundIfFlexible
import org.jetbrains.kotlin.fir.visitors.FirDefaultVisitorVoid
import org.jetbrains.kotlin.fir.types.ConeKotlinType
import org.jetbrains.kotlin.fir.types.resolvedType
import org.jetbrains.kotlin.ir.types.IrType
import org.jetbrains.kotlin.ir.types.classifierOrNull
import org.jetbrains.kotlin.ir.declarations.IrClass
import org.jetbrains.kotlin.ir.declarations.IrSimpleFunction
import org.jetbrains.kotlin.ir.declarations.IrProperty
import org.jetbrains.kotlin.ir.declarations.IrDeclarationOrigin
import org.jetbrains.kotlin.ir.declarations.IrModuleFragment
import org.jetbrains.kotlin.ir.IrElement
import org.jetbrains.kotlin.ir.expressions.IrCall
import org.jetbrains.kotlin.ir.expressions.IrFunctionReference
import org.jetbrains.kotlin.ir.visitors.IrVisitorVoid
import org.jetbrains.kotlin.ir.visitors.acceptChildrenVoid
import org.jetbrains.kotlin.ir.visitors.acceptVoid

/**
 * Preserve FIR's selected declaration before Fir2Ir merges coincident inherited signatures.
 *
 * Two overloads can coincide only after substituting their owner parameters. The resulting IR fake override can
 * contain both overridden symbols, even though FIR selected just one of them. Walking that merged override graph
 * cannot recover the selection. Capture the original Kotlin declaration and the owner application reached by its
 * selected FIR scope. Translate that exact pair through Fir2Ir, without comparing candidate signatures.
 */
object SelectedCallDeclarations {
	private data class Key(val file: String, val end: Int, val name: String, val reference: Boolean)
	private data class Owner(val type: ConeKotlinType, val frame: ConeClassLikeType? = null)
	data class SelectedOwner(val type: IrType, val frame: IrClass?)
	private val source = linkedMapOf<Key, FirNamedFunctionSymbol>()
	private val ir = mutableMapOf<Key, IrSimpleFunction>()
	private val intersections = mutableMapOf<Key, List<FirNamedFunctionSymbol>>()
	private val irIntersections = mutableMapOf<Key, List<IrSimpleFunction>>()
	private val adapterCalls = java.util.IdentityHashMap<IrCall, Key>()
	private val libraryEnumSymbols = linkedSetOf<FirNamedFunctionSymbol>()
	private val libraryEnumProperties = linkedSetOf<FirPropertySymbol>()
	private val libraryEnumDeclarations = java.util.Collections.newSetFromMap(java.util.IdentityHashMap<IrSimpleFunction, Boolean>())
	private val owners = mutableMapOf<Key, Owner>()
	private val irOwners = mutableMapOf<Key, SelectedOwner>()
	private val explicitReceiverCasts = mutableMapOf<Key, ConeKotlinType>()
	private val irExplicitReceiverCasts = mutableMapOf<Key, IrType>()

	fun reset() {
		source.clear(); ir.clear(); intersections.clear(); irIntersections.clear(); adapterCalls.clear(); owners.clear(); irOwners.clear()
		libraryEnumSymbols.clear(); libraryEnumProperties.clear(); libraryEnumDeclarations.clear()
		explicitReceiverCasts.clear(); irExplicitReceiverCasts.clear()
	}
	internal fun sites() = (source.keys + owners.keys).map { it.file to it.end }

	/** A lookup-only relation can select an owner absent from the receiver's declaration inheritance.
	 * Preserve that exact constructed owner without changing the authored callable-reference type. */
	fun recordReferenceOwner(file: String, end: Int, name: String, owner: ConeKotlinType) =
		recordOwner(Key(file, end, name, reference = true), Owner(owner))

	private fun recordOwner(key: Key, owner: Owner) {
		val previous = owners.putIfAbsent(key, owner)
		check(previous == null || previous == owner) { "Conflicting selected owners at $key" }
	}

	fun referenceOwnerAt(file: String?, end: Int, name: String): IrType? =
		referenceSelectionAt(file, end, name)?.type

	fun referenceSelectionAt(file: String?, end: Int, name: String): SelectedOwner? =
		file?.let { irOwners[Key(it, end, name, reference = true)] }

	fun explicitReceiverCastAt(file: String?, end: Int, name: String): IrType? =
		file?.let { irExplicitReceiverCasts[Key(it, end, name, reference = false)] }

	// FIR regenerates enum APIs in library scopes. Unlike an authored KLIB
	// declaration, a synthesized enum member has no deserialized container.
	private fun isLibraryEnumMember(symbol: FirCallableSymbol<*>): Boolean {
		val declaration = symbol.fir
		if (declaration.origin != FirDeclarationOrigin.Library || declaration.containerSource != null ||
			!declaration.status.isStatic) return false
		val owner = symbol.callableId?.classId?.let {
			declaration.moduleData.session.symbolProvider.getClassLikeSymbolByClassId(it)
		} as? FirRegularClassSymbol
		return owner?.fir?.classKind == ClassKind.ENUM_CLASS
	}

	fun capture(files: List<FirFile>, scopes: ScopeSession) {
		val applications = mutableMapOf<Pair<FirSession, FirNamedFunctionSymbol>, Owner?>()
		for (file in files) {
			val path = file.sourceFile?.path ?: continue
			file.accept(object : FirDefaultVisitorVoid() {
				override fun visitElement(element: FirElement) {
					element.acceptChildren(this)
					val access = element as? FirQualifiedAccessExpression ?: return
					val resolved = (access.calleeReference as? FirResolvedNamedReference)?.resolvedSymbol
					if (resolved is FirPropertySymbol && resolved.name.asString() == "entries" && isLibraryEnumMember(resolved))
						libraryEnumProperties += resolved
					val symbol = resolved as? FirNamedFunctionSymbol ?: return
					val original = symbol.unwrapFakeOverrides()
					if (original.name.asString() in setOf("values", "valueOf") && isLibraryEnumMember(original))
						libraryEnumSymbols += original
					val location = access.source ?: return
					val key = Key(path, location.endOffset, symbol.name.asString(), access is FirCallableReferenceAccess)
					// An intersection is one selected callable with several inherited
					// declarations. Unwrapping it to a single representative loses
					// defaults supplied by its other branches.
					fun branches(function: FirNamedFunctionSymbol): List<FirNamedFunctionSymbol> {
						val unwrapped = function.unwrapSubstitutionOverrides()
						return if (unwrapped is FirIntersectionOverrideFunctionSymbol)
							unwrapped.intersections.filterIsInstance<FirNamedFunctionSymbol>().flatMap(::branches)
						else listOf(function.unwrapFakeOverrides())
					}
					if (symbol.unwrapSubstitutionOverrides() is FirIntersectionOverrideFunctionSymbol)
						intersections[key] = branches(symbol).distinct()
					// FIR2IR can omit an explicit cast on a fake override of Any.toString.
					// Keep its selected Kotlin view, not the fake owner's open parameters.
					val cast = access.explicitReceiver as? FirTypeOperatorCall
					if (!key.reference && key.name == "toString" && original.callableId.classId?.asSingleFqName()?.asString() == "kotlin.Any"
						&& cast?.operation == FirOperation.AS)
						explicitReceiverCasts[key] = cast.resolvedType
					// Global references can acquire a use-site owner without type substitution. Local functions
					// retain their emitted symbol; their Fir2Ir registration scope has ended by conversion time.
					if (original === symbol && (access !is FirCallableReferenceAccess || symbol.fir.status.visibility == Visibilities.Local)) return
					val previous = source.putIfAbsent(key, original)
					check(previous == null || previous === original) { "Conflicting selected declarations at $key" }
					if (original !== symbol && key !in owners) {
						val session = file.moduleData.session
						val lookup = session to symbol
						if (lookup !in applications) applications[lookup] = inheritedApplication(symbol, original, session, scopes)
						applications[lookup]?.let { recordOwner(key, it) }
					}
				}
			})
		}
	}

	private fun inheritedApplication(symbol: FirNamedFunctionSymbol, original: FirNamedFunctionSymbol,
		session: FirSession, scopes: ScopeSession): Owner? {
		val declaration = original.fir.dispatchReceiverType?.lowerBoundIfFlexible() as? ConeClassLikeType ?: return null
		val use = symbol.fir.dispatchReceiverType?.lowerBoundIfFlexible() as? ConeClassLikeType ?: return null
		if (declaration.typeArguments.isEmpty() || declaration.lookupTag == use.lookupTag) return null
		val scope = use.scope(session, scopes, CallableCopyTypeCalculator.DoNothing, FirResolvePhase.BODY_RESOLVE) ?: return null
		scope.processFunctionsByName(symbol.name) { }
		val seen = mutableSetOf<Pair<FirNamedFunctionSymbol, FirTypeScope>>()
		val applications = linkedSetOf<Owner>()
		fun visit(selected: FirNamedFunctionSymbol, at: FirTypeScope) {
			if (!seen.add(selected to at)) return
			if (at is FirClassSubstitutionScope && selected.unwrapFakeOverrides() === original) {
				val application = at.substitutor.substituteOrSelf(declaration)
				if (application != declaration) {
					// This substitution can belong to an intermediate supertype.
					// Its open variables are not the original receiver's variables.
					val frame = selected.fir.dispatchReceiverType?.lowerBoundIfFlexible() as? ConeClassLikeType
					if (frame != null) applications += Owner(application, frame)
					return
				}
			}
			at.processDirectOverriddenFunctionsWithBaseScope(selected) { target, base ->
				visit(target, base); ProcessorAction.NEXT
			}
		}
		visit(symbol, scope)
		return applications.singleOrNull()
	}

	fun convertDeclarations(components: Fir2IrComponents, module: IrModuleFragment) {
		for ((key, type) in explicitReceiverCasts)
			irExplicitReceiverCasts[key] = with(components.typeConverter) { type.toIrType() }
		for ((key, owner) in owners)
			irOwners[key] = with(components.typeConverter) {
				SelectedOwner(owner.type.toIrType(), owner.frame?.let {
					checkNotNull(it.toIrType().classifierOrNull?.owner as? IrClass) { "Selected owner frame has no class" }
				})
			}
		for ((key, symbol) in source)
			ir[key] = components.declarationStorage.getIrFunctionSymbol(symbol).owner as IrSimpleFunction
		for ((key, symbols) in intersections)
			irIntersections[key] = symbols.map { components.declarationStorage.getIrFunctionSymbol(it).owner as IrSimpleFunction }
		for (symbol in libraryEnumSymbols)
			libraryEnumDeclarations += components.declarationStorage.getIrFunctionSymbol(symbol).owner as IrSimpleFunction
		for (symbol in libraryEnumProperties) {
			val property = components.declarationStorage.getIrPropertySymbol(symbol).owner as IrProperty
			libraryEnumDeclarations += requireNotNull(property.getter)
		}
		// Fir2Ir's return/argument-coercion adapters contain calls, but their source expression was a reference.
		// Associate that reference's chosen declaration with the adapter's forwarding call by IR symbol identity,
		// before either the adapter body or its reference is serialized. Do not reinterpret a call's return type.
		for (file in module.files) file.acceptVoid(object : IrVisitorVoid() {
			override fun visitElement(element: IrElement) { element.acceptChildrenVoid(this) }
			override fun visitFunctionReference(expression: IrFunctionReference) {
				expression.acceptChildrenVoid(this)
				val adapter = expression.symbol.owner as? IrSimpleFunction ?: return
				if (adapter.origin != IrDeclarationOrigin.ADAPTER_FOR_CALLABLE_REFERENCE) return
				val sourceFile = PluginCallSites.sourceOf(file.fileEntry.name, expression) ?: return
				val key = Key(sourceFile, expression.endOffset, adapter.name.asString(), reference = true)
				if (key !in ir) return
				val target = expression.reflectionTarget ?: return
				adapter.body?.acceptVoid(object : IrVisitorVoid() {
					override fun visitElement(element: IrElement) { element.acceptChildrenVoid(this) }
					override fun visitCall(expression: IrCall) {
						expression.acceptChildrenVoid(this)
						if (expression.symbol == target) adapterCalls[expression] = key
					}
				})
			}
		})
	}

	private fun keyForCall(call: IrCall, file: String?): Key? =
		adapterCalls[call] ?: file?.let { Key(it, call.endOffset, call.symbol.owner.name.asString(), reference = false) }

	fun forCall(call: IrCall, file: String?): IrSimpleFunction? = keyForCall(call, file)?.let(ir::get)
	fun defaultBranchesForCall(call: IrCall, file: String?): List<IrSimpleFunction>? = keyForCall(call, file)?.let(irIntersections::get)
	fun ownerForCall(call: IrCall, file: String?): SelectedOwner? = keyForCall(call, file)?.let(irOwners::get)

	fun at(file: String?, end: Int, name: String, reference: Boolean = false): IrSimpleFunction? =
		file?.let { ir[Key(it, end, name, reference)] }

	fun isLibraryEnumOperation(declaration: IrSimpleFunction): Boolean = declaration in libraryEnumDeclarations
}
