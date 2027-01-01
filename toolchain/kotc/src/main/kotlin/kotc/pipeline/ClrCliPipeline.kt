@file:OptIn(org.jetbrains.kotlin.compiler.plugin.ExperimentalCompilerApi::class)

package kotc.pipeline

import kotc.backend.ClrBackendPhase
import kotc.backend.EditOrigins
import kotc.backend.declarationModuleKey
import kotc.backend.editGraphLibraryKey
import kotc.backend.editOriginsOutputKey
import kotc.backend.normalizeCallableReferences
import kotc.backend.orderedEditContractKey
import org.jetbrains.kotlin.backend.common.phaser.then
import org.jetbrains.kotlin.backend.common.extensions.IrGenerationExtension
import org.jetbrains.kotlin.builtins.DefaultBuiltIns
import org.jetbrains.kotlin.compiler.plugin.getCompilerExtensions
import org.jetbrains.kotlin.cli.common.CLIConfigurationKeys
import org.jetbrains.kotlin.cli.common.ExitCode
import org.jetbrains.kotlin.cli.common.arguments.K2MetadataCompilerArguments
import org.jetbrains.kotlin.cli.common.diagnosticsCollector
import org.jetbrains.kotlin.cli.common.config.addKotlinSourceRoot
import org.jetbrains.kotlin.cli.common.getZipFileSystemAccessor
import org.jetbrains.kotlin.cli.jvm.config.K2MetadataConfigurationKeys
import org.jetbrains.kotlin.cli.jvm.config.addJvmClasspathRoots
import org.jetbrains.kotlin.cli.pipeline.AbstractCliPipeline
import org.jetbrains.kotlin.cli.pipeline.AbstractConfigurationPhase
import org.jetbrains.kotlin.cli.pipeline.ArgumentsPipelineArtifact
import org.jetbrains.kotlin.cli.pipeline.CheckCompilationErrors
import org.jetbrains.kotlin.cli.pipeline.ConfigurationUpdater
import org.jetbrains.kotlin.cli.pipeline.ConfigurationPipelineArtifact
import org.jetbrains.kotlin.cli.pipeline.Fir2IrPipelineArtifact
import org.jetbrains.kotlin.cli.pipeline.PipelineArtifact
import org.jetbrains.kotlin.cli.pipeline.PipelineArtifactWithExitCode
import org.jetbrains.kotlin.cli.pipeline.PipelineContext
import org.jetbrains.kotlin.cli.pipeline.PipelinePhase
import org.jetbrains.kotlin.cli.pipeline.PerformanceNotifications
import org.jetbrains.kotlin.cli.pipeline.metadata.MetadataFrontendPipelineArtifact
import org.jetbrains.kotlin.config.CommonConfigurationKeys
import org.jetbrains.kotlin.config.AnalysisFlag
import org.jetbrains.kotlin.config.AnalysisFlags
import org.jetbrains.kotlin.config.CompilerConfiguration
import org.jetbrains.kotlin.config.LanguageFeature
import org.jetbrains.kotlin.config.LanguageVersionSettings
import org.jetbrains.kotlin.config.languageVersionSettings
import org.jetbrains.kotlin.config.moduleName
import org.jetbrains.kotlin.config.zipFileSystemAccessor
import org.jetbrains.kotlin.config.phaser.CompilerPhase
import org.jetbrains.kotlin.fir.backend.Fir2IrConfiguration
import org.jetbrains.kotlin.fir.backend.Fir2IrExtensions
import org.jetbrains.kotlin.fir.pipeline.Fir2IrActualizedResult
import org.jetbrains.kotlin.fir.pipeline.convertToIrAndActualize
import org.jetbrains.kotlin.ir.backend.js.lower.serialization.ir.JsManglerIr
import org.jetbrains.kotlin.backend.jvm.JvmIrTypeSystemContext
import org.jetbrains.kotlin.metadata.deserialization.BinaryVersion
import org.jetbrains.kotlin.metadata.deserialization.MetadataVersion
import org.jetbrains.kotlin.metadata.jvm.deserialization.JvmProtoBufUtil
import org.jetbrains.kotlin.util.PerformanceManager
import java.io.File

/** Returned only by the CLR pipeline's final BIR or metadata output phase. */
internal class ClrOutputArtifact(
	override val exitCode: ExitCode,
	override val configuration: CompilerConfiguration,
) : PipelineArtifactWithExitCode() {
	@OptIn(PipelineArtifact.CliPipelineInternals::class)
	override fun withCompilerConfiguration(newConfiguration: CompilerConfiguration): ClrOutputArtifact =
		ClrOutputArtifact(exitCode, newConfiguration)
}

internal object ClrMetadataConfigurationPipelinePhase : AbstractConfigurationPhase<ClrCompilerArguments>(
	name = "ClrMetadataConfigurationPipelinePhase",
	postActions = setOf(CheckCompilationErrors.CheckDiagnosticCollector),
	configurationUpdaters = listOf(ClrMetadataConfigurationUpdater),
) {
	override fun createMetadataVersion(versionArray: IntArray): BinaryVersion = MetadataVersion(*versionArray)
}

internal object ClrMetadataConfigurationUpdater : ConfigurationUpdater<ClrCompilerArguments>() {
	@OptIn(org.jetbrains.kotlin.config.MessageCollectorAccess::class)
	override fun fillConfiguration(
		input: ArgumentsPipelineArtifact<ClrCompilerArguments>,
		configuration: CompilerConfiguration,
	) {
		val arguments = input.arguments.metadata
		val formatPrefix = "plugin:dotkt:bir-format="
		val formatOptions = arguments.pluginOptions.orEmpty().filter { it.startsWith(formatPrefix) }
		val formatName = formatOptions.singleOrNull()?.removePrefix(formatPrefix) ?: kotc.bir.BirFileFormat.MESSAGE_PACK.extension
		val format = kotc.bir.BirFileFormat.entries.singleOrNull { it.extension == formatName }
		if (formatOptions.size > 1 || format == null) {
			configuration.getNotNull(CommonConfigurationKeys.MESSAGE_COLLECTOR_KEY).report(
				org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity.ERROR,
				"Specify one BIR format: -P plugin:dotkt:bir-format=json|msgpack",
			)
		} else configuration.put(kotc.bir.BirFileCodec.outputFormat, format)
		configuration.languageVersionSettings = ClrPlatformLanguageVersionSettings(configuration.languageVersionSettings)
		val commonSources = arguments.commonSources?.toSet() ?: emptySet()
		val hmppModuleStructure = configuration.get(CommonConfigurationKeys.HMPP_MODULE_STRUCTURE)
		for (arg in arguments.freeArgs) {
			val moduleName = hmppModuleStructure?.modules?.firstOrNull { arg in it.sources }?.name
			configuration.addKotlinSourceRoot(arg, isCommon = arg in commonSources, hmppModuleName = moduleName)
		}
		arguments.classpath?.let { cp ->
			configuration.addJvmClasspathRoots(cp.split(File.pathSeparatorChar).map(::File))
		}
		configuration.moduleName = arguments.moduleName ?: JvmProtoBufUtil.DEFAULT_MODULE_NAME
		configuration.put(compilerStdlibKlibKey, arguments.stdlibCompilation)
		input.arguments.editOrigins?.let { destination ->
			configuration.put(editGraphLibraryKey, input.arguments.editGraphLibrary)
			if (input.arguments.metadataCompilation || arguments.stdlibCompilation)
				configuration.getNotNull(CommonConfigurationKeys.MESSAGE_COLLECTOR_KEY).report(
					org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity.ERROR,
					"-Xdotkt-edit-origins requires application BIR emission",
				)
			else configuration.put(editOriginsOutputKey, destination)
		}
		input.arguments.editBoundary?.let { configuration.put(kotc.backend.editBoundaryKey, it) }
		input.arguments.orderedEdit?.let { configuration.put(orderedEditContractKey, it) }
		configuration.putIfNotNull(stdlibRowsPathKey, input.arguments.stdlibRowsPath)
		if (!arguments.stdlibCompilation) {
			// Build-owned scalar, independent of the caller's Kotlin module
			// name and lossless for names with plugin-option separators.
			val declarationModule = input.arguments.declarationModule
			if (declarationModule != null && declarationModule.isBlank())
				configuration.getNotNull(CommonConfigurationKeys.MESSAGE_COLLECTOR_KEY).report(
					org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity.ERROR,
					"DOTKT_DECLARATION_MODULE must be non-empty",
				)
			else configuration.put(declarationModuleKey, declarationModule ?: configuration.moduleName!!)
		}
		configuration.put(CLIConfigurationKeys.ALLOW_KOTLIN_PACKAGE, arguments.allowKotlinPackage)
		configuration.put(CLIConfigurationKeys.RENDER_DIAGNOSTIC_INTERNAL_NAME, arguments.renderInternalDiagnosticNames)
		configuration.putIfNotNull(K2MetadataConfigurationKeys.FRIEND_PATHS, arguments.friendPaths?.toList())
		configuration.putIfNotNull(K2MetadataConfigurationKeys.REFINES_PATHS, arguments.refinesPaths?.toList())
		configuration.installClrDiagnosticsPolicy()
		configuration.clrFirClassifierIds().installDiagnosticNames(configuration)
		arguments.destination?.let {
			configuration.put(CLIConfigurationKeys.METADATA_DESTINATION_DIRECTORY, File(it))
		} ?: configuration.getNotNull(CommonConfigurationKeys.MESSAGE_COLLECTOR_KEY).report(
			org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity.ERROR,
			"Specify destination via -d",
		)
		arguments.getZipFileSystemAccessor(
			K2MetadataCompilerArguments::klibZipFileAccessorCacheLimit,
			configuration, input.rootDisposable,
		)?.let { configuration.zipFileSystemAccessor = it }
	}
}

/**
 * Language features that are part of the Kotlin/CLR target contract rather than user-selected previews.
 *
 * Keep the underlying customized-feature and pre-release state intact: exposing the CLR capability through the
 * ordinary `-XXLanguage` channel would incorrectly diagnose every compilation as manually opting into a preview.
 */
private class ClrPlatformLanguageVersionSettings(
	private val delegate: LanguageVersionSettings,
) : LanguageVersionSettings by delegate {
	// Unsigned arrays are ordinary CLR interop types. Keep upstream annotations
	// and every explicit user opt-in; only this platform-owned opt-in is added.
	private val optIns = delegate.getFlag(AnalysisFlags.optIn).let { explicit ->
		if ("kotlin.ExperimentalUnsignedTypes" in explicit) explicit
		else explicit + "kotlin.ExperimentalUnsignedTypes"
	}

	@Suppress("UNCHECKED_CAST")
	override fun <T> getFlag(flag: AnalysisFlag<out T>): T =
		if (flag == AnalysisFlags.optIn) optIns as T else delegate.getFlag(flag)

	private fun platformFeature(feature: LanguageFeature): Boolean = when (feature) {
		LanguageFeature.CompanionBlocks, LanguageFeature.CompanionExtensions -> true
		// DLL projection adds CLR annotations to the core fields. Upstream reads
		// legacy extension fields only when those fields are empty, so both
		// writers must use the same layout even at a lower source language level.
		LanguageFeature.KlibAnnotationsInMetadata -> true
		else -> false
	}

	override fun getFeatureSupport(feature: LanguageFeature): LanguageFeature.State =
		if (platformFeature(feature)) LanguageFeature.State.ENABLED else delegate.getFeatureSupport(feature)

	override fun supportsFeature(feature: LanguageFeature): Boolean =
		platformFeature(feature) || delegate.supportsFeature(feature)
}

class ClrFir2IrPipelineArtifact internal constructor(
	override val result: Fir2IrActualizedResult,
	override val configuration: org.jetbrains.kotlin.config.CompilerConfiguration,
	val pluginSources: kotc.backend.PluginCallableSources? = null,
	internal val editOrigins: EditOrigins? = null,
) : Fir2IrPipelineArtifact() {
	@OptIn(PipelineArtifact.CliPipelineInternals::class)
	override fun withCompilerConfiguration(newConfiguration: org.jetbrains.kotlin.config.CompilerConfiguration): ClrFir2IrPipelineArtifact =
		ClrFir2IrPipelineArtifact(result, newConfiguration, pluginSources, editOrigins)
}

class ClrCommonFir2IrPipelinePhase(private val publishDeclarations: Boolean) :
	PipelinePhase<MetadataFrontendPipelineArtifact, ClrFir2IrPipelineArtifact>(
	name = "ClrCommonFir2IrPipelinePhase",
	preActions = setOf(PerformanceNotifications.TranslationToIrStarted),
	postActions = setOf(PerformanceNotifications.TranslationToIrFinished, CheckCompilationErrors.CheckDiagnosticCollector),
) {
	override fun executePhase(input: MetadataFrontendPipelineArtifact): ClrFir2IrPipelineArtifact {
		val extensions = input.configuration.getCompilerExtensions(IrGenerationExtension)
		val sourceCapture = if (publishDeclarations) kotc.backend.PluginCallableSources(input) else null
		val editOrigins = input.configuration.get(editOriginsOutputKey)?.let {
			EditOrigins(input, input.configuration.get(orderedEditContractKey))
		}
		val fir2IrResult = input.frontendOutput.convertToIrAndActualize(
			Fir2IrExtensions.Default,
			Fir2IrConfiguration.forKlibCompilation(input.configuration, input.configuration.diagnosticsCollector),
			irGeneratorExtensions = listOfNotNull(editOrigins) + if (extensions.isEmpty()) emptyList()
			else listOfNotNull(sourceCapture) + kotc.frontend.PluginCallSites.guard(extensions) + kotc.frontend.PluginDeclarationNormalization,
			irMangler = JsManglerIr,
			visibilityConverter = ClrFir2IrVisibilityConverter,
			kotlinBuiltIns = DefaultBuiltIns.Instance,
			// Pair the flexible-type annotation producer below with its type-system reader. The common
			// context treats the annotated upper bound as rigid and loses valid platform-type override edges.
			typeSystemContextProvider = ::JvmIrTypeSystemContext,
			// Install the special-annotations provider so Fir2Ir attaches the `@kotlin.internal.ir.FlexibleNullability`
			// marker onto a platform/flexible IR type `T!` (`(T..T?)`). Without it the flexible upper bound collapses to
			// a plain `T?` indistinguishable from a genuine user `Int?`, so a dll2klib-projected `[MaybeNull]` value-type
			// getter (`ThreadLocal<Int>.Value`) would serialize as `nullable(kotlin.Int)` → bir2cir `Nullable<Int32>`
			// instead of the correct bare `int32` (#8). BirEmitterTypes reads the marker to emit `{t:oblivious}`.
			createSpecialAnnotationsProvider = { org.jetbrains.kotlin.backend.jvm.JvmIrSpecialAnnotationSymbolProvider(it) },
			extraActualDeclarationExtractorsInitializer = { emptyList() },
		)
		kotc.frontend.ClrStaticOwners.convertTypes { type ->
			with(fir2IrResult.components.typeConverter) { type.toIrType() }
		}
		// Attach FIR selections to the same forwarding calls that capture analysis and BIR emission visit.
		fir2IrResult.irModuleFragment.normalizeCallableReferences(editOrigins)
		kotc.frontend.SelectedCallDeclarations.convertDeclarations(fir2IrResult)
		editOrigins?.selectSurvivors(fir2IrResult.irModuleFragment)
		return ClrFir2IrPipelineArtifact(fir2IrResult, input.configuration, sourceCapture, editOrigins)
	}
}

/**
 * Kotlin/CLR compiler driver.
 *
 * The app/native CLI adapters use the official session factories and FIR2IR for KLIB/common
 * dependencies. The glue installs CLR imports/scopes, preserves the common/platform module split,
 * and selects the declared KLIB string-table decoder before resolution. Kotlin's declaration
 * deserializers and frontend semantics remain upstream; the final backend emits BIR.
 * See [ClrAppFrontendPipelinePhase] and [prepareClrNativeSessions].
 */
internal class ClrCliPipeline(
	override val defaultPerformanceManager: PerformanceManager,
) : AbstractCliPipeline<ClrCompilerArguments>() {
	override fun createCompoundPhase(
		arguments: ClrCompilerArguments,
	): CompilerPhase<PipelineContext, ArgumentsPipelineArtifact<ClrCompilerArguments>, *> =
		when {
			// Build the CLR frontend stdlib KLIB itself: common+clr fragment-actualized FIR -> Fir2Ir (for
			// real constant folding) -> metadata klib. See ClrMetadataKlibPipeline.kt for why this needs its
			// own serializer rather than the stock MetadataKlibSerializerPhase.
			arguments.metadataCompilation ->
				ClrMetadataConfigurationPipelinePhase then
					ClrStdlibFrontendPipelinePhase then
					ClrMetadataKlibFir2IrPhase then
					ClrMetadataKlibSerializerPhase
			// Compiling the CLR stdlib ITSELF (`-Xstdlib-compilation`): the fragment-actualized common+clr source
			// frontend (stdlib self-build needs real bodies the frontend klib does not carry). Checked AFTER the
			// klib branch — `build-stdlib-klib.sh` also passes `-Xstdlib-compilation`, so the klib build must win.
			arguments.metadata.stdlibCompilation ->
				ClrMetadataConfigurationPipelinePhase then
					ClrStdlibFrontendPipelinePhase then
					ClrCommonFir2IrPipelinePhase(publishDeclarations = false) then
					ClrBackendPhase
			else ->
				ClrMetadataConfigurationPipelinePhase then
					ClrAppFrontendPipelinePhase then
					ClrCommonFir2IrPipelinePhase(publishDeclarations = true) then
					ClrBackendPhase
		}
}
