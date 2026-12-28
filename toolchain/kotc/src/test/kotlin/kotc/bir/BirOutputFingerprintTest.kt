package kotc.bir

import org.msgpack.core.MessagePack
import java.nio.file.Files
import java.security.MessageDigest
import kotlin.test.Test
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertSame

class BirOutputFingerprintTest {
    @Test
    fun inlineCarrierObservationNamesItsExactMapInThePayload() {
        val int = TypeNode.Fqn("kotlin.Int")
        val zero = BirConstant(int, BirLiteral.IntegerLiteral(0))
        val first = BirInlineLambda(emptyList(), emptyList(), emptyList(), zero)
        // Equal structure must not make the second lambda the same occurrence.
        val second = first.copy()
        val payload = BirFileDeclaration("TestKt", emptyList(), listOf(BirFunctionDeclaration(
            emptyList(), TypeNode.Fqn("kotlin.Unit"), listOf(
                BirExpressionStatement(BirNewArrayInit(int, zero, first)),
                BirExpressionStatement(BirNewArrayInit(int, zero, second)),
            ), name = "test",
        )), emptyList(), emptyList(), emptyList())
        val sites = mutableListOf<Pair<BirInlineLambda, Long>>()
        val plain = MessagePack.newDefaultBufferPacker().use { writer ->
            BirMessagePack.write(payload, writer)
            writer.toByteArray()
        }
        val observed = MessagePack.newDefaultBufferPacker().use { writer ->
            BirMessagePack.write(payload, writer) { node, offset -> if (node is BirInlineLambda) sites += node to offset }
            writer.toByteArray()
        }
        assertContentEquals(plain, observed)
        assertEquals(2, sites.size)
        assertSame(first, sites[0].first)
        assertSame(second, sites[1].first)
        assertEquals(2, sites.map { it.second }.distinct().size)
        for ((_, offset) in sites) {
            val begin = offset.toInt()
            MessagePack.newDefaultUnpacker(observed, begin, observed.size - begin).use { reader ->
                assertEquals(5, reader.unpackMapHeader())
                assertEquals("k", reader.unpackString())
                assertEquals("inlineLambda", reader.unpackString())
            }
        }
    }

    @Test
    fun fingerprintAttestsExactUnchangedCodecBytes() {
        val dir = Files.createTempDirectory("kotc-bir-output-")
        val original = dir.resolve("original").toFile()
        val observed = dir.resolve("observed").toFile()
        try {
            val file = BirFileDeclaration("ExactTextKt", emptyList(), emptyList(), emptyList(), emptyList(), emptyList(),
                kotlinMetadata = "{\"text\":\"Æ😺\"}")
            for (format in BirFileFormat.entries) {
                BirFileCodec.write(original, file, format)
                val digest = MessageDigest.getInstance("SHA-256")
                BirFileCodec.write(observed, file, format, digest)
                assertContentEquals(original.readBytes(), observed.readBytes(), format.toString())
                assertContentEquals(MessageDigest.getInstance("SHA-256").digest(observed.readBytes()), digest.digest(), format.toString())
            }
        } finally {
            Files.deleteIfExists(original.toPath())
            Files.deleteIfExists(observed.toPath())
            Files.deleteIfExists(dir)
        }
    }
}
