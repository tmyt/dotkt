package kotc.backend

import org.jetbrains.kotlin.com.intellij.lang.ASTNode
import org.jetbrains.kotlin.com.intellij.psi.PsiElement
import org.jetbrains.kotlin.lexer.KtTokens
import org.jetbrains.kotlin.psi.KtAnnotationEntry
import org.jetbrains.kotlin.psi.KtClassOrObject
import org.jetbrains.kotlin.psi.KtConstantExpression
import org.jetbrains.kotlin.psi.KtDeclaration
import org.jetbrains.kotlin.psi.KtDeclarationWithBody
import org.jetbrains.kotlin.psi.KtFile
import org.jetbrains.kotlin.psi.KtFunctionLiteral
import org.jetbrains.kotlin.psi.KtNamedFunction
import org.jetbrains.kotlin.psi.KtProperty
import org.jetbrains.kotlin.psi.KtPropertyAccessor
import java.security.MessageDigest

internal data class EditSourceOccurrence(val document: String, val path: String, val role: String)
internal data class EditSourceLiteral(val path: String, val kind: String, val value: String, val ownerPath: String)
internal data class EditSourceBody(val ownerPath: String, val sha256: String)
internal data class EditSourceDocument(val path: String, val sha256: String, val syntaxSha256: String,
	val literals: List<EditSourceLiteral>, val surfaceSha256: String, val bodies: List<EditSourceBody>)

private val numberTypes = setOf("Byte", "Short", "Int", "Long", "Float", "Double", "UByte", "UShort", "UInt", "ULong")
	.mapTo(mutableSetOf()) { "kotlin/$it" }

/** A same-shape position is a correspondence only within documents that pass the whole shape check. */
internal fun editOriginSyntax(
	file: KtFile,
	path: String,
	numericType: (KtConstantExpression) -> String?,
	literalAt: (PsiElement, EditSourceLiteral) -> Unit = { _, _ -> },
	callableAt: (PsiElement, EditSourceOccurrence) -> Unit,
): EditSourceDocument {
	val literals = mutableListOf<EditSourceLiteral>()
	fun sha256(text: String) = MessageDigest.getInstance("SHA-256").digest(text.toByteArray()).toHexString()
	val bodies = mutableListOf<EditSourceBody>()
	val ranges = mutableListOf<IntRange>()
	var boundaries = 0
	val shape = buildString {
		// Length framing keeps token boundaries unambiguous even in quoted and raw string text.
		fun part(text: String) { append(text.length).append(':').append(text) }
		fun visit(node: ASTNode, occurrencePath: String, owner: EditSourceOccurrence?, blocked: Boolean) {
			val psi = node.psi
			val role = when (psi) {
				is KtNamedFunction, is KtFunctionLiteral -> "body"
				is KtPropertyAccessor -> if (psi.isGetter) "getter" else "setter"
				else -> null
			}
			val callable = role?.let { EditSourceOccurrence(path, occurrencePath, it) }
			if (callable != null || psi is KtClassOrObject) boundaries++
			if (callable != null) callableAt(psi, callable)
			part(node.elementType.toString())
			if (node.firstChildNode == null) {
				val kind = if (blocked || owner == null) null else when (node.elementType) {
					KtTokens.REGULAR_STRING_PART -> "string-part"
					KtTokens.INTEGER_LITERAL, KtTokens.FLOAT_LITERAL -> (psi.parent as? KtConstantExpression)
						?.let(numericType)?.takeIf { it in numberTypes }
					else -> null
				}
				if (kind == null) { append('T'); part(node.text) }
				else {
					append('L'); part(kind)
					val literal = EditSourceLiteral(occurrencePath, kind, node.text, checkNotNull(owner).path)
					literals += literal
					literalAt(psi, literal)
				}
			} else {
				append('[')
				val children = generateSequence(node.firstChildNode) { it.treeNext }
					.filterNot { it.elementType in KtTokens.WHITE_SPACE_OR_COMMENT_BIT_SET }
				children.forEachIndexed { index, child ->
					val inBody = psi is KtDeclarationWithBody && callable != null && child.psi === psi.bodyExpression
					val childBlocked = blocked || when (psi) {
						is KtAnnotationEntry -> true
						is KtNamedFunction -> !inBody || psi.hasModifier(KtTokens.INLINE_KEYWORD) || psi.hasModifier(KtTokens.SUSPEND_KEYWORD)
						is KtFunctionLiteral -> !inBody
						is KtPropertyAccessor -> !inBody || psi.hasModifier(KtTokens.INLINE_KEYWORD) ||
							psi.property.hasModifier(KtTokens.INLINE_KEYWORD)
						is KtClassOrObject -> child.psi !== psi.body
						is KtProperty -> child.psi !is KtPropertyAccessor && !(psi.isLocal && child.psi === psi.initializer)
						is KtDeclaration -> true
						else -> false
					}
					val start = length
					val prior = boundaries
					visit(child, "$occurrencePath/$index", if (inBody) callable else owner, childBlocked)
					// Only omit leaf bodies. The complete lexical surroundings of each
					// retained callable, its signature and its siblings must still match.
					// Lifted local functions can have hidden parameters, without
					// the capture links available on closure invocations.
					if (inBody && !childBlocked && prior == boundaries && !(psi is KtNamedFunction && psi.isLocal)) {
						ranges += start until length
						// A structural edit in a sibling must not promote a
						// literal-only change here to a whole-body replacement.
						bodies += EditSourceBody(occurrencePath, sha256(substring(start)))
					}
				}
				append(']')
			}
		}
		visit(file.node, "0", null, false)
	}
	val surface = buildString {
		var previous = 0
		for (range in ranges) {
			append(shape, previous, range.first)
			append("<body>")
			previous = range.last + 1
		}
		append(shape, previous, shape.length)
	}
	return EditSourceDocument(path, sha256(file.text), sha256(shape), literals, sha256(surface), bodies)
}
