package kotc.backend

import kotc.executeCompilation
import kotc.parseCompilationArguments
import org.jetbrains.kotlin.cli.common.ExitCode
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSourceLocation
import org.jetbrains.kotlin.cli.common.messages.MessageCollectorWithDiagnosticId
import org.jetbrains.kotlin.cli.common.messages.MessageRenderer
import org.jetbrains.kotlin.cli.common.messages.PrintingMessageCollector
import org.jetbrains.kotlin.js.parser.sourcemaps.JsonArray
import org.jetbrains.kotlin.js.parser.sourcemaps.JsonNode
import org.jetbrains.kotlin.js.parser.sourcemaps.JsonObject
import org.jetbrains.kotlin.js.parser.sourcemaps.JsonString
import org.jetbrains.kotlin.js.parser.sourcemaps.parseJson
import java.io.ByteArrayOutputStream
import java.io.File
import java.io.PrintStream
import java.nio.file.Files
import java.security.MessageDigest
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

class EditOriginCompilerTest {
	@Test
	fun extensionReceiverNamesStayStableAcrossUnrelatedFrames() {
		val root = Files.createTempDirectory("kotc-edit-receiver-names-").toFile()
		try {
			val file = File(root, "Fixture.kt")
			val source = """
				private fun combine(a: Int, b: Int): Int = a
				private fun lifted(): Int.(Int, Int) -> Int = { __recv0, liftedArgument ->
				    val __recv1 = combine(this, __recv0)
				    // nested lambda
				    combine(__recv1, liftedArgument)
				}
				private fun captured(__recv0: Int): Int.(Int) -> Int = { capturedArgument ->
				    combine(this, combine(__recv0, capturedArgument))
				}
				private fun Int.named(__self: Int): Int {
				    val __self0 = combine(this, __self)
				    // nested named
				    return __self0
				}
				private fun Int.conventional(): Int {
				    // body local
				    return this
				}
			""".trimIndent()
			fun frames(tag: String, text: String): List<List<String>> {
				file.writeText(text)
				val output = File(root, tag)
				compile(listOf(file), output, null)
				val declarations = objects(parseJson(output.listFiles()!!.single().readText()))
					.filter { "body" in it.properties && "params" in it.properties }.toList()
				fun JsonObject.names(field: String) = array(field).map { it.string("name") }
				val lifted = declarations.single { "liftedArgument" in it.names("params") }
				val captured = declarations.single { "capturedArgument" in it.names("params") }
				val named = declarations.single { it.maybeString("name") == "named" }
				val conventional = declarations.single { it.maybeString("name") == "conventional" }
				val receiver = conventional.array("params").single().properties.getValue("binding")
				val body = objects(conventional.properties.getValue("body"))
				val read = body.single { it.maybeString("k") == "local" }
				assertEquals(receiver, read.properties.getValue("binding"))
				if (tag == "after") {
					val local = body.single { it.maybeString("k") == "var" && it.maybeString("name") == "__self" }
					assertNotEquals(receiver, local.properties.getValue("binding"))
				}
				assertEquals(listOf("__recv0"), captured.names("fields"))
				return listOf(lifted, captured, named, conventional).map { it.names("params") }
			}
			val before = frames("before", source)
			val after = frames("after", "private fun earlier(): Int.() -> Int = { this }\n" + source
				.replace("// nested lambda", "val nested: Int.(Int) -> Int = { __recv2 -> combine(this, __recv2) }")
				.replace("// nested named", "val nested: (Int) -> Int = { __self1 -> __self1 }")
				.replace("// body local", "val __self = 0"))
			assertEquals(before, after)
			assertEquals(listOf(
				listOf("__recv2", "__recv0", "liftedArgument"),
				listOf("__recv1", "capturedArgument"),
				listOf("__self1", "__self"),
				listOf("__self"),
			), before)
		} finally {
			root.deleteRecursively()
		}
	}

	@Test
	fun compilationRecordsExactBIRDeclarationsWithoutChangingThePayload() {
		val root = Files.createTempDirectory("kotc-edit-origins-").toFile()
		try {
			val first = File(root, "First.kt")
			val second = File(root, "Second.kt")
			val module = listOf(first, second)
			val source = """
				private var state = 1
				fun readState(): Int = state
				val computed: Int get() = 2
				class ConstructorState(val state: Int)
				private fun helper(n: Int): String? = "private int"
				private fun helper(n: String?): String? = "private string"
				fun ordinary(n: Int): String? {
				    val state = n
				    fun local(): String? = "local first"
				    val a = { "capturing one: ${'$'}n" }
				    val b = { "capturing two: ${'$'}n" }
				    val c = { "lifted one" }
				    val d = { "lifted two" }
				    return local()
				}
			""".trimIndent()
			first.writeText(source)
			second.writeText("""
				fun other(): String? {
				    fun local(): String? = "local second"
				    return local()
				}
			""".trimIndent())
			val baseline = File(root, "baseline.json")
			val output = File(root, "base")
			val shipping = File(root, "shipping")
			compile(module, output, baseline)
			compile(module, shipping, null)
			for (file in output.listFiles().orEmpty()) assertContentEquals(file.readBytes(), File(shipping, file.name).readBytes())
			assertFalse(File(shipping, "baseline.json").exists())

			val batch = parseJson(baseline.readText()) as JsonObject
			val docs = batch.array("documents")
			val edges = batch.array("origins")
			val files = batch.array("birFiles")
			assertEquals(output.listFiles()?.size, files.size)
			for (record in files) {
				val bytes = File(output, record.string("name")).readBytes()
				assertEquals(MessageDigest.getInstance("SHA-256").digest(bytes).toHexString(), record.string("sha256"))
			}
			val bodies = output.listFiles().orEmpty().flatMap { objects(parseJson(it.readText())).toList() }
			fun assertEdge(text: String, kind: String): JsonObject {
				val (doc, literal) = docs.flatMap { doc -> doc.array("literals").map { doc to it } }
					.single { (_, literal) -> literal.string("value") == text }
				val edge = edges.single { it.string("document") == doc.string("path") && it.string("path") == literal.string("ownerPath") }
				assertEquals(kind, edge.string("birKind"))
				val target = when (kind) {
					"closure" -> bodies.single { body ->
						val fields = body.maybeArray("fields").mapNotNull { it.maybeString("sourceFieldId") }.toSet()
						"params" in body.properties && "body" in body.properties && fields == edge.strings("captures").toSet()
					}
					"local-function" -> bodies.single { it.maybeString("id") == edge.string("birId") && "decl" in it.properties }
					else -> bodies.single { it.maybeString("declarationId") == edge.string("birId") && "body" in it.properties }
				}
				assertTrue(target.toString().contains(text), "selected BIR $kind does not contain $text")
				return edge
			}
			assertNotEquals(assertEdge("private int", "declaration").string("birId"), assertEdge("private string", "declaration").string("birId"))
			assertNotEquals(assertEdge("local first", "local-function").string("birId"), assertEdge("local second", "local-function").string("birId"))
			assertNotEquals(assertEdge("capturing one: ", "closure").strings("captures"), assertEdge("capturing two: ", "closure").strings("captures"))
			assertNotEquals(assertEdge("lifted one", "declaration").string("birId"), assertEdge("lifted two", "declaration").string("birId"))

			val birFile = parseJson(File(output, "First.bir.json").readText()) as JsonObject
			val owner = birFile.array("types").single { it.string("name") == "ConstructorState" }
			val fields = edges.filter { it.string("role") == "property-field" }
			assertEquals(2, fields.size) // The computed property and the shadowing local own no backing fields.
			fun storageOccurrence(container: JsonObject): JsonObject {
				val id = container.array("fields").single { it.string("name") == "state" }.string("sourceFieldId")
				return fields.single { it.string("birId") == id }.also { assertEquals("declaration", it.string("birKind")) }
			}
			val topLevel = storageOccurrence(birFile)
			val constructorProperty = storageOccurrence(owner)
			val read = birFile.array("methods").single { it.maybeString("name") == "readState" }
			assertEquals(topLevel.string("birId"), objects(read).single { it.maybeString("k") == "staticField" }.string("sourceFieldId"))
			val ctor = edges.single { it.string("role") == "constructor" }
			assertTrue(constructorProperty.string("path").startsWith(ctor.string("path") + "/"))
			assertNotEquals(topLevel.string("path"), constructorProperty.string("path"))
			first.writeText("// Different source offsets\n" + source.replace("capturing one: ", "edited one: "))
			val edited = File(root, "edited.json")
			compile(module, File(root, "edit"), edited)
			val edit = parseJson(edited.readText()) as JsonObject
			assertEquals(docs.map { it.string("syntaxSha256") }, edit.array("documents").map { it.string("syntaxSha256") })
			val lookup = { value: String, records: List<JsonObject> ->
				records.flatMap { it.array("literals") }.single { it.string("value") == value }.string("ownerPath")
			}
			assertEquals(lookup("capturing one: ", docs), lookup("edited one: ", edit.array("documents")))
		} finally {
			root.deleteRecursively()
		}
	}

	@Test
	fun recordsLexicalCapturePairsAndTheExistingReferenceAdapter() {
		val root = Files.createTempDirectory("kotc-edit-capture-origins-").toFile()
		try {
			val file = File(root, "Fixture.kt")
			val source = """
				fun first(input: Int): Int = input
				fun second(input: Int): Int = input
				private fun take(a: Int, b: Int, c: Int, d: Int, e: Int, f: Int): Int = a
				private fun choose(): (Int) -> Int = ::first
				private fun counter(flag: Boolean, start: Int, b: Int, c: Int, d: Int, e: Int): () -> Int {
				    val outer = start
				    return if (flag) {
				        val state = start
				        val callback = { take(state, b, c, d, e, outer) }
				        callback
				    } else {
				        val state = start
				        val callback = { take(state, b, c, d, e, outer) }
				        callback
				    }
				}
			""".trimIndent()
			fun run(which: String, text: String, selected: String): JsonObject {
				file.writeText(text)
				val destination = File(root, which)
				val origins = File(root, "$which.json")
				compile(listOf(file), destination, origins)
				val batch = parseJson(origins.readText()) as JsonObject
				val nodes = objects(parseJson(destination.listFiles()!!.single().readText())).toList()
				val reference = batch.array("origins").single { it.string("role") == "callable-reference" }
				assertEquals("declaration", reference.string("birKind"))
				val adapter = nodes.single {
					"body" in it.properties && it.maybeString("declarationId") == reference.string("birId")
				}
				val target = nodes.single { "body" in it.properties && it.maybeString("name") == selected }
				assertTrue(objects(adapter).any { it.maybeString("declarationId") == target.string("declarationId") })
				val closures = batch.array("origins").filter { it.string("birKind") == "closure" }
				assertEquals(2, closures.size)
				// The decimal ID boundary makes a sorted sidecar disagree with field order.
				assertTrue(closures.any { it.strings("captures") != it.strings("captures").sorted() })
				val locals = closures.map { edge ->
					val ids = edge.strings("captures")
					val fields = nodes.map { it.maybeArray("fields").mapNotNull { field -> field.maybeString("sourceFieldId") } }
						.single { it.toSet() == ids.toSet() }
					assertEquals(fields, ids)
					edge.strings("environment").also { assertEquals(ids.size, it.size) }
				}
				assertEquals(locals[0].last(), locals[1].last())
				assertNotEquals(locals[0].first(), locals[1].first())
				return batch
			}
			val a = run("before", source, "first")
			val b = run("after", source.replace("::first", "::second").replaceFirst(
				"take(state, b, c, d, e, outer)", "take(state, b, c, d, e, outer); 2"), "second")
			fun scopes(batch: JsonObject) = batch.array("origins").filter { it.string("birKind") == "closure" }
				.map { it.strings("environment") }
			val doc = a.array("documents").single()
			val updated = b.array("documents").single()
			assertEquals(doc.string("surfaceSha256"), updated.string("surfaceSha256"))
			assertEquals(scopes(a), scopes(b))
			val paths = doc.array("bodies").map { it.string("ownerPath") }
			assertEquals(paths.toSet().size, paths.size)
			assertEquals(paths, updated.array("bodies").map { it.string("ownerPath") })
			val changed = doc.array("bodies").zip(updated.array("bodies"))
				.filter { (x, y) -> x.string("sha256") != y.string("sha256") }.map { it.first.string("ownerPath") }
			assertEquals(3, changed.size)
			assertTrue(a.array("origins").single { it.string("role") == "callable-reference" }.string("path") in changed)
		} finally {
			root.deleteRecursively()
		}
	}

	@Test
	fun recordsSelectedSourceConstructorsAsDeclarationsOnly() {
		val root = Files.createTempDirectory("kotc-edit-ctor-origins-").toFile()
		try {
			val file = File(root, "Fixture.kt")
			val source = """
				class Implicit
				class Authored constructor(val value: Int) {
				    constructor(text: String?) : this(0) { val local = "not editable" }
				}
				fun implicit(): Implicit? = Implicit()
				fun primary(): Authored? = Authored(1)
				fun secondary(): Authored? = Authored(null)
			""".trimIndent()
			fun run(tag: String, text: String): JsonObject {
				file.writeText(text)
				val output = File(root, tag)
				val sidecar = File(root, "$tag.json")
				compile(listOf(file), output, sidecar)
				val batch = parseJson(sidecar.readText()) as JsonObject
				val nodes = objects(parseJson(output.listFiles()!!.single().readText())).toList()
				val expected = listOf("implicit", "primary", "secondary").map { caller ->
					val function = nodes.single { it.maybeString("name") == caller && "body" in it.properties }
					objects(function).mapNotNull { it.maybeString("constructorDeclarationId") }.single()
				}.toSet()
				assertEquals(3, expected.size)
				val constructors = batch.array("origins").filter { it.string("role") == "constructor" }
				assertEquals(expected, constructors.map { it.string("birId") }.toSet())
				assertEquals(3, constructors.map { it.string("path") }.distinct().size)
				for (edge in constructors) {
					assertEquals("declaration", edge.string("birKind"))
					assertTrue(nodes.any { "body" in it.properties && it.maybeString("declarationId") == edge.string("birId") })
				}
				val document = batch.array("documents").single()
				assertTrue(constructors.none { ctor -> document.array("bodies").any { it.string("ownerPath") == ctor.string("path") } })
				return document
			}
			val before = run("before", source)
			val after = run("after", source.replace("not editable", "still not editable"))
			assertNotEquals(before.string("surfaceSha256"), after.string("surfaceSha256"))
		} finally {
			root.deleteRecursively()
		}
	}

	@Test
	fun valueContractsFollowTheSelectedFirCallableAndItsFormalArgument() {
		val root = Files.createTempDirectory("kotc-edit-calls-").toFile()
		try {
			val fixture = File(root, "Fixture.kt")
			val declarations = File(root, "Late.kt").apply {
				writeText("""
					fun install(marker: Int, first: (() -> Int)?, second: (() -> Int)?) {}
					fun install(marker: Boolean, first: (() -> Int)?, second: (() -> Int)?) {}
					fun <T> retain(value: T): T = value
					class Board { fun add(action: (() -> Int)?) {} }
					class Generic<T> { fun add(action: (() -> Int)?) {} }
				""".trimIndent())
			}
			val source = """
				private fun sample(reuse: () -> Int, board: Board, generic: Generic<Int>, enabled: Boolean) {
				    val state = retain(0)
				    var mutable = retain(1)
				    val constructed = Board()
				    install(second = { 2 }, first = reuse, marker = 0)
				    install(first = { 3 }, second = reuse, marker = true)
				    if (enabled) { install(first = reuse, second = { 4 }, marker = 0) }
				    retain(reuse)
				    generic.add(action = reuse)
				    board.add(action = reuse)
				}
			""".trimIndent()
			fun run(tag: String, text: String): JsonObject {
				fixture.writeText(text)
				val manifest = File(root, "$tag.json")
				compile(listOf(fixture, declarations), File(root, tag), manifest)
				return (parseJson(manifest.readText()) as JsonObject).array("documents")
					.single { it.string("path") == fixture.path }
			}
			val before = run("before", source)
			val after = run("after", source.replace("first = reuse, marker", "first = { 9 }, marker"))
			val statements = before.array("statements")
			val calls = statements.filter { it.maybeString("call") != null }
			assertEquals(3, calls.size)
			val first = calls[0].string("call")
			val second = calls[1].string("call")
			assertNotEquals(first, second)
			val initializer = statements.single { it.maybeString("initializer") != null }.string("initializer")
			assertTrue(initializer !in listOf(first, second)) // Generic val initializers only prove the distinct callee.
			fun operands(doc: JsonObject) = doc.array("operands")
			val a = operands(before)
			val b = operands(after)
			assertEquals(a.map { it.maybeString("contract") }, b.map { it.maybeString("contract") })
			assertEquals(listOf("$first:2", "$first:1", "$second:1", "$second:2", "$first:1", "$first:2"),
				a.take(6).map { it.string("contract") })
			assertEquals(listOf(calls[0].string("path"), calls[1].string("path")),
				a.take(4).map { it.string("callPath") }.distinct())
			assertNull(a[1].maybeString("lambdaPath"))
			assertEquals(a[1].string("read"), a[8].string("read"))
			assertNotNull(b[1].maybeString("lambdaPath"))
			assertTrue(a.slice(4..5).all { it.maybeString("callPath") == null })
			assertEquals(listOf(null, null), a.slice(6..7).map { it.maybeString("contract") })
			assertEquals("${calls[2].string("call")}:0", a[8].string("contract"))
			assertEquals(calls[2].string("path"), a[8].string("callPath"))
		} finally {
			root.deleteRecursively()
		}
	}

	@Test
	fun orderedEditUsesFollowFirArgumentsOrFailClosed() {
		val root = Files.createTempDirectory("kotc-ordered-edit-").toFile()
		try {
			val helper = File(root, "Helper.kt").apply {
				writeText("""
					package contract
					interface Child
					class Collector { fun item(id: String?, child: Child?) {} }
					fun region(content: (Collector.() -> Unit)?) {}
				""".trimIndent())
			}
			val choices = File(root, "Choices.kt").apply {
				writeText("""
					import contract.*
					object A : Child
					object B : Child
					val indirect: Collector.() -> Unit = { item("a", A) }
					fun Collector?.other() { this?.item("b", B) }
				""".trimIndent())
			}
			val fixture = File(root, "Region.kt")
			fun run(tag: String, text: String): JsonObject {
				fixture.writeText("import contract.*\nfun test() { $text }")
				val origins = File(root, "$tag.json")
				compile(listOf(helper, choices, fixture), File(root, tag), origins,
					listOf("-Xdotkt-ordered-edit-source=${helper.path}",
						"-Xdotkt-ordered-edit-contract=1:contract.region:contract.Collector.item"))
				return parseJson(origins.readText()) as JsonObject
			}
			fun keys(image: JsonObject): List<String> {
				assertTrue("hasUnprovedOrderedUses" !in image.properties)
				val doc = image.array("documents").single { it.string("path") == fixture.path }
				val region = (doc.properties.getValue("orderedRegions") as JsonObject).array("regions").single()
				val classifiers = image.array("origins").filter {
					it.string("role") == "classifier" && it.string("document") == choices.path
				}.map { it.string("path") }.toSet()
				return region.array("members").map {
					assertEquals(choices.path, it.string("document"))
					assertTrue(it.string("declaration") in classifiers)
					it.string("key")
				}
			}
			val baseline = run("trailing", """region { item("a", A); item("b", B) }""")
			assertEquals(listOf("a", "b"), keys(baseline))
			assertEquals(listOf("b", "a"), keys(run("parenthesized", """region({ item("b", B); item("a", A) })""")))
			assertEquals(listOf("a"), keys(run("named", """contract.region(content = { item("a", A) })""")))
			for ((tag, shape) in listOf(
				"indirect" to "region(indirect)",
				"delegated" to "region { other() }",
				"reference" to "val register = ::region",
				"duplicate" to """region { item("a", A); item("a", B) }""",
			)) assertEquals("true", run(tag, shape).properties["hasUnprovedOrderedUses"].toString(), tag)
		} finally {
			root.deleteRecursively()
		}
	}

	private fun compile(sources: List<File>, target: File, origins: File?, options: List<String> = emptyList()) {
		val args = buildList {
			addAll(sources.map { it.path })
			addAll(listOf("-d", target.path, "-P", "plugin:dotkt:bir-format=json"))
			origins?.let { add("-Xdotkt-edit-origins=${it.path}") }
			addAll(options)
		}
		val diagnostic = ByteArrayOutputStream()
		val printing = PrintingMessageCollector(PrintStream(diagnostic), MessageRenderer.PLAIN_RELATIVE_PATHS, false)
		val collector = object : MessageCollectorWithDiagnosticId {
			override fun clear() = printing.clear()
			override fun hasErrors() = printing.hasErrors()
			override fun report(severity: CompilerMessageSeverity, message: String,
				location: CompilerMessageSourceLocation?, diagnosticId: String?) = printing.report(severity, message, location)
		}
		val request = parseCompilationArguments(args, metadataCompilation = false, declarationModule = null, stdlibRowsPath = null)
		val status = executeCompilation(request, collector)
		assertEquals(ExitCode.OK, status, diagnostic.toString(Charsets.UTF_8))
	}

	private fun objects(node: JsonNode): Sequence<JsonObject> = when (node) {
		is JsonObject -> sequenceOf(node) + node.properties.values.asSequence().flatMap(::objects)
		is JsonArray -> node.elements.asSequence().flatMap(::objects)
		else -> emptySequence()
	}

	private fun JsonObject.array(name: String) = (properties.getValue(name) as JsonArray).elements.map { it as JsonObject }
	private fun JsonObject.maybeArray(name: String) = (properties[name] as? JsonArray)?.elements.orEmpty().map { it as JsonObject }
	private fun JsonObject.strings(name: String) = (properties.getValue(name) as JsonArray).elements.map { (it as JsonString).value }
	private fun JsonObject.string(name: String) = (properties.getValue(name) as JsonString).value
	private fun JsonObject.maybeString(name: String) = (properties[name] as? JsonString)?.value
}
