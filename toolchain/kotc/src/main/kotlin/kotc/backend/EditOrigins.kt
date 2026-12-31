package kotc.backend

import kotc.bir.BirInlineLambda
import kotc.bir.BirConstant
import kotc.bir.BirValue
import kotc.bir.TypeNodeJson
import org.jetbrains.kotlin.KtFakeSourceElementKind
import org.jetbrains.kotlin.KtPsiSourceElement
import org.jetbrains.kotlin.KtPsiSourceFile
import org.jetbrains.kotlin.KtRealPsiSourceElement
import org.jetbrains.kotlin.backend.common.extensions.IrGenerationExtension
import org.jetbrains.kotlin.backend.common.extensions.IrPluginContext
import org.jetbrains.kotlin.cli.pipeline.metadata.MetadataFrontendPipelineArtifact
import org.jetbrains.kotlin.com.intellij.psi.PsiElement
import org.jetbrains.kotlin.config.CompilerConfigurationKey
import org.jetbrains.kotlin.fir.FirElement
import org.jetbrains.kotlin.fir.backend.FirMetadataSource
import org.jetbrains.kotlin.fir.declarations.FirAnonymousFunction
import org.jetbrains.kotlin.fir.declarations.FirConstructor
import org.jetbrains.kotlin.fir.declarations.FirFunction
import org.jetbrains.kotlin.fir.declarations.FirNamedFunction
import org.jetbrains.kotlin.fir.declarations.FirValueParameter
import org.jetbrains.kotlin.fir.declarations.InlineStatus
import org.jetbrains.kotlin.fir.declarations.utils.compilerPluginMetadata
import org.jetbrains.kotlin.fir.expressions.FirLiteralExpression
import org.jetbrains.kotlin.fir.expressions.FirFunctionCall
import org.jetbrains.kotlin.fir.expressions.FirQualifiedAccessExpression
import org.jetbrains.kotlin.fir.expressions.FirNamedArgumentExpression
import org.jetbrains.kotlin.fir.expressions.FirPropertyAccessExpression
import org.jetbrains.kotlin.fir.expressions.FirResolvedQualifier
import org.jetbrains.kotlin.fir.expressions.impl.FirResolvedArgumentList
import org.jetbrains.kotlin.fir.references.FirResolvedNamedReference
import org.jetbrains.kotlin.fir.resolve.fullyExpandedType
import org.jetbrains.kotlin.fir.symbols.impl.FirPropertySymbol
import org.jetbrains.kotlin.fir.symbols.impl.FirValueParameterSymbol
import org.jetbrains.kotlin.fir.types.ConeClassLikeType
import org.jetbrains.kotlin.fir.types.ConeKotlinType
import org.jetbrains.kotlin.fir.types.FirResolvedTypeRef
import org.jetbrains.kotlin.fir.types.isNonReflectFunctionType
import org.jetbrains.kotlin.fir.types.resolvedType
import org.jetbrains.kotlin.fir.visitors.FirVisitorVoid
import org.jetbrains.kotlin.ir.IrElement
import org.jetbrains.kotlin.descriptors.ClassKind
import org.jetbrains.kotlin.ir.declarations.IrClass
import org.jetbrains.kotlin.ir.declarations.IrConstructor
import org.jetbrains.kotlin.ir.declarations.IrField
import org.jetbrains.kotlin.ir.declarations.IrDeclarationOrigin
import org.jetbrains.kotlin.ir.declarations.IrLocalDelegatedProperty
import org.jetbrains.kotlin.ir.declarations.IrModuleFragment
import org.jetbrains.kotlin.ir.declarations.IrProperty
import org.jetbrains.kotlin.ir.declarations.IrSimpleFunction
import org.jetbrains.kotlin.ir.declarations.IrValueDeclaration
import org.jetbrains.kotlin.ir.declarations.IrValueParameter
import org.jetbrains.kotlin.ir.declarations.IrVariable
import org.jetbrains.kotlin.ir.declarations.IrFile
import org.jetbrains.kotlin.ir.declarations.IrFunction
import org.jetbrains.kotlin.ir.expressions.IrCall
import org.jetbrains.kotlin.ir.expressions.IrConst
import org.jetbrains.kotlin.ir.expressions.IrConstKind
import org.jetbrains.kotlin.ir.expressions.IrExpression
import org.jetbrains.kotlin.ir.util.file
import org.jetbrains.kotlin.ir.expressions.IrFunctionReference
import org.jetbrains.kotlin.ir.expressions.IrFunctionExpression
import org.jetbrains.kotlin.ir.expressions.IrRichFunctionReference
import org.jetbrains.kotlin.ir.expressions.IrTypeOperator
import org.jetbrains.kotlin.ir.expressions.IrTypeOperatorCall
import org.jetbrains.kotlin.ir.visitors.IrVisitorVoid
import org.jetbrains.kotlin.ir.visitors.acceptChildrenVoid
import org.jetbrains.kotlin.psi.KtConstantExpression
import org.jetbrains.kotlin.psi.KtCallExpression
import org.jetbrains.kotlin.psi.KtDotQualifiedExpression
import org.jetbrains.kotlin.psi.KtFile
import org.jetbrains.kotlin.psi.KtFunctionLiteral
import org.jetbrains.kotlin.psi.KtLambdaExpression
import org.jetbrains.kotlin.psi.KtProperty
import org.jetbrains.kotlin.psi.KtStringTemplateExpression
import java.io.File
import java.nio.file.Files
import java.nio.file.StandardCopyOption
import java.util.Base64
import java.util.IdentityHashMap

internal val editGraphLibraryKey = CompilerConfigurationKey<Boolean>("DotKt development project graph library")
internal val editOriginsOutputKey = CompilerConfigurationKey<File>("DotKt development edit origins output")
internal data class EditBirOutput(val name: String, val sha256: String)

internal fun editOriginPathsOverlap(destination: File, path: File): Boolean =
	destination == path.absoluteFile.normalize() || destination.exists() && path.exists() &&
		Files.isSameFile(destination.toPath(), path.toPath())

/** Development-only source snapshot and direct IR-to-BIR declaration edges. No part enters the BIR or KLIB ABI. */
internal class EditOrigins(frontend: MetadataFrontendPipelineArtifact, ordered: OrderedEditContract? = null) : IrGenerationExtension {
	private val boundary = frontend.configuration.get(editBoundaryKey)
	private val sourceChecksums = linkedMapOf<String, String>()
	private val managedBodies = mutableSetOf<Pair<String, String>>()
	private val boundaryLines = mutableMapOf<Pair<String, String>, Int>()
	private val graphLibrary = frontend.configuration.getBoolean(editGraphLibraryKey)

	private data class Capture(val kind: String, val callable: Boolean, val initializer: String?)
	private data class Edge(val occurrence: EditSourceOccurrence, val birKind: String, val birId: String? = null,
		val captures: List<String>? = null, val birFile: String? = null, val birOffset: Long? = null,
		val environment: List<String>? = null, val creatorPath: String? = null, val storage: List<Capture>? = null)
	private data class Original(val occurrence: EditSourceOccurrence, val fir: FirFunction, val constants: List<IrElement>,
		val parameterCount: Int)
	private data class SelectedCall(val declaration: FirNamedFunction, val structural: Boolean)
	private data class SelectedOperand(val site: PsiElement, val ordinal: Int)
	private val transformed = mutableMapOf<String, MutableSet<String>>()
	private val untransformedLambdas = mutableSetOf<Pair<String, String>>()
	private val ineligibleLeafBodies = mutableSetOf<Pair<String, String>>()

	private class OriginalOccurrences {
		private val byIr = IdentityHashMap<IrElement, EditSourceOccurrence?>()
		private val bySource = mutableMapOf<EditSourceOccurrence, IrElement?>()

		fun bind(element: IrElement, occurrence: EditSourceOccurrence) {
			val ir = element.attributeOwnerId
			byIr[ir] = if (ir in byIr) null else occurrence
			bySource[occurrence] = if (occurrence in bySource) null else ir
		}

		operator fun get(element: IrElement): EditSourceOccurrence? {
			val ir = element.attributeOwnerId
			return byIr[ir]?.takeIf { bySource[it] === ir }
		}
	}

	// A plugin may leave the declaration in place but move its code elsewhere.
	// Follow original IR objects (including explicit deep-copy ancestry), never
	// values or offsets. Nested functions own their source literals separately.
	private fun IrSimpleFunction.ownConstants(generatedIntArgument: ((Int) -> Unit)? = null) = buildList {
		body?.acceptChildrenVoid(object : IrVisitorVoid() {
			override fun visitElement(element: IrElement) {
				if (element is IrFunction) return
				if (element is IrConst) add(element.attributeOwnerId)
				if (generatedIntArgument != null && element is IrCall) {
					for (argument in element.arguments) {
						if (argument is IrConst && argument.kind == IrConstKind.Int &&
							argument !in inputConstants && argument.attributeOwnerId !in inputConstants)
							generatedIntArgument(argument.value as Int)
					}
				}
				element.acceptChildrenVoid(this)
			}
		})
	}

	private val callableOccurrences = IdentityHashMap<PsiElement, EditSourceOccurrence>()
	private val propertyOccurrences = IdentityHashMap<PsiElement, EditSourceOccurrence>()
	private val original = IdentityHashMap<IrSimpleFunction, Original>()
	private val originalConstructors = IdentityHashMap<IrConstructor, EditSourceOccurrence>()
	private val originalPropertyStorage = IdentityHashMap<IrField, Pair<IrProperty, EditSourceOccurrence>>()
	private val inputConstants = java.util.Collections.newSetFromMap(IdentityHashMap<IrElement, Boolean>())
	private val inputFunctions = java.util.Collections.newSetFromMap(IdentityHashMap<IrElement, Boolean>())
	private val inputClasses = java.util.Collections.newSetFromMap(IdentityHashMap<IrElement, Boolean>())
	private val generatedStorage = IdentityHashMap<IrField, EditSourceOccurrence>()
	private val valueOrigins = OriginalOccurrences()
	private val referenceOrigins = OriginalOccurrences()
	private val normalizedReferences = IdentityHashMap<IrFunctionReference, EditSourceOccurrence>()
	private val referenceAdapters = mutableMapOf<EditSourceOccurrence, MutableList<Edge>>()
	private val selected = IdentityHashMap<IrSimpleFunction, EditSourceOccurrence>()
	private val generatedIntArguments = mutableMapOf<Pair<String, String>, List<Int>?>()
	private val nodes = IdentityHashMap<BirValue, EditSourceOccurrence>()
	private val constantSources = IdentityHashMap<IrElement, EditSourceOccurrence?>()
	private data class Span(val document: String, val owner: String, val start: Int, val end: Int)
	private val literalOwners = mutableMapOf<EditSourceOccurrence, String>()
	private val literalSources = mutableMapOf<Span, EditSourceOccurrence?>()
	private data class SourceRange(val document: String, val role: String, val start: Int, val end: Int)
	private val rangeOccurrences = mutableMapOf<SourceRange, EditSourceOccurrence?>()
	private val localOccurrences = IdentityHashMap<PsiElement, EditSourceOccurrence>()

	private fun literalAt(path: String, token: PsiElement, literal: EditSourceLiteral) {
		// Only for the original FIR2IR snapshot. No offset is exported or
		// compared across revisions or used to resolve a declaration.
		fun bind(element: PsiElement) {
			val range = element.textRange
			val key = Span(path, literal.ownerPath, range.startOffset, range.endOffset)
			literalSources[key] = if (key in literalSources) null else EditSourceOccurrence(path, literal.path, literal.kind)
		}
		bind(token)
		val template = token.parent?.parent as? KtStringTemplateExpression
		if (template != null && template.entries.size == 1) bind(template)
	}
	private val edges = mutableListOf<Edge>()
	private val documents: List<EditSourceDocument>
	private val orderedUseCount: Int

	@OptIn(org.jetbrains.kotlin.fir.symbols.SymbolInternals::class)
	private fun directRead(element: FirElement): Boolean = when (element) {
		is FirResolvedQualifier -> (element.qualifierSymbol as? org.jetbrains.kotlin.fir.symbols.impl.FirRegularClassSymbol)
			?.fir?.classKind == ClassKind.OBJECT
		else -> localValueRead(element)
	}

	@OptIn(org.jetbrains.kotlin.fir.symbols.SymbolInternals::class)
	private fun localValueRead(element: FirElement): Boolean =
		when (val symbol = ((element as? FirPropertyAccessExpression)?.calleeReference as? FirResolvedNamedReference)?.resolvedSymbol) {
			is FirValueParameterSymbol -> true
			is FirPropertySymbol -> symbol.isLocal && symbol.fir.delegate == null
			else -> false
		}

	@OptIn(org.jetbrains.kotlin.fir.symbols.SymbolInternals::class)
	private fun selectedCall(call: FirFunctionCall): SelectedCall? {
		val declaration = (call.calleeReference as? FirResolvedNamedReference)?.resolvedSymbol?.fir as? FirNamedFunction ?: return null
		if (declaration.origin.fromSupertypes || declaration.origin.generated) return null
		val session = declaration.moduleData.session
		fun closedReceiver(type: ConeKotlinType?) = type == null ||
			(type.fullyExpandedType(session) as? ConeClassLikeType)?.typeArguments?.isEmpty() == true
		val structural = declaration.typeParameters.isEmpty() && call.typeArguments.isEmpty() &&
			declaration.contextParameters.isEmpty() && call.contextArguments.isEmpty() &&
			closedReceiver(declaration.dispatchReceiverType) && closedReceiver(call.dispatchReceiver?.resolvedType) &&
			closedReceiver((declaration.receiverParameter?.typeRef as? FirResolvedTypeRef)?.coneType) &&
			closedReceiver(call.extensionReceiver?.resolvedType)
		return SelectedCall(declaration, structural)
	}

	private fun selectedDeclarationKey(declaration: FirNamedFunction): String? {
		val psi = (declaration.source as? KtRealPsiSourceElement)?.psi
		val source = callableOccurrences[psi]?.takeIf { it.role == "body" }
		if (source != null) return "source:${source.document.length}:${source.document}:${source.path}"
		if (declaration.origin.fromSource) return null
		val binding = declaration.compilerPluginMetadata?.get("dotkt.method") ?: return null
		return "external:${Base64.getEncoder().encodeToString(binding)}"
	}

	init {
		val files = frontend.frontendOutput.outputs.flatMap { it.fir }
		val reads = java.util.Collections.newSetFromMap(IdentityHashMap<PsiElement, Boolean>())
		val argumentReads = IdentityHashMap<PsiElement, PsiElement?>()
		val numericKinds = IdentityHashMap<KtConstantExpression, MutableSet<String>>()
		val selectedCalls = IdentityHashMap<PsiElement, SelectedCall?>()
		val selectedOperands = IdentityHashMap<PsiElement, SelectedOperand?>()
		val orderedDeclarations = mutableListOf<FirNamedFunction>()
		val orderedCalls = IdentityHashMap<KtCallExpression, FirFunctionCall?>()
		val orderedAccesses = mutableListOf<FirQualifiedAccessExpression>()
		val ordinals = IdentityHashMap<FirNamedFunction, IdentityHashMap<FirValueParameter, Int>>()
		fun <P : PsiElement, T> IdentityHashMap<P, T?>.bindOnce(psi: P, proof: T?) {
			this[psi] = if (containsKey(psi)) null else proof
		}
		val visitor = object : FirVisitorVoid() {
			override fun visitElement(element: FirElement) {
				if (ordered != null && element is FirNamedFunction) orderedDeclarations += element
				if (ordered != null && element is FirQualifiedAccessExpression) orderedAccesses += element
				if (directRead(element)) (element.source as? KtRealPsiSourceElement)?.psi?.let { reads.add(it) }
				if (element is FirFunctionCall) {
					// Look at the actual resolved argument root, not a read nested
					// under a coercion or invocation supplied as an argument.
					val expression = (element.source as? KtRealPsiSourceElement)?.psi
					if (ordered != null && expression is KtCallExpression) orderedCalls.bindOnce(expression, element)
					// FIR can report the entire qualified expression; its selector
					// owns the written call and the actual value argument list.
					val site = (expression as? KtDotQualifiedExpression)?.selectorExpression as? KtCallExpression ?: expression
					val call = site?.let { selectedCall(element) }
					if (site != null) selectedCalls.bindOnce(site, call)
					val arguments = element.argumentList as? FirResolvedArgumentList
					for ((argument, formal) in arguments?.mapping.orEmpty()) {
						val value = (argument as? FirNamedArgumentExpression)?.expression ?: argument
						val psi = (value.source as? KtRealPsiSourceElement)?.psi ?: continue
						if (localValueRead(value)) {
							val reference = (value as FirPropertyAccessExpression).calleeReference as FirResolvedNamedReference
							argumentReads.bindOnce(psi, (reference.resolvedSymbol.source as? KtRealPsiSourceElement)?.psi)
						}
						val declaration = call?.takeIf { it.structural }?.declaration
						val type = (formal.returnTypeRef as? FirResolvedTypeRef)?.coneType
						val ordinal = if (declaration != null && !formal.isVararg &&
							type?.isNonReflectFunctionType(declaration.moduleData.session) == true)
							ordinals.getOrPut(declaration) {
								IdentityHashMap<FirValueParameter, Int>().apply {
									declaration.valueParameters.forEachIndexed { index, parameter -> put(parameter, index) }
								}
							}[formal] else null
						selectedOperands.bindOnce(psi, if (ordinal != null && site != null) SelectedOperand(site, ordinal) else null)
					}
				}
				if (element is FirLiteralExpression) {
					val source = (element.source as? KtRealPsiSourceElement)?.psi as? KtConstantExpression
					val type = (element.resolvedType as? ConeClassLikeType)?.lookupTag?.classId?.asString()
					if (source != null && type != null) numericKinds.getOrPut(source) { mutableSetOf() }.add(type)
				}
				element.acceptChildren(this, null)
			}
		}
		files.forEach { it.accept(visitor, null) }
		val orderedRegions = IdentityHashMap<KtFunctionLiteral, OrderedEditRegistration?>()
		if (ordered != null) {
			val bindings = OrderedEditBindings(ordered, orderedDeclarations)
			val regionUses = orderedAccesses.filter(bindings::usesRegion)
			orderedUseCount = regionUses.size
			for (call in regionUses.filterIsInstance<FirFunctionCall>()) {
				bindings.registration(call, orderedCalls)?.let { orderedRegions.bindOnce(it.lambda, it) }
			}
		} else orderedUseCount = 0
		// Bind uses only after every file's declaration occurrences are known,
		// including forward and cross-file references.
		val dependencies = mutableMapOf<Pair<String, String>, PsiElement>()
		val operandUses = mutableMapOf<Pair<String, String>, SelectedOperand>()
		val statementUses = mutableMapOf<Pair<String, String>, SelectedCall>()
		val initializerUses = mutableMapOf<Pair<String, String>, SelectedCall>()
		val syntax = files.map { (it.sourceFile as KtPsiSourceFile).psiFile as KtFile }.distinct().map { file ->
			val path = File(file.virtualFilePath).absoluteFile.normalize().invariantSeparatorsPath
			// Portable PDB documents identify the actual source bytes, not PSI's
			// line-normalized text. Never associate a racing save with this tree.
			val bytes = File(path).readBytes()
			val text = bytes.decodeToString().removePrefix("\uFEFF").replace("\r\n", "\n").replace('\r', '\n')
			if (text == file.text) sourceChecksums[path] =
				java.security.MessageDigest.getInstance("SHA-256").digest(bytes).toHexString()
			editOriginSyntax(file, path, { numericKinds[it]?.singleOrNull() },
				{ token, literal -> literalAt(path, token, literal) }, reads::contains, argumentReads::containsKey,
				graphLibrary = graphLibrary,
				parameterAt = { parameter, occurrence -> localOccurrences[parameter] = occurrence },
				operandAt = { use, expression ->
					selectedOperands[expression]?.let { operandUses[path to use] = it }
					argumentReads[expression]?.let { dependencies[path to use] = it }
				},
				statementCallsAt = { use, call, initializer ->
					selectedCalls[call]?.takeIf { it.structural }?.let { statementUses[path to use] = it }
					selectedCalls[initializer]?.let { initializerUses[path to use] = it }
				}, orderedRegionAt = { orderedRegions[it] }) { element, occurrence ->
				when (occurrence.role) {
					"local", "callable-reference" -> {
						if (occurrence.role == "local") localOccurrences[element] = occurrence
						val range = element.textRange
						// FIR2IR gives variables the val/var start rather than a preceding
						// annotation or modifier's start.
						val start = if (element is KtProperty) element.valOrVarKeyword.textRange.startOffset else range.startOffset
						val key = SourceRange(path, occurrence.role, start, range.endOffset)
						rangeOccurrences[key] = if (key in rangeOccurrences) null else occurrence
					}
					"property-field" -> propertyOccurrences[element] = occurrence
					else -> callableOccurrences[element] = occurrence
				}
			}
		}.sortedBy { it.path }
		val keys = IdentityHashMap<FirNamedFunction, String?>()
		val owners = mutableMapOf<String, FirNamedFunction?>()
		for (call in selectedCalls.values.filterNotNull()) {
			val declaration = call.declaration
			if (keys.containsKey(declaration)) continue
			val key = selectedDeclarationKey(declaration)
			keys[declaration] = key
			if (key != null) owners[key] = if (key in owners) null else declaration
		}
		fun key(call: SelectedCall?): String? {
			val declaration = call?.declaration ?: return null
			return keys[declaration]?.takeIf { owners[it] === declaration }
		}
		documents = syntax.map { document ->
			val statements = document.statements.map { statement ->
				val use = document.path to statement.path
				statement.copy(call = key(statementUses[use]), initializer = key(initializerUses[use]))
			}
			val operands = document.operands.map { operand ->
				val contract = operandUses[document.path to operand.path]?.let { selected ->
					key(selectedCalls[selected.site])?.let { "$it:${selected.ordinal}" }
				}
				val target = dependencies[document.path to operand.path]?.let(localOccurrences::get)
				operand.copy(contract = contract, read = target?.takeIf { it.document == document.path }?.path)
			}
			document.copy(statements = statements, operands = operands)
		}
		require(documents.map { it.path }.distinct().size == documents.size) { "Duplicate Kotlin edit source documents" }
	}

	private fun IrSimpleFunction.fir() = (metadata as? FirMetadataSource.Function)?.fir

	private fun constructorOccurrence(ctor: IrConstructor): EditSourceOccurrence? {
		val fir = (ctor.metadata as? FirMetadataSource.Function)?.fir as? FirConstructor ?: return null
		val source = fir.source as? KtPsiSourceElement ?: return null
		val occurrence = callableOccurrences[source.psi] ?: return null
		return when {
			source is KtRealPsiSourceElement && occurrence.role == "constructor" -> occurrence
			// FIR anchors the implicit primary constructor to its source class.
			source.kind == KtFakeSourceElementKind.ImplicitConstructor && fir.isPrimary &&
				ctor.isPrimary && occurrence.role == "classifier" -> occurrence.copy(role = "constructor")
			else -> null
		}
	}

	private fun recordOriginalPropertyStorage(property: IrProperty) {
		if (property.isFakeOverride) return
		val fir = (property.metadata as? FirMetadataSource.Property)?.fir ?: return
		if (fir.isLocal) return
		val source = fir.source as? KtPsiSourceElement ?: return
		// FIR also links the property declared by a primary constructor's val/var
		// directly to the written parameter PSI. No other synthetic source selects storage.
		if (source !is KtRealPsiSourceElement && source.kind != KtFakeSourceElementKind.PropertyFromParameter) return
		val occurrence = propertyOccurrences[source.psi] ?: return
		val field = property.backingField ?: return
		if (field.correspondingPropertySymbol === property.symbol)
			originalPropertyStorage[field] = property to occurrence
	}

	private fun IrModuleFragment.visitFunctions(action: (IrSimpleFunction) -> Unit) {
		acceptChildrenVoid(object : IrVisitorVoid() {
			override fun visitElement(element: IrElement) {
				if (element is IrSimpleFunction && !element.isFakeOverride && element.body != null) action(element)
				element.acceptChildrenVoid(this)
			}
		})
	}

	// Before any plugin runs, preserve real FIR->PSI and IR object links, including private and local declarations.
	override fun generate(moduleFragment: IrModuleFragment, pluginContext: IrPluginContext) {
		moduleFragment.visitFunctions { fn ->
			inputFunctions.add(fn.attributeOwnerId)
			val fir = fn.fir() ?: return@visitFunctions
			val psi = (fir.source as? KtRealPsiSourceElement)?.psi ?: return@visitFunctions
			val occurrence = callableOccurrences[if (psi is KtLambdaExpression) psi.functionLiteral else psi] ?: return@visitFunctions
			if (fn.isSuspend || fir is FirAnonymousFunction &&
				(fir.inlineStatus == InlineStatus.Inline || fir.inlineStatus == InlineStatus.CrossInline))
				ineligibleLeafBodies.add(occurrence.document to occurrence.path)
			val constants = fn.ownConstants()
			original[fn] = Original(occurrence, fir, constants, fn.parameters.size)
			// Parameters are explicit slots of this original source function.
			fn.parameters.forEachIndexed { index, p ->
				valueOrigins.bind(p, occurrence.copy(path = "${occurrence.path}/parameter/$index", role = "parameter"))
			}
			for (constant in constants) {
				val key = Span(occurrence.document, occurrence.path, constant.startOffset, constant.endOffset)
				constantSources[constant] = if (constant in constantSources) null else literalSources[key]
			}
		}
		// There is no FIR metadata on IrVariable or callable reference expressions. Use their
		// original FIR2IR source spans exactly once, in the original file, to
		// join the IR object to its unique parsed occurrence. After this point
		// only explicit IR ancestry can carry the link, never offsets or names.
		val expressions = boundary?.let { IdentityHashMap<IrSimpleFunction, IrFunctionExpression>() }
		for (file in moduleFragment.files) {
			val document = File(file.fileEntry.name).absoluteFile.normalize().invariantSeparatorsPath
			fun at(element: IrElement, role: String) =
				rangeOccurrences[SourceRange(document, role, element.startOffset, element.endOffset)]
			file.acceptChildrenVoid(object : IrVisitorVoid() {
				override fun visitElement(element: IrElement) {
					when (element) {
						is IrFunctionExpression -> expressions?.put(element.function, element)
						is IrConst -> {
							inputConstants.add(element)
							inputConstants.add(element.attributeOwnerId)
						}
						is IrClass -> inputClasses.add(element.attributeOwnerId)
						is IrConstructor -> constructorOccurrence(element)?.let { originalConstructors[element] = it }
						is IrProperty -> recordOriginalPropertyStorage(element)
						is IrVariable -> if (element.origin == IrDeclarationOrigin.DEFINED)
							at(element, "local")?.let { valueOrigins.bind(element, it) }
						is IrLocalDelegatedProperty -> {
							val property = (element.metadata as? FirMetadataSource.Property)?.fir
							val psi = (property?.source as? KtRealPsiSourceElement)?.psi
							val occurrence = localOccurrences[psi] ?: at(element, "local")
							if (occurrence != null) element.delegate?.let {
								valueOrigins.bind(it, occurrence.copy(path = "${occurrence.path}/delegate", role = "delegate"))
							}
						}
						is IrFunctionReference, is IrRichFunctionReference ->
							at(element, "callable-reference")?.let { referenceOrigins.bind(element, it) }
					}
					element.acceptChildrenVoid(this)
				}
			})
		}
		boundary?.let { profile ->
			val contracts = mutableMapOf<IrFile, EditBoundary>()
			for ((fn, source) in original) {
				val contract = contracts.getOrPut(fn.file) { EditBoundary(pluginContext, profile, fn.file) }
				if (!contract.manages(fn, source.fir)) continue
				managedBodies.add(source.occurrence.document to source.occurrence.path)
				contract.wrap(fn, source.fir, expressions?.get(fn)) { constantSources[it.attributeOwnerId] != null }?.let { epoch ->
					if (fn.startOffset >= 0)
						boundaryLines[source.occurrence.document to source.occurrence.path] = fn.file.fileEntry.getLineNumber(fn.startOffset) + 1
					constantSources[epoch] = source.occurrence.copy(role = "boundary")
					inputConstants.add(epoch)
				}
			}
		}
	}

	@OptIn(org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI::class)
	internal fun selectSurvivors(module: IrModuleFragment) {
		val live = java.util.Collections.newSetFromMap(IdentityHashMap<IrSimpleFunction, Boolean>())
		val lineage = IdentityHashMap<IrElement, MutableList<IrSimpleFunction>>()
		val metadata = IdentityHashMap<FirFunction, MutableList<IrSimpleFunction>>()
		val implementations = IdentityHashMap<IrElement, MutableList<IrSimpleFunction>>()
		val generatedByFunction = IdentityHashMap<IrSimpleFunction, MutableList<Int>>()
		module.visitFunctions { fn ->
			if (live.add(fn)) {
				lineage.getOrPut(fn.attributeOwnerId) { mutableListOf() }.add(fn)
				fn.fir()?.let { metadata.getOrPut(it) { mutableListOf() }.add(fn) }
				fn.ownConstants { generatedByFunction.getOrPut(fn) { mutableListOf() }.add(it) }
					.forEach { implementations.getOrPut(it) { mutableListOf() }.add(fn) }
			}
		}
		val claims = IdentityHashMap<IrSimpleFunction, MutableList<EditSourceOccurrence>>()
		for ((before, source) in original) {
			val inherited = lineage[before].orEmpty()
			val surviving = when {
				before in live -> before.takeIf { inherited.all { copy -> copy === before } }
				inherited.isNotEmpty() -> inherited.singleOrNull()
				else -> metadata[source.fir]?.singleOrNull()
			} ?: continue
			if (surviving.isSuspend)
				ineligibleLeafBodies.add(source.occurrence.document to source.occurrence.path)
			if (surviving.parameters.size != source.parameterCount)
				transformed.getOrPut(source.occurrence.document) { mutableSetOf() }.add(source.occurrence.path)
			if (source.constants.any { implementations[it]?.singleOrNull() !== surviving }) continue
			claims.getOrPut(surviving) { mutableListOf() }.add(source.occurrence)
		}
		// A replacement that claims multiple distinct source occurrences is not editable by either occurrence.
		for ((fn, candidates) in claims) candidates.distinct().singleOrNull()?.let { occurrence ->
			selected[fn] = occurrence
			// This vector is only a veto after source correspondence. An empty vector
			// is known; more than one surviving implementation is not.
			val key = occurrence.document to occurrence.path
			generatedIntArguments[key] = if (key in generatedIntArguments) null else generatedByFunction[fn].orEmpty()
			// A fresh ordinary argument may move into a plugin's inline wrapper.
			// Its own explicit parameter layout must still be the original one.
			if (occurrence.path !in transformed[occurrence.document].orEmpty())
				untransformedLambdas.add(occurrence.document to occurrence.path)
		}
		// A plugin can expand an in-place lambda before BIR exists. Each
		// surviving input constant belongs to its actual, unique IR body;
		// this edge says nothing about the other statements of the lambda.
		for ((constant, owners) in implementations) {
			val literal = constantSources[constant] ?: continue
			val body = owners.singleOrNull()?.let { selected[it] } ?: continue
			if (literal.document == body.document) literalOwners[literal] = body.path
		}
		// A plugin may move an original lambda into a new singleton's getter.
		// Follow only direct IR owners and the linked property. The default
		// storage can be added without rerunning a constructor or initializer.
		val moved = selected.entries.groupBy({ it.key.parent }, { it.value })
		for ((parent, entries) in moved) {
			val getter = parent as? IrSimpleFunction ?: continue
			val prop = getter.correspondingPropertySymbol?.owner ?: continue
			val owner = prop.parent as? IrClass ?: continue
			val field = prop.backingField ?: continue
			if (owner.kind != ClassKind.OBJECT || owner.attributeOwnerId in inputClasses ||
				getter.attributeOwnerId in inputFunctions || getter !== prop.getter || prop.setter != null ||
				field.correspondingPropertySymbol !== prop.symbol || field.initializer != null) continue
			val occurrence = entries.singleOrNull() ?: continue
			selected[getter] = occurrence.copy(role = "cache-getter")
			generatedStorage[field] = occurrence.copy(role = "cache-field")
		}
	}

	internal fun recordClassifier(declaration: org.jetbrains.kotlin.fir.declarations.FirRegularClass, id: String) {
		val psi = (declaration.source as? KtRealPsiSourceElement)?.psi ?: return
		callableOccurrences[psi]?.takeIf { it.role == "classifier" }?.let {
			edges += Edge(it, "declaration", birId = id)
		}
	}

	// This declaration can be a retained operand; it does not acquire an editable body.
	internal fun recordConstructor(ctor: IrConstructor, id: String?) {
		if (id != null) originalConstructors[ctor]?.let { edges += Edge(it, "declaration", birId = id) }
	}

	internal fun recordCell(variable: IrValueDeclaration, id: String) {
		valueOrigins[variable]?.let { edges += Edge(it.copy(role = "cell"), "cell", birId = id) }
	}

	internal fun recordStorage(field: IrField, id: String) {
		// Only the original, still-associated field is retained. A plugin-created
		// replacement does not inherit an edge from copied metadata or a similar initializer.
		originalPropertyStorage[field]?.let { (property, occurrence) ->
			if (property.backingField === field && field.correspondingPropertySymbol === property.symbol)
				edges += Edge(occurrence, "declaration", birId = id)
		}
		generatedStorage[field]?.let { edges += Edge(it, "declaration", birId = id) }
	}

	internal fun recordLifted(fn: IrSimpleFunction, id: String?) {
		val occurrence = selected[fn] ?: return
		if (id == null) return
		val creator = (fn.parent as? IrSimpleFunction)?.let { selected[it] }
		edges += Edge(occurrence.copy(role = "lifted"), "declaration", birId = id, environment = emptyList(),
			creatorPath = creator?.takeIf { it.document == occurrence.document }?.path)
	}

	internal fun record(fn: IrSimpleFunction, kind: String, id: String) {
		selected[fn]?.let { edges += Edge(it, kind, birId = id) }
	}

	internal fun recordClosure(fn: IrSimpleFunction, captureIds: List<String?>, values: List<IrValueDeclaration>,
		storage: List<String>, callables: List<Boolean>) {
		val creator = (fn.parent as? IrSimpleFunction)?.let { selected[it] }
		val occurrence: EditSourceOccurrence
		val environment: List<String>
		val source = selected[fn]
		if (source != null) {
			occurrence = source
			environment = values.mapNotNull { valueOrigins[it]?.path }
		} else {
			val parameters = generatedParameters(fn, values) ?: return
			if (creator == null) return
			occurrence = creator.copy(path = "${creator.path}/generated/${fn.origin.name}/${parameters.joinToString(",")}",
				role = "generated")
			environment = parameters.map { "${creator.path}/parameter/$it" }
		}
		val captures = captureIds.filterNotNull()
		if (captures.isNotEmpty() && captures.size == captureIds.size && captures.toSet().size == captures.size) {
			val descriptors = values.mapIndexed { index, value ->
				// An implicit upcast does not hide a directly selected callback.
				// A mutable binding still cannot prove which callback is stored now.
				val variable = value as? IrVariable
				val initializer = directLambda(variable?.initializer)
				Capture(storage[index], callables[index] || initializer != null,
					initializer?.takeIf { variable?.isVar == false }?.let { selected[it.function] }
					?.takeIf { it.document == occurrence.document }?.path)
			}
			edges += Edge(occurrence, "closure", captures = captures,
				creatorPath = creator?.takeIf { it.document == occurrence.document }?.path,
				environment = environment.takeIf { it.size == captures.size && it.toSet().size == it.size },
				storage = descriptors)
		}
	}

	private tailrec fun directLambda(initializer: IrExpression?): IrFunctionExpression? = when (initializer) {
		is IrFunctionExpression -> initializer
		is IrTypeOperatorCall -> if (initializer.operator == IrTypeOperator.IMPLICIT_CAST)
			directLambda(initializer.argument) else null
		else -> null
	}

	// A plugin can attach a callback directly to a surviving callable using
	// only its parameters. This is an implementation dependency, not an
	// editable source body. Duplicate roles are discarded by the image join.
	private fun generatedParameters(fn: IrSimpleFunction, values: List<IrValueDeclaration>): List<Int>? {
		if (fn.attributeOwnerId in inputFunctions || fn.fir() != null) return null
		val owner = fn.parent as? IrSimpleFunction ?: return null
		if (values.isEmpty()) return null
		return values.map {
			if (it !is IrValueParameter || it.parent !== owner) return null
			it.indexInParameters
		}
	}

	internal fun recordReferenceAdapter(reference: IrFunctionReference, id: String) {
		val occurrence = normalizedReferences[reference] ?: referenceOrigins[reference] ?: return
		referenceAdapters.getOrPut(occurrence) { mutableListOf() }.add(Edge(occurrence, "declaration", birId = id))
	}

	internal fun recordBoundReference(reference: IrFunctionReference, storage: String?) {
		val source = normalizedReferences[reference] ?: referenceOrigins[reference] ?: return
		if (storage == null) return
		referenceAdapters.getOrPut(source) { mutableListOf() }.add(Edge(source, "closure",
			captures = listOf(storage), environment = listOf("${source.path}/receiver"),
			storage = listOf(Capture("receiver", false, null))))
	}

	internal fun normalizeReference(original: IrRichFunctionReference, normalized: IrFunctionReference) {
		referenceOrigins[original]?.let { normalizedReferences[normalized] = it }
	}

	internal fun recordInlineCarrier(fn: IrSimpleFunction, carrier: BirInlineLambda) {
		selected[fn]?.let { nodes[carrier] = it }
	}

	internal fun recordConstant(constant: IrConst, output: BirConstant) {
		constantSources[constant.attributeOwnerId]?.let { nodes[output] = it }
	}

	internal fun editNodeAddresses(file: String): (BirValue, Long) -> Unit = { node, offset ->
		nodes[node]?.let {
			edges += Edge(it, if (node is BirConstant) "literal" else "inline-carrier", birFile = file, birOffset = offset)
		}
	}

	internal fun write(destination: File, files: List<EditBirOutput>) {
		require(documents.none { editOriginPathsOverlap(destination, File(it.path)) }) { "edit origins destination overlaps a source file" }
		val bir = files.sortedBy { it.name }
		val edgeOrder = compareBy<Edge>({ it.occurrence.document }, { it.occurrence.path }, { it.occurrence.role },
			{ it.birKind }, { it.birId }, { it.captures?.joinToString("/") }, { it.birFile }, { it.birOffset })
		val json = buildString {
			fun quoted(value: String) = TypeNodeJson.writeString(value, this)
			fun key(name: String, value: String) { quoted(name); append(':'); quoted(value) }
			fun <T> array(values: List<T>, item: (T) -> Unit) {
				append('[')
				values.forEachIndexed { index, value -> if (index > 0) append(','); item(value) }
				append(']')
			}
			var provedOrderedUses = 0
			append("{\"version\":2,\"birFiles\":")
			array(bir) { file -> append('{'); key("name", file.name); append(','); key("sha256", file.sha256); append('}') }
			append(",\"sourceChecksums\":")
			array(sourceChecksums.toList()) { (path, digest) ->
				append('{'); key("name", path); append(','); key("sha256", digest); append('}')
			}
			append(",\"documents\":")
			array(documents) { doc ->
				append('{'); key("path", doc.path); append(','); key("sha256", doc.sha256)
				append(','); key("syntaxSha256", doc.syntaxSha256); append(",\"literals\":")
				array(doc.literals) {
					append('{'); key("path", it.path); append(','); key("kind", it.kind); append(','); key("value", it.value)
					append(','); key("ownerPath", literalOwners[EditSourceOccurrence(doc.path, it.path, it.kind)] ?: it.ownerPath); append('}')
				}
				append(','); key("surfaceSha256", doc.surfaceWithTransformedBodies(transformed[doc.path].orEmpty()))
				append(",\"bodies\":")
				array(doc.bodies) {
					append('{'); key("ownerPath", it.ownerPath); append(','); key("sha256", it.sha256)
					it.syntax?.let { syntax ->
						append(",\"syntax\":{\"begin\":").append(syntax.begin).append(",\"end\":").append(syntax.end)
						syntax.value?.let { value ->
							append(",\"value\":{"); key("path", value.path)
							append(",\"begin\":").append(value.begin).append(",\"end\":").append(value.end)
							append(",\"explicit\":").append(value.explicit).append('}')
						}
						append('}')
					}
					val owner = doc.path to it.ownerPath
					if (it.independent && owner in untransformedLambdas && owner !in ineligibleLeafBodies)
						append(",\"independent\":true")
					if (owner in managedBodies) append(",\"managedState\":true")
					boundaryLines[owner]?.let { line -> append(",\"boundaryLine\":").append(line) }
					generatedIntArguments[owner]?.let { arguments ->
						append(",\"generatedIntArguments\":"); array(arguments) { argument -> append(argument) }
					}
					append('}')
				}
				append(",\"chunks\":"); array(doc.chunks) {
					append('{'); key("syntax", it.syntax)
					it.header?.let { header ->
						append(",\"header\":{"); key("shape", header.shape)
						append(','); key("ownerPath", header.ownerPath)
						append(','); key("contentPath", header.contentPath); append('}')
					}
					it.leaf?.let { leaf ->
						val owner = doc.path to leaf.ownerPath
						if (owner !in ineligibleLeafBodies) {
							append(",\"leaf\":{"); key("ownerPath", leaf.ownerPath)
							append(",\"direct\":").append(owner in untransformedLambdas).append('}')
						}
					}
					append('}')
				}
				append(",\"blocks\":")
				array(doc.blocks) {
					append('{'); key("path", it.path); append(','); key("ownerPath", it.ownerPath)
					append(",\"begin\":").append(it.begin).append(",\"end\":").append(it.end).append('}')
				}
				append(",\"statements\":")
				array(doc.statements) {
					append('{'); key("path", it.path); append(','); key("ownerPath", it.ownerPath)
					append(",\"begin\":").append(it.begin).append(",\"end\":").append(it.end)
					it.span?.let { point ->
						append(",\"span\":{\"line\":").append(point.line).append(",\"column\":").append(point.column)
						append(",\"endLine\":").append(point.endLine).append(",\"endColumn\":").append(point.endColumn).append('}')
					}
					it.call?.let { call -> append(','); key("call", call) }
					it.initializer?.let { initializer -> append(','); key("initializer", initializer) }
					append('}')
				}
				append(",\"operands\":"); array(doc.operands) { operand ->
					append('{'); key("path", operand.path); append(','); key("ownerPath", operand.ownerPath)
					append(",\"begin\":").append(operand.begin).append(",\"end\":").append(operand.end)
					append(",\"contract\":")
					if (operand.contract == null) append("null") else quoted(operand.contract)
					operand.read?.let { read -> append(','); key("read", read) }
					operand.callPath?.let { callPath -> append(','); key("callPath", callPath) }
					operand.lambdaPath?.let { lambda ->
						append(','); key("lambdaPath", lambda)
						if ((doc.path to lambda) in untransformedLambdas) append(",\"directLambda\":true")
					}
					append('}')
				}
				doc.orderedRegions?.let { proof ->
					append(",\"orderedRegions\":{"); key("surrounding", proof.surrounding)
					append(",\"regions\":"); array(proof.regions) { region ->
						append('{'); key("owner", region.owner); append(','); key("exact", region.exact)
						val members = region.members?.mapNotNull { member ->
							callableOccurrences[member.target]?.takeIf { it.role == "classifier" }?.let { member.key to it }
						}
						if (members != null && members.size == region.members?.size &&
							members.map { it.first }.toSet().size == members.size &&
							members.map { it.second }.toSet().size == members.size &&
							(doc.path to region.owner) in untransformedLambdas) {
							provedOrderedUses++
							append(",\"members\":"); array(members) { (item, target) ->
								append('{'); key("key", item); append(','); key("document", target.document)
								append(','); key("declaration", target.path); append('}')
							}
						}
						append('}')
					}
					append('}')
				}
				append('}')
			}
			if (provedOrderedUses != orderedUseCount) append(",\"hasUnprovedOrderedUses\":true")
			append(",\"origins\":")
			val uniqueEdges = edges + referenceAdapters.values.mapNotNull { it.singleOrNull() }
			array(uniqueEdges.sortedWith(edgeOrder)) { edge ->
				append('{'); key("document", edge.occurrence.document); append(','); key("path", edge.occurrence.path)
				append(','); key("role", edge.occurrence.role); append(','); key("birKind", edge.birKind)
				edge.birId?.let { append(','); key("birId", it) }
				edge.creatorPath?.let { append(','); key("creatorPath", it) }
				edge.captures?.let { append(",\"captures\":"); array(it, ::quoted) }
				edge.environment?.let { append(",\"environment\":"); array(it, ::quoted) }
				edge.storage?.let {
					append(",\"storage\":"); array(it) { capture ->
						append('{'); key("kind", capture.kind)
						if (capture.callable) append(",\"callable\":true")
						capture.initializer?.let { value -> append(','); key("initializer", value) }
						append('}')
					}
				}
				edge.birFile?.let { append(','); key("birFile", it) }
				edge.birOffset?.let { append(",\"birOffset\":").append(it) }
				append('}')
			}
			append("}\n")
		}
		val parent = Files.createDirectories(destination.toPath().parent)
		val pending = Files.createTempFile(parent, ".dotkt-edit-origins-", ".json")
		try {
			Files.writeString(pending, json)
			Files.move(pending, destination.toPath(), StandardCopyOption.ATOMIC_MOVE, StandardCopyOption.REPLACE_EXISTING)
		} finally {
			Files.deleteIfExists(pending)
		}
	}
}
