package kotc.bir

import java.io.DataOutputStream
import java.io.File
import java.io.OutputStream
import java.security.DigestOutputStream
import java.security.MessageDigest
import java.util.zip.Deflater
import java.util.zip.DeflaterOutputStream
import org.jetbrains.kotlin.config.CompilerConfigurationKey
import org.msgpack.core.MessagePack

enum class BirFileFormat(val extension: String) { JSON("json"), MESSAGE_PACK("msgpack") }

internal object BirFileCodec {
    val outputFormat = CompilerConfigurationKey.create<BirFileFormat>("BIR output format")
    private val header = "DOTKT\u0000BIR\u0000MSGPACK\u0000".toByteArray(Charsets.US_ASCII)
    private val fileHeader = "DOTKT\u0000BIR\u0000MSGPACK+DEFLATE\u0000".toByteArray(Charsets.US_ASCII)

    private fun pack(value: BirFileDeclaration, inlineCarrierAddress: ((BirInlineLambda, Long) -> Unit)? = null): ByteArray =
        MessagePack.newDefaultBufferPacker().use { packer ->
            BirMessagePack.write(value, packer, inlineCarrierAddress)
            packer.toByteArray()
        }

    fun encode(value: BirFileDeclaration): ByteArray = header + pack(value)

    fun write(path: File, value: BirFileDeclaration, format: BirFileFormat, digest: MessageDigest? = null,
              inlineCarrierAddress: ((BirInlineLambda, Long) -> Unit)? = null) {
        fun output(): OutputStream {
            val stream = path.outputStream()
            // Observe the exact encoded bytes when requested, including the container header and compression.
            return if (digest == null) stream else DigestOutputStream(stream, digest)
        }
        when (format) {
            BirFileFormat.JSON -> {
                val payload = buildString { value.writeJson(this) }
                output().bufferedWriter(Charsets.UTF_8).use { it.write(payload) }
            }
            BirFileFormat.MESSAGE_PACK -> {
                val payload = pack(value, inlineCarrierAddress)
                DataOutputStream(output().buffered()).use { output ->
                    output.write(fileHeader)
                    output.writeInt(payload.size)
                    val deflater = Deflater(Deflater.BEST_SPEED, true)
                    try {
                        DeflaterOutputStream(output, deflater, 8192).use { it.write(payload) }
                    } finally {
                        deflater.end()
                    }
                }
            }
        }
    }
}
