package kotc

import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSourceLocation
import org.jetbrains.kotlin.cli.common.messages.MessageCollectorWithDiagnosticId
import org.jetbrains.kotlin.cli.common.messages.MessageRenderer

/**
 * CLI entry. We accept the subset of kotlinc-style arguments used by the scripts (-classpath, -d,
 * source roots, ...) and run the common metadata frontend against KLIB dependencies.
 */
fun main(args: Array<String>) {
	if (args.singleOrNull() == "--worker") {
		runCompilerWorker()
		return
	}
	val compilation = parseCompilationArguments(args.asList(),
		metadataCompilation = System.getenv("DOTKT_BUILD_KLIB") != null,
		declarationModule = System.getenv("DOTKT_DECLARATION_MODULE"),
		stdlibRowsPath = System.getenv("DOTKT_STDLIB_ROWS"),
	)
	val exitCode = executeCompilation(compilation, MsBuildMessageCollector(compilation.metadata.verbose))
	System.err.println("kotc finished: $exitCode")
	// Propagate the compiler's exit code to the process, so a COMPILATION_ERROR (e.g. an unsupported construct
	// reported with source location) stops the MSBuild/CLI pipeline before ilemit runs on partial output.
	if (exitCode.code != 0) kotlin.system.exitProcess(exitCode.code)
}

private class MsBuildMessageCollector(private val verbose: Boolean) : MessageCollectorWithDiagnosticId {
	private var errors = false
	override fun clear() { errors = false }
	override fun hasErrors() = errors

	override fun report(severity: CompilerMessageSeverity, message: String,
		location: CompilerMessageSourceLocation?, diagnosticId: String?) {
		if (!verbose && severity in CompilerMessageSeverity.VERBOSE) return
		if (severity.isError) errors = true
		// Exec parses each physical line as a new diagnostic. Keep Kotlin's message casing
		// but omit the source excerpt (even "val error: String" would fail the build).
		val text = MessageRenderer.PLAIN_RELATIVE_PATHS.render(severity, message, null)
		System.err.println(buildString {
			append(location?.path ?: "kotc")
			if (location != null && location.line > 0) {
				append('(').append(location.line)
				if (location.column > 0) append(',').append(location.column)
				append(')')
			}
			append(": ").append(if (severity.isError) "error" else severity.presentableName)
			if (!diagnosticId.isNullOrEmpty()) append(' ').append(diagnosticId)
			append(": ")
			text.removePrefix("${severity.presentableName}: ").lineSequence().joinTo(this, " ")
		})
	}
}
