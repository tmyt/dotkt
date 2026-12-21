package kotc.bir

import java.io.DataOutputStream
import java.io.File
import java.util.zip.Deflater
import java.util.zip.DeflaterOutputStream
import org.jetbrains.kotlin.config.CompilerConfigurationKey
import org.msgpack.core.MessagePack

enum class BirFileFormat(val extension: String) { JSON("json"), MESSAGE_PACK("msgpack") }

internal object BirFileCodec {
    val outputFormat = CompilerConfigurationKey.create<BirFileFormat>("BIR output format")
    private val header = "DOTKT\u0000BIR\u0000MSGPACK\u0000".toByteArray(Charsets.US_ASCII)
    private val fileHeader = "DOTKT\u0000BIR\u0000MSGPACK+DEFLATE\u0000".toByteArray(Charsets.US_ASCII)

    private fun pack(value: BirFileDeclaration): ByteArray = MessagePack.newDefaultBufferPacker().use { packer ->
        BirMessagePack.write(value, packer)
        packer.toByteArray()
    }

    fun encode(value: BirFileDeclaration): ByteArray = header + pack(value)

    fun write(path: File, value: BirFileDeclaration, format: BirFileFormat) {
        when (format) {
            BirFileFormat.JSON -> path.writeText(buildString { value.writeJson(this) })
            BirFileFormat.MESSAGE_PACK -> {
                val payload = pack(value)
                DataOutputStream(path.outputStream().buffered()).use { output ->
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
