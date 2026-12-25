package kotc

import kotc.pipeline.ClrCliPipeline
import kotc.pipeline.ClrCompilerArguments
import org.jetbrains.kotlin.cli.common.arguments.K2MetadataCompilerArguments
import org.jetbrains.kotlin.cli.common.arguments.ArgumentParseErrors
import org.jetbrains.kotlin.cli.common.arguments.parseCommandLineArguments
import org.jetbrains.kotlin.cli.common.arguments.preprocessCommandLineArguments
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSourceLocation
import org.jetbrains.kotlin.cli.common.messages.MessageCollectorWithDiagnosticId
import org.jetbrains.kotlin.cli.common.messages.MessageRenderer
import org.jetbrains.kotlin.config.Services
import org.jetbrains.kotlin.platform.CommonPlatforms
import org.jetbrains.kotlin.util.PerformanceManagerImpl

/**
 * CLI entry. We accept the subset of kotlinc-style arguments used by the scripts (-classpath, -d,
 * source roots, ...) and run the common metadata frontend against KLIB dependencies.
 */
fun main(args: Array<String>) {
	val sdkPluginArgs = "-Xdotkt-plugin-arguments="
	val (pluginFiles, cliArgs) = args.partition { it.startsWith(sdkPluginArgs) }
	val normalizedArgs = cliArgs.filterNot { it == "-no-stdlib" }
	val arguments = parseCommandLineArguments<K2MetadataCompilerArguments>(normalizedArgs)
	// MSBuild already supplies individual items. Read their Kotlin-quoted argument
	// file without applying the CLI's comma-list grammar a second time.
	for (file in pluginFiles) {
		val errors = lazy { ArgumentParseErrors() }
		val tokens = preprocessCommandLineArguments(listOf("@" + file.removePrefix(sdkPluginArgs)), errors).iterator()
		require(!errors.isInitialized() || errors.value.argfileErrors.isEmpty()) { errors.value.argfileErrors.joinToString() }
		val jars = mutableListOf<String>()
		val options = mutableListOf<String>()
		while (tokens.hasNext()) {
			val token = tokens.next()
			when {
				token.startsWith("-Xplugin=") -> jars += token.removePrefix("-Xplugin=")
				token == "-P" -> options += tokens.next()
				else -> error("Unexpected SDK plugin argument: $token")
			}
		}
		arguments.pluginClasspaths += jars
		arguments.pluginOptions += options
	}
	// CLR reference KLIBs represent CLR statics with Kotlin metadata's standard static-member flags. Ignore either
	// user spelling after parsing (including spellings expanded from @argfiles): ClrMetadataConfigurationUpdater
	// installs this as a CLR platform capability, not as a manually selected preview language feature.
	arguments.internalArguments = arguments.internalArguments.filterNot {
		it.languageFeature == org.jetbrains.kotlin.config.LanguageFeature.CompanionBlocks ||
			it.languageFeature == org.jetbrains.kotlin.config.LanguageFeature.CompanionExtensions
	}
	arguments.multiPlatform = true
	val collector = MsBuildMessageCollector(arguments.verbose)
	val perfManager = PerformanceManagerImpl(CommonPlatforms.defaultCommonPlatform, "Kotlin/CLR compiler")
	val compilation = ClrCompilerArguments(arguments, metadataCompilation = System.getenv("DOTKT_BUILD_KLIB") != null)
	val exitCode = ClrCliPipeline(perfManager).execute(compilation, Services.EMPTY, collector)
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
			append(": ").append(severity.presentableName)
			if (!diagnosticId.isNullOrEmpty()) append(' ').append(diagnosticId)
			append(": ")
			text.removePrefix("${severity.presentableName}: ").lineSequence().joinTo(this, " ")
		})
	}
}
