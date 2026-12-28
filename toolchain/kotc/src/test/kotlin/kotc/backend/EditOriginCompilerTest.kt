package kotc.backend

import kotc.pipeline.ClrCliPipeline
import kotc.pipeline.ClrCompilerArguments
import org.jetbrains.kotlin.cli.common.ExitCode
import org.jetbrains.kotlin.cli.common.arguments.K2MetadataCompilerArguments
import org.jetbrains.kotlin.cli.common.messages.MessageRenderer
import org.jetbrains.kotlin.cli.common.messages.PrintingMessageCollector
import org.jetbrains.kotlin.config.Services
import org.jetbrains.kotlin.js.parser.sourcemaps.JsonArray
import org.jetbrains.kotlin.js.parser.sourcemaps.JsonNode
import org.jetbrains.kotlin.js.parser.sourcemaps.JsonObject
import org.jetbrains.kotlin.js.parser.sourcemaps.JsonString
import org.jetbrains.kotlin.js.parser.sourcemaps.parseJson
import org.jetbrains.kotlin.platform.CommonPlatforms
import org.jetbrains.kotlin.util.PerformanceManagerImpl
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
import kotlin.test.assertTrue

class EditOriginCompilerTest {
	@Test
	fun compilationRecordsExactBIRDeclarationsWithoutChangingThePayload() {
		val root = Files.createTempDirectory("kotc-edit-origins-").toFile()
		try {
			val first = File(root, "First.kt")
			val second = File(root, "Second.kt")
			val module = listOf(first, second)
			val source = """
				private fun helper(n: Int): String? = "private int"
				private fun helper(n: String?): String? = "private string"
				fun ordinary(n: Int): String? {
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

	private fun compile(sources: List<File>, target: File, origins: File?) {
		val args = K2MetadataCompilerArguments().apply {
			destination = target.path
			freeArgs = sources.map { it.path }
			pluginOptions = arrayOf("plugin:dotkt:bir-format=json")
			multiPlatform = true
		}
		val pipeline = ClrCliPipeline(PerformanceManagerImpl(CommonPlatforms.defaultCommonPlatform, "edit origins test"))
		val diagnostic = ByteArrayOutputStream()
		val collector = PrintingMessageCollector(PrintStream(diagnostic), MessageRenderer.PLAIN_RELATIVE_PATHS, false)
		val status = pipeline.execute(ClrCompilerArguments(args, metadataCompilation = false, editOrigins = origins), Services.EMPTY, collector)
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
