package kotc.backend

import org.jetbrains.kotlin.com.intellij.lang.ASTNode
import org.jetbrains.kotlin.com.intellij.psi.PsiElement
import org.jetbrains.kotlin.lexer.KtTokens
import org.jetbrains.kotlin.psi.KtAnnotationEntry
import org.jetbrains.kotlin.psi.KtBlockExpression
import org.jetbrains.kotlin.psi.KtCallExpression
import org.jetbrains.kotlin.psi.KtCallableReferenceExpression
import org.jetbrains.kotlin.psi.KtClassOrObject
import org.jetbrains.kotlin.psi.KtConstantExpression
import org.jetbrains.kotlin.psi.KtConstructor
import org.jetbrains.kotlin.psi.KtDeclaration
import org.jetbrains.kotlin.psi.KtDeclarationWithBody
import org.jetbrains.kotlin.psi.KtDotQualifiedExpression
import org.jetbrains.kotlin.psi.KtExpression
import org.jetbrains.kotlin.psi.KtFile
import org.jetbrains.kotlin.psi.KtFunctionLiteral
import org.jetbrains.kotlin.psi.KtLambdaExpression
import org.jetbrains.kotlin.psi.KtNameReferenceExpression
import org.jetbrains.kotlin.psi.KtNamedFunction
import org.jetbrains.kotlin.psi.KtParameter
import org.jetbrains.kotlin.psi.KtProperty
import org.jetbrains.kotlin.psi.KtPropertyAccessor
import org.jetbrains.kotlin.psi.KtReturnExpression
import org.jetbrains.kotlin.psi.KtValueArgument
import org.jetbrains.kotlin.psi.KtValueArgumentList
import java.security.MessageDigest

internal data class EditSourceOccurrence(val document: String, val path: String, val role: String)
internal data class EditSourceLiteral(val path: String, val kind: String, val value: String, val ownerPath: String)
internal data class EditSourceBody(val ownerPath: String, val sha256: String, val structure: String, val independent: Boolean,
	val syntax: EditBodySyntax?)
internal data class EditBodySyntax(val begin: Int, val end: Int, val value: EditReturnedValue?)
internal data class EditReturnedValue(val path: String, val begin: Int, val end: Int, val explicit: Boolean)
internal data class EditBlock(val path: String, val ownerPath: String, val begin: Int, val end: Int)
internal data class EditSourceSpan(val line: Int, val column: Int, val endLine: Int, val endColumn: Int)
internal data class EditStatement(val path: String, val ownerPath: String, val begin: Int, val end: Int,
	val call: String? = null, val initializer: String? = null, val span: EditSourceSpan? = null)
internal data class EditCallHeader(val shape: String, val ownerPath: String, val contentPath: String)
internal data class EditLeaf(val ownerPath: String)
internal data class EditChunk(val syntax: String, val header: EditCallHeader?, val leaf: EditLeaf? = null)
internal data class EditValueOperand(val path: String, val ownerPath: String, val lambdaPath: String?,
	val callPath: String?, val begin: Int, val end: Int, val contract: String? = null, val read: String? = null)
private data class ArgumentList(val range: IntRange, val owner: String, val content: KtFunctionLiteral)
private data class OperandRange(val begin: Int, val path: String, val owner: String, val lambda: KtFunctionLiteral?,
	val callPath: String?) {
	var end = begin
}
internal data class EditSourceDocument(val path: String, val sha256: String, val syntaxSha256: String,
	val literals: List<EditSourceLiteral>, val surfaceSha256: String, val bodies: List<EditSourceBody>,
	val chunks: List<EditChunk>, val blocks: List<EditBlock>, val statements: List<EditStatement>, val operands: List<EditValueOperand>,
	val orderedRegions: EditOrderedRegionsSyntax? = null)
internal data class EditOrderedRegionsSyntax(val surrounding: String, val regions: List<EditOrderedRegionSyntax>)
internal data class EditOrderedRegionSyntax(val owner: String, val exact: String, val members: List<OrderedEditMemberSyntax>?)

private class EditBodyRange(val owner: String, val start: Int, val syntaxStart: Int? = null,
	val returnedExpression: KtExpression? = null, val explicitReturn: Boolean = false) {
	var end = start
	var independent = false
	var returnedValue: EditReturnedValue? = null
	val nestedBodies = mutableListOf<IntRange>()
	val range: IntRange get() = start until end
}

private val numberTypes = setOf("Byte", "Short", "Int", "Long", "Float", "Double", "UByte", "UShort", "UInt", "ULong")
	.mapTo(mutableSetOf()) { "kotlin/$it" }

private fun sha256(text: String) = MessageDigest.getInstance("SHA-256").digest(text.toByteArray()).toHexString()

// A plugin introducing hidden parameters can attach state to otherwise
// ordinary invocations. Require statement correspondence for structural
// edits to those bodies, not just when a new lambda is visible in source.
internal fun EditSourceDocument.surfaceWithTransformedBodies(owners: Set<String>): String {
	if (owners.isEmpty()) return surfaceSha256
	return sha256(buildString {
		append(surfaceSha256)
		for (body in bodies) if (body.ownerPath in owners)
			append(':').append(body.ownerPath).append(':').append(body.structure)
	})
}

/** A same-shape position is a correspondence only within documents that pass the whole shape check. */
internal fun editOriginSyntax(
	file: KtFile,
	path: String,
	numericType: (KtConstantExpression) -> String?,
	literalAt: (PsiElement, EditSourceLiteral) -> Unit = { _, _ -> },
	directRead: (KtExpression) -> Boolean = { false },
	valueArgumentRead: (KtExpression) -> Boolean = { false },
	parameterAt: (KtParameter, EditSourceOccurrence) -> Unit = { _, _ -> },
	operandAt: (String, KtExpression) -> Unit = { _, _ -> },
	statementCallsAt: (String, KtCallExpression?, KtCallExpression?) -> Unit = { _, _, _ -> },
	graphLibrary: Boolean = false,
	orderedRegionAt: (KtFunctionLiteral) -> OrderedEditRegistration? = { null },
	occurrenceAt: (PsiElement, EditSourceOccurrence) -> Unit,
): EditSourceDocument {
	val literals = mutableListOf<EditSourceLiteral>()
	val bodyRanges = mutableListOf<EditBodyRange>()
	val editableRanges = mutableListOf<IntRange>()
	val arguments = mutableListOf<ArgumentList>()
	val functionPaths = mutableMapOf<KtFunctionLiteral, String>()
	val operands = mutableListOf<OperandRange>()
	val values = mutableMapOf<Int, String>()
	var boundaries = 0
	var nestedDeclarations = 0
	var callableReferences = 0
	val statements = mutableListOf<EditStatement>()
	val lineStarts = buildList {
		add(0)
		file.text.forEachIndexed { index, char -> if (char == '\n') add(index + 1) }
	}
	fun span(psi: PsiElement): EditSourceSpan {
		val range = psi.textRange
		fun lineAt(offset: Int): Int = lineStarts.binarySearch(offset).let { if (it >= 0) it else -it - 2 }
		val line = lineAt(range.startOffset)
		val endLine = lineAt(range.endOffset)
		return EditSourceSpan(line + 1, range.startOffset - lineStarts[line] + 1,
			endLine + 1, range.endOffset - lineStarts[endLine] + 1)
	}
	val regionBodies = mutableListOf<Pair<EditBodyRange, OrderedEditRegistration>>()
	val statementCalls = java.util.IdentityHashMap<KtCallExpression, String>()
	val blocks = mutableListOf<EditBlock>()
	val leafInteriors = mutableMapOf<IntRange, String>()
	val returnValues = mutableListOf<IntRange>()
	val shape = buildString {
		// Length framing keeps token boundaries unambiguous even in quoted and raw string text.
		fun part(text: String) { append(text.length).append(':').append(text) }
		fun visit(node: ASTNode, occurrencePath: String, owner: EditSourceOccurrence?, blocked: Boolean,
			editable: Boolean, enclosingBody: EditBodyRange?, insideOperand: Boolean = false, ownBody: Boolean = false) {
			val psi = node.psi
			val nodeStart = length
			val role = when (psi) {
				is KtNamedFunction, is KtFunctionLiteral -> "body"
				is KtPropertyAccessor -> if (psi.isGetter) "getter" else "setter"
				else -> null
			}
			val callable = role?.let { EditSourceOccurrence(path, occurrencePath, it) }
			val reference = (psi as? KtCallableReferenceExpression)
				?.takeIf { editable && !blocked }
			// A qualified reference supplies a retained occurrence, not an editable
			// body: changing its receiver can change what existing delegates capture.
			val frozenReference = reference?.receiverExpression != null
			val referenceBody = reference?.takeUnless { frozenReference }?.let { EditBodyRange(occurrencePath, length) }
			if (psi is KtDeclaration || reference != null) boundaries++
			if (callable != null || reference != null || psi is KtClassOrObject) nestedDeclarations++
			if (psi is KtCallableReferenceExpression) callableReferences++
			if (callable != null) occurrenceAt(psi, callable)
			if (psi is KtFunctionLiteral) functionPaths[psi] = occurrencePath
			if (psi is KtClassOrObject)
				occurrenceAt(psi, EditSourceOccurrence(path, occurrencePath, "classifier"))
			if (psi is KtConstructor<*>)
				occurrenceAt(psi, EditSourceOccurrence(path, occurrencePath, "constructor"))
			if (psi is KtParameter) {
				parameterAt(psi, EditSourceOccurrence(path, occurrencePath, "parameter"))
				if (psi.hasValOrVar()) occurrenceAt(psi, EditSourceOccurrence(path, occurrencePath, "property-field"))
			}
			if (psi is KtProperty)
				occurrenceAt(psi, EditSourceOccurrence(path, occurrencePath, if (psi.isLocal) "local" else "property-field"))
			if (reference != null)
				occurrenceAt(reference, EditSourceOccurrence(path, occurrencePath, "callable-reference"))
			part(node.elementType.toString())
			val block = psi is KtBlockExpression
			if (node.firstChildNode == null && !block) {
				val kind = if (blocked || owner == null) null else when (node.elementType) {
					KtTokens.REGULAR_STRING_PART -> "string-part"
					KtTokens.INTEGER_LITERAL, KtTokens.FLOAT_LITERAL -> (psi.parent as? KtConstantExpression)
						?.let(numericType)?.takeIf { it in numberTypes }
					else -> null
				}
				if (kind == null) { append('T'); part(node.text) }
				else {
					values[length] = node.text
					append('L'); part(kind)
					val literal = EditSourceLiteral(occurrencePath, kind, node.text, checkNotNull(owner).path)
					literals += literal
					literalAt(psi, literal)
				}
			} else {
				append('[')
				val statementBlock = block && owner != null && editable && !blocked
				val leafStatement = (psi as? KtBlockExpression)
					?.takeIf { statementBlock && ownBody && (it.parent as? KtFunctionLiteral)?.bodyExpression === it }
					?.statements?.singleOrNull()?.takeUnless { it is KtDeclaration }
				var leafRange: IntRange? = null
				var interiorStart = length
				var interiorEnd: Int? = null
				// Only a separator already parsed as a direct block child is trivia.
				// Otherwise a separator could hide one of two possible statement runs.
				val children = generateSequence(node.firstChildNode) { it.treeNext }
					.filterNot { it.elementType in KtTokens.WHITE_SPACE_OR_COMMENT_BIT_SET ||
						block && it.elementType == KtTokens.SEMICOLON }
				val declarationBody = when (psi) {
					is KtNamedFunction -> psi
					is KtPropertyAccessor -> psi
					else -> null
				}
				val equalsNode = declarationBody?.equalsToken?.node
				var equalsStart: Int? = null
				children.forEachIndexed { index, child ->
					val inBody = psi is KtDeclarationWithBody && callable != null && child.psi === psi.bodyExpression
					val childBlocked = blocked || frozenReference || when (psi) {
						is KtAnnotationEntry -> true
						// An inline body can affect callers whose source did not change.
						// Only a producer compiled together with all its consumers may edit it.
						is KtNamedFunction -> !inBody || (!graphLibrary && psi.hasModifier(KtTokens.INLINE_KEYWORD)) ||
							psi.hasModifier(KtTokens.SUSPEND_KEYWORD)
						is KtFunctionLiteral -> !inBody
						is KtPropertyAccessor -> !inBody || psi.hasModifier(KtTokens.INLINE_KEYWORD) ||
							psi.property.hasModifier(KtTokens.INLINE_KEYWORD)
						is KtClassOrObject -> child.psi !== psi.body
						is KtProperty -> child.psi !is KtPropertyAccessor && !(psi.isLocal && child.psi === psi.initializer)
						is KtDeclaration -> true
						else -> false
					}
					val start = length
					if (child === equalsNode) equalsStart = start
					val prior = boundaries
					val declarations = nestedDeclarations
					val references = callableReferences
					val childEditable = !childBlocked && if (inBody) !(psi is KtNamedFunction && psi.isLocal) else editable
					val nestedBody = if (!inBody) null else if (childEditable && declarationBody != null) {
						val body = child.psi as KtExpression
						val explicit = body is KtBlockExpression
						// Only this declaration's direct, unconditional return is a body envelope.
						val value = if (body is KtBlockExpression) (body.statements.singleOrNull() as? KtReturnExpression)
							?.takeIf { it.getTargetLabel() == null }?.returnedExpression else body
						EditBodyRange(occurrencePath, start, if (explicit) start else equalsStart, value, explicit)
					} else EditBodyRange(occurrencePath, start)
					val childPath = "$occurrencePath/$index"
					if (statementBlock && ownBody) {
						// These links belong only to this body's immediate statements, not
						// a call in an argument, loop, or branch of a statement.
						val call = (child.psi as? KtDotQualifiedExpression)?.selectorExpression as? KtCallExpression
							?: child.psi as? KtCallExpression
						val initializer = (child.psi as? KtProperty)
							?.takeIf { it.isLocal && !it.isVar && !it.hasDelegate() }?.initializer as? KtCallExpression
						if (call != null) statementCalls[call] = childPath
						if (call != null || initializer != null) statementCallsAt(childPath, call, initializer)
					}
					val argumentCall = (psi as? KtValueArgument)?.let { (it.parent as? KtValueArgumentList)?.parent as? KtCallExpression }
					val operand = if (!insideOperand && childEditable && owner != null && psi is KtValueArgument && argumentCall != null &&
							psi.getSpreadElement() == null && child.psi === psi.getArgumentExpression()) {
						val expression = psi.getArgumentExpression()!!
						val lambda = (expression as? KtLambdaExpression)?.functionLiteral
						if (lambda != null || expression is KtNameReferenceExpression && valueArgumentRead(expression)) {
							operandAt(childPath, expression)
							OperandRange(start, childPath, owner.path, lambda, statementCalls[argumentCall]).also { operands += it }
						} else null
					} else null
					visit(child, childPath, if (inBody) callable else owner, childBlocked,
						childEditable, nestedBody ?: enclosingBody, insideOperand || operand != null, ownBody = inBody)
					if (operand != null) operand.end = length
					if (child.psi === leafStatement && prior == boundaries && references == callableReferences)
						leafRange = start until length
					if (statementBlock) {
						when (child.elementType) {
							KtTokens.LBRACE -> interiorStart = length
							KtTokens.RBRACE -> interiorEnd = start
							else -> if (child.psi is KtExpression)
								statements += EditStatement(childPath, checkNotNull(owner).path, start, length, span = span(child.psi))
						}
					}
					// A leaf implementation can replace its own locals (including
					// catch parameters). Keep the lexical scopes enclosing any
					// nested declaration: a live closure can capture those locals.
					val leafBody = inBody && declarations == nestedDeclarations
					if (childEditable && child.psi is KtExpression && (leafBody || prior == boundaries) &&
						(reference == null || child.psi === reference.callableReference)) {
						editableRanges += start until length
					}
					if (childEditable && owner != null && psi is KtCallExpression && child.psi === psi.valueArgumentList) {
						// Only shrink/extend the operands of a direct argument call.
						// A nested invocation (including through an alias) can acquire
						// state even when it declares no lambda at this call site.
						val argument = psi.parent as? KtValueArgument
						val outer = argument?.parent?.parent as? KtCallExpression
						val content = outer?.lambdaArguments?.singleOrNull()?.getLambdaExpression()?.functionLiteral
						if (content != null && psi.valueArguments.isNotEmpty() && psi.valueArguments.all { item ->
								!item.isNamed() && item.getSpreadElement() == null &&
									item.getArgumentExpression()?.let { it is KtConstantExpression || directRead(it) } == true
							}) arguments += ArgumentList(start until length, owner.path, content)
					}
					if (nestedBody != null) {
						nestedBody.independent = leafBody && childEditable && references == callableReferences
						if (nestedBody.independent && child.psi !is KtBlockExpression)
							leafInteriors[start until length] = nestedBody.owner
						nestedBody.end = length
						enclosingBody?.nestedBodies?.add(nestedBody.range)
						if (childEditable) bodyRanges += nestedBody
						if (psi is KtFunctionLiteral) orderedRegionAt(psi)?.let { regionBodies += nestedBody to it }
					}
				}
				// Preserve the interior cut even if a block has no statements.
				// A lambda's block can be empty and leave both braces to its parent.
				if (statementBlock) {
					val end = interiorEnd ?: length
					blocks += EditBlock(occurrencePath, checkNotNull(owner).path, interiorStart, end)
					val interior = interiorStart until end
					if (leafRange == interior) leafInteriors[interior] = checkNotNull(owner).path
				}
				append(']')
			}
			// A retained return must have the same chunk boundaries before and
			// after another statement is inserted beside it. Only a sole return
			// is evidence for replacing the declaration's body envelope.
			if (editable && psi is KtExpression) {
				val statement = psi.parent as? KtReturnExpression
				if (statement?.returnedExpression === psi && statement.getTargetLabel() == null &&
					(statement.parent as? KtBlockExpression)?.parent is KtDeclarationWithBody)
					returnValues += nodeStart until length
			}
			if (enclosingBody != null && psi === enclosingBody.returnedExpression)
				enclosingBody.returnedValue = EditReturnedValue(occurrencePath, nodeStart, length, enclosingBody.explicitReturn)
			// The adapter has its own declaration and may need replacing together with
			// the caller. Unlike a nested callable body, its expression belongs to both.
			if (referenceBody != null) {
				referenceBody.end = length
				bodyRanges += referenceBody
			}
		}
		visit(file.node, "0", null, false, false, null)
	}
	fun mask(begin: Int, end: Int, ranges: List<IntRange>) = buildString {
		var previous = begin
		for (range in ranges.sortedWith(compareBy<IntRange>({ it.first }, { -it.last }))) {
			if (range.first < previous) continue // nested inside an already masked expression
			append(shape, previous, range.first)
			append("<expression>")
			previous = range.last + 1
		}
		append(shape, previous, end)
	}
	val byOwner = arguments.groupBy { it.owner }
	val bodies = bodyRanges.map { body ->
		val exact = sha256(mask(body.start, body.end, body.nestedBodies))
		val lists = byOwner[body.owner]
		val structure = if (lists == null) exact else
			sha256(mask(body.start, body.end, body.nestedBodies + lists.map { it.range }))
		EditSourceBody(body.owner, exact, structure, body.independent,
			body.syntaxStart?.let { EditBodySyntax(it, body.end, body.returnedValue) })
	}
	check(bodies.map { it.ownerPath }.distinct().size == bodies.size)
	// Partition the syntax once at the recorded region boundaries. A range refers to
	// chunks of this exact syntax tree, never character offsets in another file.
	val cuts = java.util.TreeSet(listOf(0, shape.length))
	returnValues.forEach { cuts.add(it.first); cuts.add(it.last + 1) }
	bodies.mapNotNull { it.syntax }.forEach { syntax ->
		cuts.add(syntax.begin); cuts.add(syntax.end)
		syntax.value?.let { cuts.add(it.begin); cuts.add(it.end) }
	}
	blocks.forEach { cuts.add(it.begin); cuts.add(it.end) }
	// An argument list already selected as the header of a content scope
	// is one unit. Its simple reads are not independently editable slots.
	val slots = operands.filterNot { operand ->
		arguments.any { operand.begin in it.range && operand.end <= it.range.last + 1 } ||
			leafInteriors.keys.any { operand.begin in it && operand.end <= it.last + 1 }
	}
	leafInteriors.keys.forEach { cuts.add(it.first); cuts.add(it.last + 1) }
	slots.forEach { cuts.add(it.begin); cuts.add(it.end) }
	statements.forEach { cuts.add(it.begin); cuts.add(it.end) }
	val ordinals = cuts.withIndex().associate { it.value to it.index }
	// String/number values are compared only through the selected literal
	// origins. Structural boundaries do not depend on value equality.
	val byChunk = arguments.groupBy { cuts.floor(it.range.first) }
	val chunks = cuts.zipWithNext { a, b ->
		val lists = byChunk[a].orEmpty().filter { it.range.last < b }
		val header = lists.map { it.content }.distinct().singleOrNull()?.let { content ->
			functionPaths[content]?.let { EditCallHeader(sha256(mask(a, b, lists.map { it.range })), lists.first().owner, it) }
		}
		val syntax = sha256(shape.substring(a, b))
		EditChunk(syntax, header, leafInteriors[a until b]?.let { EditLeaf(it) })
	}
	val valueOperands = slots.map { operand ->
		EditValueOperand(operand.path, operand.owner, operand.lambda?.let(functionPaths::getValue), operand.callPath,
			ordinals.getValue(operand.begin), ordinals.getValue(operand.end))
	}
	fun exact(begin: Int, end: Int, exclude: List<IntRange>) = sha256(buildString {
		val syntax = mask(begin, end, exclude)
		append(syntax.length).append(':').append(syntax)
		for ((offset, value) in values.entries.sortedBy { it.key })
			if (offset in begin until end && exclude.none { offset in it })
				append(value.length).append(':').append(value)
	})
	val orderedRegions = if (regionBodies.isEmpty()) null else EditOrderedRegionsSyntax(
		exact(0, shape.length, regionBodies.map { it.first.range }),
		regionBodies.sortedBy { it.first.start }.map { (body, registration) ->
			EditOrderedRegionSyntax(body.owner, exact(body.start, body.end, emptyList()), registration.members)
		})
	return EditSourceDocument(path, sha256(file.text), sha256(shape), literals,
		sha256(mask(0, shape.length, editableRanges)), bodies.map { body -> body.copy(syntax = body.syntax?.let { syntax ->
			syntax.copy(begin = ordinals.getValue(syntax.begin), end = ordinals.getValue(syntax.end), value = syntax.value?.let {
				it.copy(begin = ordinals.getValue(it.begin), end = ordinals.getValue(it.end))
			})
		}) }, chunks, blocks.map {
			it.copy(begin = ordinals.getValue(it.begin), end = ordinals.getValue(it.end))
		}, statements.map {
			it.copy(begin = ordinals.getValue(it.begin), end = ordinals.getValue(it.end))
		}, valueOperands, orderedRegions)
}
