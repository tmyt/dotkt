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
import org.jetbrains.kotlin.psi.KtExpression
import org.jetbrains.kotlin.psi.KtPsiFactory
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNotEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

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

	@Test
	fun blockSeparatorsDoNotHideEitherPossibleStatementInsertion() = inEnvironment { factory ->
		val call = "register { state[0] += 2 }"
		val base = shape(factory, "fun install() { $call }").document
		val edited = "fun install() { $call\nstate[0]++; $call }"
		val after = shape(factory, edited)
		val (first, middle, last) = after.document.statements.filter { it.ownerPath == after.occurrences.first().path }
		// The syntactically identical last call has a different occurrence path.
		assertEquals(base.chunks.map { it.copy(leaf = null) },
			after.document.chunks.removing(first.begin, middle.end).map { it.copy(leaf = null) })
		assertEquals(base.chunks, after.document.chunks.removing(middle.begin, last.end))
		val newline = shape(factory, edited.replace("; ", "\n"))
		assertEquals(after.copy(document = after.document.copy(sha256 = newline.document.sha256)), newline)
		val whenExpression = "fun install() = when (0) { 0 -> Unit; else -> Unit }"
		assertNotEquals(shape(factory, whenExpression).document.syntaxSha256,
			shape(factory, whenExpression.replace("; ", "\n")).document.syntaxSha256)
	}

	@Test
	fun firstStatementDoesNotSplitAnEmptyBlocksRetainedSyntax() = inEnvironment { factory ->
		for (source in listOf("fun install() { /* end */ }", "fun install() { val local = { /* end */ } }")) {
			val before = shape(factory, source).document
			val after = shape(factory, source.replace("/* end */", "register { state[0] += 2 }")).document
			val inserted = after.statements.last { statement -> before.statements.none { it.path == statement.path } }
			assertEquals(before.chunks, after.chunks.removing(inserted.begin, inserted.end), source)
		}
	}

	@Test
	fun qualifiedCallableReferencesRetainTheirOccurrenceWithoutEditingTheReceiver() = inEnvironment { factory ->
		val source = "fun read() = box(7)::value"
		val base = shape(factory, source)
		assertEquals(1, base.occurrences.count { it.role == "callable-reference" })
		assertEquals(emptyList(), base.document.literals)
		for (changed in listOf(source.replace("box", "other"), source.replace("7", "8"), source.replace("value", "otherValue"))) {
			assertEquals(base.occurrences, shape(factory, changed).occurrences)
			assertNotEquals(base.document.surfaceSha256, shape(factory, changed).document.surfaceSha256)
		}
	}

	@Test
	fun pluginCallingConventionProtectsCallsEvenWithoutNewDeclarations() = inEnvironment { factory ->
		fun document(x: String) = shape(factory, "fun view() = panel(rows($x))").document
		val before = document("saved(oldFactory)")
		val after = document("saved(newFactory), saved(oldFactory)")
		val owner = setOf(before.bodies.single().ownerPath)
		assertEquals(before.surfaceSha256, after.surfaceSha256)
		assertNotEquals(before.surfaceWithTransformedBodies(owner), after.surfaceWithTransformedBodies(owner))
	}

	@Test
	fun combinedEditIdentifiesTheCallsDirectContentAndKeepsNestedInvocations() = inEnvironment { factory ->
		fun header(source: String) = shape(factory, "fun view() = $source").document.chunks.mapNotNull { it.header }.singleOrNull()
		val before = header("layout(rows(1)) { existing() }")
		checkNotNull(before)
		assertEquals(before, header("layout(rows(1, 1)) { existing(); add() }"))
		fun withRead(list: String) = editOriginSyntax(factory.createFile("fun view(n: Int) = layout(rows($list)) { existing() }"),
			"view.kt", { null }, directRead = { it.text == "n" }, valueArgumentRead = { it.text == "n" }) { _, _ -> }
		assertEquals(withRead("n").chunks.mapNotNull { it.header }.single(),
			withRead("n, n").chunks.mapNotNull { it.header }.single())
		assertEquals(null, header("layout(rows(saved(factory))) { existing() }"))
		assertEquals(null, header("layout(rows(saved(newFactory), saved(factory))) { existing(); add() }"))
		assertEquals(null, header("if (enabled(1)) { existing(); add() }"))
	}

	@Test
	fun compositeEditIdentifiesTheWholeRetainedLambdaStatement() = inEnvironment { factory ->
		fun body(statement: String, tail: String = "", numericKind: String = "kotlin/Int"): EditChunk {
			val source = "fun render() { register { $statement }; $tail }"
			val (document, occurrences) = shape(factory, source) { numericKind }
			val owner = occurrences.last().path
			val (index, chunk) = document.chunks.withIndex().single { it.value.leaf != null }
			val direct = document.statements.single { it.ownerPath == owner }
			assertEquals(index, direct.begin)
			assertEquals(index + 1, direct.end)
			assertEquals(owner, chunk.leaf?.ownerPath)
			assertEquals(null, chunk.header)
			return chunk
		}
		val read = shape(factory, "fun render(n: Int) { register { show(n) } }", valueArgumentRead = { true })
		assertNotNull(read.document.chunks.single { it.leaf != null }.leaf)
		val before = body("count++")
		val structural = body("count += 2", "append()")
		assertEquals(before.leaf?.ownerPath, structural.leaf?.ownerPath)
		assertNotEquals(before.syntax, structural.syntax)
		assertEquals(before.leaf, body("/* before */ count++; /* after */", "append()").leaf)
		val labelA = body("TextBlock(\"A: ${'$'}count\")")
		val labelB = body("TextBlock(\"B: ${'$'}count\")", "append()")
		assertEquals(labelA.leaf, labelB.leaf)
		assertEquals(labelA.syntax, labelB.syntax)
		assertNotEquals(body("count += 2").syntax, body("count += 2L", numericKind = "kotlin/Long").syntax)
	}

	@Test
	fun compositeLeafRequiresAnEditableCompleteExpression() = inEnvironment { factory ->
		for (source in listOf(
			"fun render() { count++ }",
			"fun render() { val label = TextBlock(\"A\") }",
			"fun render(block: () -> Unit = { count++ }) {}",
			"val callback = { count++ }",
			"inline fun render() { register { count++ } }",
			"suspend fun render() { register { count++ } }",
			"fun render() { register { count++; append() } }",
			"fun render() { register { if (enabled) { count++ } } }",
			"fun render() { register { use { } } }",
			"fun render() { register { use(::append) } }",
			"fun render() { register { use(object {}) } }",
			"fun render() { register { val local = count++ } }",
		)) assertEquals(emptyList(), shape(factory, source).document.chunks.mapNotNull { it.leaf }, source)
	}

	@Test
	fun directArgumentRegionsSeparateTheSelectedSlotFromItsContents() = inEnvironment { factory ->
		fun proof(expression: String) = shape(factory, "fun view() { $expression }", valueArgumentRead = { it.text == "reuse" })
			.document
		val source = "board.add(action = reuse, cell = 7) { show(4) }"
		val baseline = proof(source)
		val updated = proof(source.replace("reuse", "{ state[0] += 3 }"))
		val a = baseline.operands.single()
		val b = updated.operands.single()
		assertEquals(a.path, b.path)
		assertEquals(a.ownerPath, b.ownerPath)
		assertNull(a.lambdaPath)
		assertNotNull(b.lambdaPath)
		assertEquals(baseline.chunks.removing(a.begin, a.end), updated.chunks.removing(b.begin, b.end))
		assertTrue(proof(source.replace("reuse", "reuse()")).operands.isEmpty())
		assertTrue(proof(source.replace("reuse", "other.reuse")).operands.isEmpty())
	}

	private fun List<EditChunk>.removing(begin: Int, end: Int) = take(begin) + drop(end)

	private data class Snapshot(val document: EditSourceDocument, val occurrences: List<EditSourceOccurrence>)

	private fun shape(factory: KtPsiFactory, source: String, valueArgumentRead: (KtExpression) -> Boolean = { false },
		numericType: (KtConstantExpression) -> String? = { "kotlin/Int" }): Snapshot {
		val occurrences = mutableListOf<EditSourceOccurrence>()
		val document = editOriginSyntax(factory.createFile("Fixture.kt", source), "Fixture.kt", numericType,
			valueArgumentRead = valueArgumentRead) { _, occurrence ->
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
