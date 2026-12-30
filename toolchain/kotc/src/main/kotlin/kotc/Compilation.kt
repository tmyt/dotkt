package kotc

import kotc.frontend.ClrCompanionExtensions
import kotc.frontend.ClrContextFnTypes
import kotc.frontend.ClrProjectedMemberExtensionProperties
import kotc.frontend.ClrStaticOwners
import kotc.frontend.PluginCallSites
import kotc.frontend.SelectedCallDeclarations
import kotc.pipeline.ClrCliPipeline
import kotc.pipeline.ClrCompilerArguments
import kotc.pipeline.ClrOutputArtifact
import org.jetbrains.kotlin.cli.common.ExitCode
import org.jetbrains.kotlin.cli.common.arguments.ArgumentParseErrors
import org.jetbrains.kotlin.cli.common.arguments.K2MetadataCompilerArguments
import org.jetbrains.kotlin.cli.common.arguments.parseCommandLineArguments
import org.jetbrains.kotlin.cli.common.arguments.preprocessCommandLineArguments
import org.jetbrains.kotlin.cli.common.disposeRootInWriteAction
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity
import org.jetbrains.kotlin.cli.common.messages.MessageCollectorWithDiagnosticId
import org.jetbrains.kotlin.com.intellij.openapi.util.Disposer
import org.jetbrains.kotlin.config.LanguageFeature
import org.jetbrains.kotlin.config.Services
import org.jetbrains.kotlin.platform.CommonPlatforms
import org.jetbrains.kotlin.util.PerformanceManagerImpl

internal fun parseCompilationArguments(args: List<String>, metadataCompilation: Boolean,
	declarationModule: String?, stdlibRowsPath: String?): ClrCompilerArguments {
	val sdkPluginArgs = "-Xdotkt-plugin-arguments="
	val sdkFriendPaths = "-Xdotkt-friend-paths="
	val editOriginsArg = "-Xdotkt-edit-origins="
	val orderedSourceArg = "-Xdotkt-ordered-edit-source="
	val orderedContractArg = "-Xdotkt-ordered-edit-contract="
	val sdkEditArgs = "-Xdotkt-edit-arguments="
	val expanded = args.flatMap { if (it.startsWith(sdkEditArgs)) readSdkArgumentFile(it.removePrefix(sdkEditArgs)) else listOf(it) }
	val (pluginFiles, remainingArgs) = expanded.partition { it.startsWith(sdkPluginArgs) }
	val (friendFiles, nonFriendArgs) = remainingArgs.partition { it.startsWith(sdkFriendPaths) }
	val (editOriginsArgs, otherArgs) = nonFriendArgs.partition { it.startsWith(editOriginsArg) }
	val (orderedSources, remaining) = otherArgs.partition { it.startsWith(orderedSourceArg) }
	val (orderedContracts, pending) = remaining.partition { it.startsWith(orderedContractArg) }
	val boundaryArg = "-Xdotkt-edit-boundary="
	val (boundaries, cliArgs) = pending.partition { it.startsWith(boundaryArg) }
	require(boundaries.size <= 1 && (boundaries.isEmpty() || editOriginsArgs.isNotEmpty())) {
		"An edit boundary requires development edit origins"
	}
	val boundary = boundaries.singleOrNull()?.let { kotc.backend.EditBoundaryContract(it.removePrefix(boundaryArg)) }
	require(editOriginsArgs.size <= 1) { "Specify -Xdotkt-edit-origins at most once" }
	val editOrigins = editOriginsArgs.singleOrNull()?.removePrefix(editOriginsArg)?.let {
		require(it.isNotBlank()) { "Specify a destination for -Xdotkt-edit-origins" }
		java.io.File(it)
	}
	require(orderedSources.size == orderedContracts.size && orderedSources.size <= 1) {
		"Specify at most one paired ordered edit contract and source"
	}
	val orderedEdit = orderedSources.singleOrNull()?.let {
		require(editOrigins != null) { "An ordered edit contract requires development edit origins" }
		kotc.backend.OrderedEditContract.parse(
			java.io.File(it.removePrefix(orderedSourceArg)), orderedContracts.single().removePrefix(orderedContractArg))
	}
	val graphLibrary = "-Xdotkt-edit-graph-library" in cliArgs
	val normalizedArgs = cliArgs.filterNot { it == "-no-stdlib" || it == "-Xdotkt-edit-graph-library" }
	val arguments = parseCommandLineArguments<K2MetadataCompilerArguments>(normalizedArgs)
	for (file in pluginFiles) {
		val tokens = readSdkArgumentFile(file.removePrefix(sdkPluginArgs)).iterator()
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
	for (file in friendFiles) {
		arguments.friendPaths += readSdkArgumentFile(file.removePrefix(sdkFriendPaths))
	}
	// CLR reference KLIBs represent CLR statics with Kotlin metadata's standard static-member flags. Ignore either
	// user spelling after parsing (including spellings expanded from @argfiles): ClrMetadataConfigurationUpdater
	// installs this as a CLR platform capability, not as a manually selected preview language feature.
	arguments.internalArguments = arguments.internalArguments.filterNot {
		it.languageFeature == LanguageFeature.CompanionBlocks || it.languageFeature == LanguageFeature.CompanionExtensions
	}
	arguments.multiPlatform = true
	return ClrCompilerArguments(arguments, metadataCompilation, declarationModule, stdlibRowsPath, editOrigins, graphLibrary, orderedEdit, boundary)
}

// The SDK supplies individual items. Tokenize its Kotlin-quoted files without
// applying the CLI's comma-list grammar to those items.
private fun readSdkArgumentFile(path: String): List<String> {
	val errors = lazy { ArgumentParseErrors() }
	val tokens = preprocessCommandLineArguments(listOf("@$path"), errors)
	require(!errors.isInitialized() || errors.value.argfileErrors.isEmpty()) { errors.value.argfileErrors.joinToString() }
	return tokens
}

/** Run one full module; callers must execute serially in this JVM. */
internal fun executeCompilation(request: ClrCompilerArguments, diagnostics: MessageCollectorWithDiagnosticId): ExitCode {
	val root = Disposer.newDisposable("kotc compilation")
	try {
		val performance = PerformanceManagerImpl(CommonPlatforms.defaultCommonPlatform, "Kotlin/CLR compiler")
		val artifact = ClrCliPipeline(performance).executeAndReturnPipeLineArtifact(request, Services.EMPTY, diagnostics, root)
		// Kotlin can return OK without running the last phase, including when a plugin cancels the pipeline.
		// Neither launcher may publish a successful compilation without a completed CLR output phase.
		if (artifact.exitCode == ExitCode.OK && artifact !is ClrOutputArtifact) {
			diagnostics.report(CompilerMessageSeverity.EXCEPTION, "kotc did not complete its output phase", null, null)
			return ExitCode.INTERNAL_ERROR
		}
		return artifact.exitCode
	} finally {
		// FIR/IR selection tables bridge phases, not invocations. Release them before the worker waits
		// for another request, including when the pipeline never reaches the frontend or BIR emission.
		ClrContextFnTypes.reset()
		ClrStaticOwners.reset()
		SelectedCallDeclarations.reset()
		ClrCompanionExtensions.reset()
		ClrProjectedMemberExtensionProperties.reset()
		PluginCallSites.reset()
		// This also closes upstream's plugin classloader and the KLIB zip cache registered on this root.
		disposeRootInWriteAction(root)
	}
}
