package kotc

import org.jetbrains.kotlin.cli.common.ExitCode
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSourceLocation
import org.jetbrains.kotlin.cli.common.messages.MessageCollectorWithDiagnosticId
import org.jetbrains.kotlin.ir.validation.IrValidationSeverity
import java.io.ByteArrayOutputStream
import java.io.DataInputStream
import java.io.DataOutputStream
import java.io.FileDescriptor
import java.io.FileOutputStream
import java.io.InputStream

/** Private, same-toolchain host protocol, described in docs/kotc-worker.md. */
internal fun runCompilerWorker() {
	val input = DataInputStream(System.`in`.buffered())
	val output = DataOutputStream(FileOutputStream(FileDescriptor.out).buffered())
	// Reserve the original streams for the host before compiler/plugin code runs.
	// In particular println() in a plugin is a log, not part of a frame.
	System.setIn(InputStream.nullInputStream())
	System.setOut(System.err)
	while (true) {
		input.mark(1)
		if (input.read() == -1) return
		input.reset()
		val size = input.readInt()
		require(size > 0) { "Invalid kotc worker frame length: $size" }
		val payload = input.readNBytes(size)
		require(payload.size == size) { "Incomplete kotc worker frame" }
		if (!compileFrame(DataInputStream(payload.inputStream()), output)) return
	}
}

private fun compileFrame(frame: DataInputStream, output: DataOutputStream): Boolean {
	val id = frame.readLong()
	val metadataCompilation = when (val mode = frame.readUnsignedByte()) {
		0 -> false
		1 -> true
		else -> error("Invalid kotc worker frontend mode: $mode")
	}
	val declarationModule = frame.readString()
	val stdlibRowsPath = frame.readString()
	val count = frame.readInt()
	require(count in 0..frame.available() / Int.SIZE_BYTES) { "Invalid kotc worker argument count: $count" }
	val args = List(count) { requireNotNull(frame.readString()) }
	require(frame.available() == 0) { "Unexpected kotc worker frame data" }

	val diagnostics = WorkerDiagnostics()
	val status = try {
		val request = parseCompilationArguments(args, metadataCompilation, declarationModule, stdlibRowsPath)
		diagnostics.verbose = request.metadata.verbose
		val exitCode = executeCompilation(request, diagnostics)
		// Kotlin can aggregate a compiler exception or an IR validation failure as a compilation error.
		if (exitCode == ExitCode.COMPILATION_ERROR && diagnostics.hasInternalError()) ExitCode.INTERNAL_ERROR else exitCode
	} catch (e: Exception) {
		e.printStackTrace(System.err)
		diagnostics.report(CompilerMessageSeverity.EXCEPTION, e.toString(), null, null)
		ExitCode.INTERNAL_ERROR
	}
	val response = ByteArrayOutputStream()
	DataOutputStream(response).apply {
		writeLong(id)
		writeInt(status.code)
		writeInt(diagnostics.entries.size)
		for (diagnostic in diagnostics.entries) {
			writeString(diagnostic.severity.name)
			writeString(diagnostic.message)
			writeString(diagnostic.id)
			val location = diagnostic.location
			writeString(location?.path)
			if (location != null) {
				writeInt(location.line)
				writeInt(location.column)
				writeInt(location.lineEnd)
				writeInt(location.columnEnd)
			}
		}
	}
	output.writeInt(response.size())
	response.writeTo(output)
	output.flush()
	return status == ExitCode.OK || status == ExitCode.COMPILATION_ERROR
}

private fun DataInputStream.readString(): String? {
	val size = readInt()
	if (size == -1) return null
	require(size in 0..available()) { "Invalid kotc worker string length: $size" }
	return readNBytes(size).decodeToString(throwOnInvalidSequence = true)
}

private fun DataOutputStream.writeString(value: String?) {
	val bytes = value?.encodeToByteArray()
	writeInt(bytes?.size ?: -1)
	if (bytes != null) write(bytes)
}

private data class WorkerLocation(val path: String, val line: Int, val column: Int, val lineEnd: Int, val columnEnd: Int)

private data class WorkerDiagnostic(val severity: CompilerMessageSeverity, val message: String, val id: String?,
	val location: WorkerLocation?)

private class WorkerDiagnostics : MessageCollectorWithDiagnosticId {
	var verbose = false
	val entries = mutableListOf<WorkerDiagnostic>()
	override fun clear() { entries.clear() }
	override fun hasErrors() = entries.any { it.severity.isError }
	fun hasInternalError() = entries.any {
		it.severity == CompilerMessageSeverity.EXCEPTION || it.id == IrValidationSeverity.ERROR.factory.name
	}

	override fun report(severity: CompilerMessageSeverity, message: String,
		location: CompilerMessageSourceLocation?, diagnosticId: String?) {
		if (!verbose && severity in CompilerMessageSeverity.VERBOSE) return
		entries += WorkerDiagnostic(severity, message, diagnosticId, location?.let {
			WorkerLocation(it.path, it.line, it.column, it.lineEnd, it.columnEnd)
		})
	}
}
