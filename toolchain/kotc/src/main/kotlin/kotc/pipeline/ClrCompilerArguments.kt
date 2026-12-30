package kotc.pipeline

import kotc.backend.EditBoundaryContract
import kotc.backend.OrderedEditContract
import org.jetbrains.kotlin.cli.common.arguments.CommonCompilerArguments
import org.jetbrains.kotlin.cli.common.arguments.CommonCompilerArgumentsConfigurator
import org.jetbrains.kotlin.cli.common.arguments.K2MetadataCompilerArguments
import org.jetbrains.kotlin.cli.common.arguments.copyCommonCompilerArguments
import org.jetbrains.kotlin.config.AnalysisFlag
import org.jetbrains.kotlin.config.AnalysisFlags
import org.jetbrains.kotlin.config.LanguageFeature
import org.jetbrains.kotlin.config.LanguageVersion
import java.io.File

// Keep Kotlin's metadata CLI argument model and configurator. Adapt only the
// analysis mode at initial setup, before the CLI processes plugin options.
internal class ClrCompilerArguments private constructor(
	val metadata: K2MetadataCompilerArguments,
	val metadataCompilation: Boolean,
	val declarationModule: String?,
	val stdlibRowsPath: String?,
	val editOrigins: File?,
	val editGraphLibrary: Boolean,
	val orderedEdit: OrderedEditContract?,
	val editBoundary: EditBoundaryContract?,
	source: CommonCompilerArguments,
) : CommonCompilerArguments() {
	constructor(metadata: K2MetadataCompilerArguments, metadataCompilation: Boolean,
		declarationModule: String? = null, stdlibRowsPath: String? = null, editOrigins: File? = null,
		editGraphLibrary: Boolean = false,
		orderedEdit: OrderedEditContract? = null, editBoundary: EditBoundaryContract? = null) :
		this(metadata, metadataCompilation, declarationModule, stdlibRowsPath, editOrigins, editGraphLibrary, orderedEdit, editBoundary, metadata)

	init {
		copyCommonCompilerArguments(source, this)
		errors = source.errors
		explicitArguments = source.explicitArguments
	}

	@Transient
	override val configurator = object : CommonCompilerArgumentsConfigurator() {
		override fun configureAnalysisFlags(arguments: CommonCompilerArguments, reporter: Reporter, languageVersion: LanguageVersion):
			MutableMap<AnalysisFlag<*>, Any> =
			metadata.configurator.configureAnalysisFlags(metadata, reporter, languageVersion)
				.apply { put(AnalysisFlags.metadataCompilation, metadataCompilation) }

		override fun configureLanguageFeatures(arguments: CommonCompilerArguments, reporter: Reporter, languageVersion: LanguageVersion):
			MutableMap<LanguageFeature, LanguageFeature.State> =
			metadata.configurator.configureLanguageFeatures(metadata, reporter, languageVersion)
	}

	override fun copyOf() = ClrCompilerArguments(metadata, metadataCompilation, declarationModule, stdlibRowsPath, editOrigins, editGraphLibrary, orderedEdit, editBoundary, this)
}
