@file:OptIn(org.jetbrains.kotlin.K1Deprecation::class, org.jetbrains.kotlin.CoreEnvironmentDeprecation::class,
	org.jetbrains.kotlin.compiler.plugin.ExperimentalCompilerApi::class)

package kotc.backend

import org.jetbrains.kotlin.cli.jvm.compiler.EnvironmentConfigFiles
import org.jetbrains.kotlin.cli.jvm.compiler.KotlinCoreEnvironment
import org.jetbrains.kotlin.cli.extensionsStorage
import org.jetbrains.kotlin.com.intellij.openapi.util.Disposer
import org.jetbrains.kotlin.compiler.plugin.CompilerPluginRegistrar
import org.jetbrains.kotlin.config.CompilerConfiguration
import org.jetbrains.kotlin.psi.KtConstantExpression
import org.jetbrains.kotlin.psi.KtPsiFactory
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNotEquals

class EditOriginSyntaxTest {
	@Test
	fun typedLiteralEditsMaintainDistinctSiblingOccurrences() = inEnvironment { factory ->
		val base = """
			private fun sample(n: Int) {
			    val a = { "Left: ${'$'}n" }
			    val b = { "Right: ${'$'}n" }
			    fun local() = 2
			}
		""".trimIndent()
		val edit = base.replace("Left:", "The left side has value:").replace(" 2", " 17")
		val a = shape(factory, base)
		val b = shape(factory, "/** Extra documentation */\n" + edit.replace("val b", "/* trivia */ val b"))

		assertEquals(a.document.syntaxSha256, b.document.syntaxSha256)
		assertNotEquals(a.document.sha256, b.document.sha256)
		assertEquals(a.occurrences, b.occurrences)
		assertEquals(listOf("Left: ", "Right: ", "2"), a.document.literals.map { it.value })
		assertEquals(listOf("The left side has value: ", "Right: ", "17"), b.document.literals.map { it.value })
		assertEquals(3, a.document.literals.map { it.ownerPath }.distinct().size)
		assertEquals(a.document.literals.map { it.ownerPath }, b.document.literals.map { it.ownerPath })
		assertEquals("kotlin/Int", b.document.literals.last().kind)
	}

	@Test
	fun offsetsAndLiteralValuesDoNotHideAnImmutableSyntaxChange() = inEnvironment { factory ->
		val base = """
			val settings = "fixed"
			class Box(x: Int = 1) {
			    init { val x = 3 }
			    val member: String get() = "body"
			    inline fun carry() = 4
			    inline val tag get() = "inline property"
			    val item inline get() = "inline getter"
			    suspend fun suspendHere() = 5
			    fun test(x: Int = 6) = if (x == 7) "value" else "no"
			}
		""".trimIndent()
		val a = shape(factory, base)
		assertEquals(listOf("body", "7", "value", "no"), a.document.literals.map { it.value })
		for ((before, after) in listOf(
			"fixed" to "changed", "= 1" to "= 11", "= 3" to "= 13", "= 4" to "= 14", "= 5" to "= 15",
			"inline property" to "changed", "inline getter" to "changed",
			"= 6" to "= 16", "inline fun" to "public fun", "x == 7" to "x >= 7", "x == 7" to "x == 7 + 1",
			"\"value\"" to "\"\"", "\"value\"" to "\"value: ${'$'}x\"", "fun test" to "fun renamed",
		)) assertNotEquals(a.document.syntaxSha256, shape(factory, base.replace(before, after)).document.syntaxSha256, before)
		assertNotEquals(a.document.syntaxSha256, shape(factory, base) { "kotlin/Long" }.document.syntaxSha256)
		assertNotEquals(a.document.syntaxSha256, shape(factory, base) { null }.document.syntaxSha256)
	}

	@Test
	fun structuralEditKeepsNestedBodiesAndLexicalDeclarationsSeparate() = inEnvironment { factory ->
		val source = """
			fun counter(start: Int): () -> Int {
			    val state = intArrayOf(start)
			    val callback = { state[0] + 1 }
			    val sibling = { "before" }
			    return callback
			}
		""".trimIndent()
		val a = shape(factory, source)
		val b = shape(factory, source.replace("intArrayOf(start)", "intArrayOf(start + 1)").replace("\"before\"", "\"after\""))
		assertEquals(a.document.surfaceSha256, b.document.surfaceSha256)
		assertEquals(a.occurrences, b.occurrences)
		assertEquals(a.document.bodies.map { it.ownerPath }, b.document.bodies.map { it.ownerPath })
		val editedBodies = a.document.bodies.zip(b.document.bodies).filter { (old, new) -> old.sha256 != new.sha256 }
		assertEquals(listOf(a.occurrences.first().path), editedBodies.map { it.first.ownerPath })
		assertEquals(a.document.literals.single { it.value == "before" }.ownerPath,
			b.document.literals.single { it.value == "after" }.ownerPath)
		assertNotEquals(a.document.surfaceSha256, shape(factory, source.replace("val callback", "val moved")).document.surfaceSha256)
		val newLocal = source.replace("state[0] + 1", "val step = state[0] + 1; step")
		assertEquals(a.document.surfaceSha256, shape(factory, newLocal).document.surfaceSha256)
	}

	private data class Snapshot(val document: EditSourceDocument, val occurrences: List<EditSourceOccurrence>)

	private fun shape(factory: KtPsiFactory, source: String, numericType: (KtConstantExpression) -> String? = { "kotlin/Int" }): Snapshot {
		val occurrences = mutableListOf<EditSourceOccurrence>()
		val document = editOriginSyntax(factory.createFile("Fixture.kt", source), "Fixture.kt", numericType) { _, occurrence ->
			occurrences.add(occurrence)
		}
		return Snapshot(document, occurrences)
	}

	@OptIn(CompilerConfiguration.Internals::class)
	private fun inEnvironment(action: (KtPsiFactory) -> Unit) {
		val root = Disposer.newDisposable()
		try {
			val configuration = CompilerConfiguration().apply { extensionsStorage = CompilerPluginRegistrar.ExtensionStorage() }
			val env = KotlinCoreEnvironment.createForProduction(root, configuration, EnvironmentConfigFiles.METADATA_CONFIG_FILES)
			action(KtPsiFactory(env.project, markGenerated = false))
		} finally {
			Disposer.dispose(root)
		}
	}
}
