@file:OptIn(
	org.jetbrains.kotlin.fir.declarations.DirectDeclarationsAccess::class,
	org.jetbrains.kotlin.fir.symbols.SymbolInternals::class,
)

package kotc.frontend

import kotc.bir.TypeNode
import kotc.pipeline.ClrFirClassifierIds
import org.jetbrains.kotlin.fir.FirSession
import org.jetbrains.kotlin.fir.resolve.typeParameterSymbol
import org.jetbrains.kotlin.fir.FirElement
import org.jetbrains.kotlin.fir.declarations.FirCallableDeclaration
import org.jetbrains.kotlin.fir.declarations.FirDeclaration
import org.jetbrains.kotlin.fir.declarations.FirFile
import org.jetbrains.kotlin.fir.declarations.FirProperty
import org.jetbrains.kotlin.fir.declarations.getAnnotationByClassId
import org.jetbrains.kotlin.fir.declarations.getStringArgument
import org.jetbrains.kotlin.fir.declarations.utils.isCompanionExtension
import org.jetbrains.kotlin.fir.resolve.fullyExpandedType
import org.jetbrains.kotlin.fir.resolve.toSymbol
import org.jetbrains.kotlin.fir.expressions.FirCallableReferenceAccess
import org.jetbrains.kotlin.fir.expressions.FirFunctionCall
import org.jetbrains.kotlin.fir.expressions.FirPropertyAccessExpression
import org.jetbrains.kotlin.fir.expressions.FirQualifiedAccessExpression
import org.jetbrains.kotlin.fir.references.FirResolvedNamedReference
import org.jetbrains.kotlin.fir.visitors.FirDefaultVisitorVoid
import org.jetbrains.kotlin.fir.types.ConeClassLikeType
import org.jetbrains.kotlin.fir.types.ConeDefinitelyNotNullType
import org.jetbrains.kotlin.fir.types.ConeFlexibleType
import org.jetbrains.kotlin.fir.types.ConeKotlinType
import org.jetbrains.kotlin.fir.types.ConeTypeParameterType
import org.jetbrains.kotlin.fir.types.coneTypeOrNull
import org.jetbrains.kotlin.name.ClassId
import org.jetbrains.kotlin.name.FqName
import org.jetbrains.kotlin.name.Name

/**
 * Kotlin 2.4 `companion fun C.foo()` / `companion val C.bar` — a COMPANION EXTENSION: a receiverless static
 * declaration that is nevertheless semantically associated with the type `C`, so it is written and called as
 * `C.foo()` rather than through an instance.
 *
 * fir2ir ERASES that association. `Fir2IrCallableDeclarationsGenerator` skips the extension-receiver parameter
 * for a companion extension, so at IR level the declaration is an ordinary receiverless top-level function and
 * NOTHING says it belongs to `C`. Same-module compilation survives that (the frontend already resolved the call
 * site to this declaration), but the emitted assembly then carries no association either — and a second module,
 * which must rediscover the declaration from metadata, cannot resolve `C.foo(...)` at all.
 *
 * So the fact is CAPTURED HERE, while FIR still holds it, keyed by the declaration's FILE PATH plus its source
 * END offset — exactly the key [ClrContextFnTypes] uses, and for the same reason: fir2ir copies the PSI offsets
 * onto the IR declaration, FIR and IR can disagree about the START (leading trivia moves FIR's start) but always
 * agree about the END, and the path is part of the key because offsets are file-local.
 *
 * Resolve the receiver to a source TypeNode while FIR is available. Keep that value typed across the FIR/IR
 * handoff; writing its eventual metadata carrier is a separate operation, not the internal representation.
 */
object ClrCompanionExtensions {
	private val external = ClassId.topLevel(FqName("kotlin.clr.ClrExternal"))
	/** "<file path>|<end offset>" -> the resolved source receiver type. */
	private val byKey = java.util.concurrent.ConcurrentHashMap<String, TypeNode>()
	private data class UseFact(val start: Int, val end: Int, val receiver: TypeNode)
	private val byUseFile = java.util.concurrent.ConcurrentHashMap<
		String,
		java.util.concurrent.ConcurrentLinkedQueue<UseFact>,
	>()

	/** Keys two different declarations wrote with different contents; monotonic, exactly as in [ClrContextFnTypes]. */
	private val poisoned = java.util.concurrent.ConcurrentHashMap.newKeySet<String>()

	private fun key(file: String, offset: Int) = "$file|$offset"

	private fun put(file: String, offset: Int, receiver: TypeNode) {
		if (offset < 0) return
		val k = key(file, offset)
		if (k in poisoned) return
		val prior = byKey.putIfAbsent(k, receiver)
		if (prior != null && prior != receiver) {
			byKey.remove(k)
			poisoned.add(k)
		}
	}

	/** Clear every recorded fact, so a hosted (long-lived) kotc cannot read a previous compilation's entry. */
	fun reset() {
		byKey.clear()
		byUseFile.clear()
		poisoned.clear()
	}

	/** The resolved receiver declared at this slot, or null when there is none. */
	fun receiverTypeAt(file: String?, end: Int): TypeNode? {
		if (file == null || end < 0) return null
		return byKey[key(file, end)]
	}

	/** Associated receiver captured on a companion callable-reference expression. */
	fun receiverTypeAtUse(file: String?, start: Int, end: Int): TypeNode? {
		if (file == null || start < 0 || end < start) return null
		// This lookup classifies a use as a companion extension, so an enclosing/contained interval is not sufficient:
		// it may merely be an ordinary call nested around or inside the real companion-extension expression. Use the
		// exact source expression copied from FIR to IR; declaration-side fallbacks handle lazy external declarations.
		return byUseFile[file]
			?.asSequence()
			?.filter { it.start == start && it.end == end }
			?.map { it.receiver }
			?.distinct()
			?.singleOrNull()
	}

	/**
	 * Record every companion extension the module DECLARES. Called from each frontend pipeline right after
	 * `resolveAndCheckFir`, i.e. after types are resolved and before fir2ir runs.
	 *
	 * Only TOP-LEVEL declarations are walked: `companion` on a member is a companion-BLOCK member (a genuine static
	 * of its class, which IR still reports faithfully and which needs no side table), and a companion block may not
	 * declare an extension at all (COMPANION_BLOCK_MEMBER_EXTENSION).
	 *
	 * A property records its own range AND each explicitly written accessor's range, because the backend looks the
	 * fact up from whichever IR declaration it is emitting — the static field comes from the property, the
	 * `get_`/`set_` methods from the accessors.
	 */
	internal fun capture(session: FirSession, files: List<FirFile>, classifierIds: ClrFirClassifierIds) {
		for (f in files) {
			val path = f.sourceFile?.path ?: continue
			for (d in f.declarations) record(session, path, d, classifierIds)
			f.accept(object : FirDefaultVisitorVoid() {
				private fun resolved(reference: org.jetbrains.kotlin.fir.references.FirReference): FirCallableDeclaration? =
					runCatching {
						(reference as? FirResolvedNamedReference)?.resolvedSymbol?.fir as? FirCallableDeclaration
					}.getOrNull()

				private fun recordUse(element: FirElement, target: FirCallableDeclaration?) {
					if (target?.isCompanionExtension != true) return
					val receiver = target.receiverParameter?.typeRef?.coneTypeOrNull ?: return
					val source = element.source ?: return
					if (source.startOffset < 0 || source.endOffset < source.startOffset) return
					val type = associatedType(session, receiver, classifierIds)
					byUseFile.computeIfAbsent(path) { java.util.concurrent.ConcurrentLinkedQueue() }
						.add(UseFact(source.startOffset, source.endOffset, type))
				}

				override fun visitElement(element: FirElement) {
					element.acceptChildren(this)
				}

				override fun visitQualifiedAccessExpression(qualifiedAccessExpression: FirQualifiedAccessExpression) {
					recordUse(
						qualifiedAccessExpression,
						resolved(qualifiedAccessExpression.calleeReference),
					)
					qualifiedAccessExpression.acceptChildren(this)
				}

				override fun visitFunctionCall(functionCall: FirFunctionCall) {
					recordUse(
						functionCall,
						resolved(functionCall.calleeReference),
					)
					functionCall.acceptChildren(this)
				}

				override fun visitPropertyAccessExpression(propertyAccessExpression: FirPropertyAccessExpression) {
					recordUse(
						propertyAccessExpression,
						resolved(propertyAccessExpression.calleeReference),
					)
					propertyAccessExpression.acceptChildren(this)
				}

				override fun visitCallableReferenceAccess(callableReferenceAccess: FirCallableReferenceAccess) {
					recordUse(
						callableReferenceAccess,
						resolved(callableReferenceAccess.calleeReference),
					)
					callableReferenceAccess.acceptChildren(this)
				}
			})
		}
	}

	private fun record(session: FirSession, path: String, d: FirDeclaration, classifierIds: ClrFirClassifierIds) {
		if (d !is FirCallableDeclaration || !d.isCompanionExtension) return
		val receiver = d.receiverParameter?.typeRef?.coneTypeOrNull ?: return
		val type = associatedType(session, receiver, classifierIds)
		d.source?.let { put(path, it.endOffset, type) }
		if (d is FirProperty) {
			d.getter?.source?.let { put(path, it.endOffset, type) }
			d.setter?.source?.let { put(path, it.endOffset, type) }
		}
	}

	/**
	 * The type a companion extension is associated with: its receiver's BARE CLASSIFIER.
	 *
	 * Bare is the whole story here, not a simplification. `FirCompanionExtensionChecker` rejects every other shape a
	 * receiver could take — type arguments (COMPANION_EXTENSION_RECEIVER_WITH_TYPE_ARGUMENTS), a type parameter
	 * (COMPANION_EXTENSION_RECEIVER_IS_TYPE_PARAMETER), a nullable receiver (COMPANION_EXTENSION_NULLABLE_RECEIVER),
	 * an object (COMPANION_EXTENSION_RECEIVER_IS_OBJECT) and `dynamic` — so what survives resolution is a classifier
	 * and nothing else. `companion fun C.f()` on a generic `class C<T>` is written without arguments and called as
	 * `C.f()`, which is exactly a bare classifier both ways.
	 *
	 * A TYPEALIAS receiver is legal and denotes the class it expands to (`typealias TA = C<String>`;
	 * `companion fun TA.f()` is callable as `C.f()` and as `TA.f()`), so the alias is expanded and its arguments —
	 * which the source could not have written itself — drop with everything else.
	 *
	 * The unreachable shapes are still handled rather than asserted away: a receiver the checker rejected reaches
	 * fir2ir only in an already-erroneous compilation, and carrying its printable identity is a better outcome there
	 * than a backend failure on frontend-rejected source.
	 */
	private fun associatedType(session: FirSession, type: ConeKotlinType, classifierIds: ClrFirClassifierIds): TypeNode = when (type) {
		is ConeFlexibleType -> associatedType(session, type.lowerBound, classifierIds)
		is ConeDefinitelyNotNullType -> associatedType(session, type.original, classifierIds)
		is ConeClassLikeType -> {
			val tag = type.fullyExpandedType(session).lookupTag
			val symbol = tag.toSymbol(session)
			val logical = (classifierIds.identity(tag.classId) ?: symbol?.let(classifierIds::identity))?.logical ?: tag.classId
			val binding = symbol?.fir?.getAnnotationByClassId(external, session)
			fun member(name: String) = binding?.getStringArgument(Name.identifier(name))?.takeIf { it.isNotEmpty() }
			val physical = member("physicalOwner")
			if (physical == null) TypeNode.Fqn(logical.asFqNameString())
			else {
				val path = logical.relativeClassName.pathSegments().map { it.asString() }
				TypeNode.Fqn(physical, classifier = TypeNode.SourceClassifier(logical.packageFqName.asString(), path.dropLast(1), path.last()),
					assembly = member("declaringAssembly"), kotlinAssembly = member("kotlinAssembly"))
			}
		}
		is ConeTypeParameterType -> TypeNode.Fqn(type.lookupTag.typeParameterSymbol.name.asString())
		else -> TypeNode.Fqn(type.toString())
	}
}
