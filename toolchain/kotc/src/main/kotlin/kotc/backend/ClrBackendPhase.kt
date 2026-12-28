package kotc.backend

import org.jetbrains.kotlin.backend.common.lower.VersionOverloadsLowering
import org.jetbrains.kotlin.builtins.StandardNames
import org.jetbrains.kotlin.cli.common.ExitCode
import org.jetbrains.kotlin.cli.common.CLIConfigurationKeys
import org.jetbrains.kotlin.cli.pipeline.CheckCompilationErrors
import org.jetbrains.kotlin.cli.pipeline.PipelineArtifact
import org.jetbrains.kotlin.cli.pipeline.PipelineArtifactWithExitCode
import org.jetbrains.kotlin.cli.pipeline.PipelinePhase
import org.jetbrains.kotlin.config.CompilerConfiguration
import org.jetbrains.kotlin.config.CompilerConfigurationKey
import org.jetbrains.kotlin.config.JVMConfigurationKeys
import org.jetbrains.kotlin.config.MavenComparableVersion
import org.jetbrains.kotlin.fir.pipeline.Fir2IrActualizedResult
import org.jetbrains.kotlin.ir.IrStatement
import org.jetbrains.kotlin.ir.declarations.IrDeclarationOrigin
import org.jetbrains.kotlin.ir.declarations.IrFunction
import org.jetbrains.kotlin.ir.declarations.IrSimpleFunction
import org.jetbrains.kotlin.ir.util.hasAnnotation
import java.io.File
import java.security.MessageDigest
import java.util.TreeMap

// The build assigns this Kotlin compilation's identity domain, not a type's
// physical representation. The standalone stdlib builds leave it absent:
// its frontend KLIB, reference DLL and runtime DLL are one source module.
internal val declarationModuleKey = CompilerConfigurationKey<String>("DotKt source declaration module")

/** Final artifact of the CLR pipeline. Carries the process exit code. */
class ClrBackendArtifact(
	override val exitCode: ExitCode,
	override val configuration: CompilerConfiguration,
) : PipelineArtifactWithExitCode() {
	@OptIn(PipelineArtifact.CliPipelineInternals::class)
	override fun withCompilerConfiguration(newConfiguration: CompilerConfiguration): ClrBackendArtifact =
		ClrBackendArtifact(exitCode, newConfiguration)
}

/**
 * The one phase we own. Everything before it (Configuration / Frontend / Fir2Ir) is the stock
 * JVM pipeline, so by the time we get here [input] already holds fully-resolved Kotlin IR.
 *
 * It walks each file to emit BIR — the portable backend IR
 * consumed by bir2cir before ilemit emits CIL. See docs/architecture.md.
 */
object ClrBackendPhase : PipelinePhase<kotc.pipeline.ClrFir2IrPipelineArtifact, ClrBackendArtifact>(
	name = "ClrBackendPhase",
	postActions = setOf(CheckCompilationErrors.CheckDiagnosticCollector),
) {
	override fun executePhase(input: kotc.pipeline.ClrFir2IrPipelineArtifact): ClrBackendArtifact {
		return emit(input.result, input.configuration, input.pluginSources, input.editOrigins)
	}
}

@OptIn(org.jetbrains.kotlin.config.MessageCollectorAccess::class)
private fun emit(result: Fir2IrActualizedResult, configuration: CompilerConfiguration,
    pluginSources: PluginCallableSources?, editOrigins: EditOrigins?): ClrBackendArtifact {
		val moduleFragment = result.irModuleFragment
		val outputDir = configuration?.get(JVMConfigurationKeys.OUTPUT_DIRECTORY)
			?: configuration?.get(CLIConfigurationKeys.METADATA_DESTINATION_DIRECTORY)
			?: File("build/clr-out").also { it.mkdirs() }
		outputDir.mkdirs()
		val format = configuration.get(kotc.bir.BirFileCodec.outputFormat) ?: kotc.bir.BirFileFormat.MESSAGE_PACK

		val messageCollector = configuration?.get(
			org.jetbrains.kotlin.config.CommonConfigurationKeys.MESSAGE_COLLECTOR_KEY)
		val compilerStdlibSource = configuration.get(kotc.pipeline.compilerStdlibKlibKey) == true
		val bir = BirEmitter(messageCollector, result.irBuiltIns, moduleFragment.files.toSet(),
			configuration.get(declarationModuleKey), compilerStdlibSource)
		bir.editOrigins = editOrigins
		if (compilerStdlibSource) bir.stdlibBuiltInRoles = StdlibBuiltInRoles.select(result)
		bir.importedBinding = result.components.annotationsFromPluginRegistrar::getCustomMetadataExtension
		bir.classifierIds = configuration.get(kotc.pipeline.clrFirClassifierIdsKey)
		bir.constructedOverrides = kotc.frontend.FirOverrideConstructions(result.components)
		// Keep the FIR surface unchanged. The upstream wrappers are binary entry points;
		// their calls already reference the original symbol and carry omitted arguments.
		val versionOverloads = object : VersionOverloadsLowering(result.irBuiltIns.irFactory, result.irBuiltIns) {
			override fun visitFunction(declaration: IrFunction): IrStatement {
				// Like FIR, visit only versioned declarations. An unrelated CLR override
				// can have a different receiver layout from its inherited IR symbol;
				// Kotlin's default-value walk assumes identical parameter indices.
				// Generated data-class copy takes its versions from the constructor.
				if (declaration is IrSimpleFunction && declaration.isFakeOverride) return declaration
				if (declaration.origin != IrDeclarationOrigin.GENERATED_DATA_CLASS_MEMBER &&
					declaration.parameters.none { it.hasAnnotation(StandardNames.FqNames.introducedAt) }) return declaration
				return super.visitFunction(declaration)
			}

			override fun generateWrapper(original: IrFunction, version: MavenComparableVersion?, includedParams: BooleanArray): IrFunction =
				super.generateWrapper(original, version, includedParams).also { wrapper ->
					bir.versionTargets[wrapper] = original
				}
		}
		moduleFragment.files.forEach(versionOverloads::lower)
		// Ref cells and anonymous object identities belong to their declarations, not to the
		// emission frame that happens to project them (e.g. an omitted default at a call site).
		bir.indexModule(moduleFragment)
		var metadata = pluginSources?.metadata(result, bir)
		// MSBuild treats artifact paths case-insensitively even on Linux. Reserve each emitted stem,
		// including generated suffixes: another source can itself be named Foo__2.kt.
		val usedNames = TreeMap<String, Int>(String.CASE_INSENSITIVE_ORDER)
		fun artifactStem(source: String): String {
			// Leave room for the suffix and codec extension in a 255-byte path component.
			// Non-ASCII case pairs can differ between the JDK, .NET and the filesystem.
			val base = if (source.length <= 220 && source.all { it.code < 128 }) source else "source"
			var index = usedNames.putIfAbsent(base, 1) ?: return base
			var candidate: String
			do { candidate = "${base}__${++index}" } while (usedNames.putIfAbsent(candidate, 1) != null)
			usedNames[base] = index
			return candidate
		}
		// Per-FILE resilience: an unexpected exception while emitting ONE file must NOT abort the whole loop. The loop
		// walks `moduleFragment.files` in order, so a raw throw (e.g. a mis-shaped-call NPE) silently dropped EVERY file
		// after the offender — the stdlib build lost ~120 type-defs (Sequence/PrimitiveIterators/Continuation/… all live
		// after Maps.kt) yet still reported "success" because the earlier files had already written BIR. Catch, report the
		// crash as a compile ERROR (so the build fails loudly + names the file), and continue so the remaining files still
		// emit and the failure is a single clear diagnostic instead of a catastrophic cascade.
		var crashed = false
		val editReport = editOrigins?.let { configuration.getNotNull(editOriginsOutputKey).absoluteFile.normalize() }
		val birOutputs = editOrigins?.let { mutableListOf<EditBirOutput>() }
		for (irFile in moduleFragment.files) {
			try {
				val birFile = bir.emitFile(irFile, includeMetadata = metadata != null)
				if (birFile != null) {
					val baseName = artifactStem(File(irFile.fileEntry.name).name.removeSuffix(".kt"))
					val output = File(outputDir, "$baseName.bir.${format.extension}")
					if (editReport != null) require(!editOriginPathsOverlap(editReport, output)) {
						"Edit origins destination overlaps the BIR output ${output.name}"
					}
					val digest = birOutputs?.let { MessageDigest.getInstance("SHA-256") }
					kotc.bir.BirFileCodec.write(output, birFile.copy(kotlinMetadata = metadata), format, digest,
						editOrigins?.inlineCarrierAddresses(output.name))
					birOutputs?.add(EditBirOutput(output.name, checkNotNull(digest).digest().toHexString()))
					metadata = null
				}
			} catch (e: Throwable) {
				crashed = true
				messageCollector?.report(
					org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity.ERROR,
					"BIR emit crashed for ${irFile.fileEntry.name}: ${e.javaClass.simpleName}: ${e.message}")
			}
		}
		if (!bir.hadError && !crashed && messageCollector?.hasErrors() != true && editOrigins != null) {
			try {
				editOrigins.write(checkNotNull(editReport), checkNotNull(birOutputs))
			} catch (e: Exception) {
				crashed = true
				messageCollector?.report(org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity.ERROR,
					"Could not write edit origins: ${e.message}")
			}
		}

		// An unsupported construct was reported (with source location), or a file crashed -> fail the compile here, so the
		// build stops with a clear diagnostic instead of producing BIR that crashes ilemit downstream.
		return ClrBackendArtifact(if (bir.hadError || crashed) ExitCode.COMPILATION_ERROR else ExitCode.OK, configuration)
}
