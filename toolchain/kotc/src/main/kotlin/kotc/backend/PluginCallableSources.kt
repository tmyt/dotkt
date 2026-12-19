@file:OptIn(org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI::class, org.jetbrains.kotlin.fir.symbols.SymbolInternals::class)

package kotc.backend

import kotc.bir.SourceCallable
import kotc.bir.SourceClassifier
import kotc.bir.SourceAnnotationSite
import kotc.bir.SourceDeclarationAnnotations
import org.jetbrains.kotlin.backend.common.extensions.IrGenerationExtension
import org.jetbrains.kotlin.backend.common.extensions.IrPluginContext
import org.jetbrains.kotlin.cli.pipeline.metadata.MetadataFrontendPipelineArtifact
import org.jetbrains.kotlin.config.languageVersionSettings
import org.jetbrains.kotlin.descriptors.Visibilities
import org.jetbrains.kotlin.fir.backend.FirMetadataSource
import org.jetbrains.kotlin.fir.declarations.FirClass
import org.jetbrains.kotlin.fir.declarations.FirCallableDeclaration
import org.jetbrains.kotlin.fir.declarations.FirConstructor
import org.jetbrains.kotlin.fir.declarations.FirNamedFunction
import org.jetbrains.kotlin.fir.declarations.FirProperty
import org.jetbrains.kotlin.fir.declarations.nonSourceAnnotations
import org.jetbrains.kotlin.fir.pipeline.Fir2IrActualizedResult
import org.jetbrains.kotlin.fir.resolve.providers.firProvider
import org.jetbrains.kotlin.fir.serialization.FirElementSerializer
import org.jetbrains.kotlin.fir.serialization.FirKLibSerializerExtension
import org.jetbrains.kotlin.fir.serialization.TypeApproximatorForMetadataSerializer
import org.jetbrains.kotlin.ir.declarations.*
import org.jetbrains.kotlin.metadata.ProtoBuf
import org.jetbrains.kotlin.metadata.deserialization.NameResolverImpl
import org.jetbrains.kotlin.metadata.deserialization.TypeTable
import org.jetbrains.kotlin.util.metadataVersion

/** Associate source annotations, and pre-plugin signatures when required, with Kotlin declaration identities. */
class PluginCallableSources internal constructor(private val frontend: MetadataFrontendPipelineArtifact) : IrGenerationExtension {
    private data class Original(val function: IrSimpleFunction, val property: IrProperty?, val owners: List<FirClass>)
    private val originals = mutableMapOf<FirCallableDeclaration, Original>()
    private val bindings = mutableMapOf<FirCallableDeclaration, IrFunction>()

    internal fun metadata(result: Fir2IrActualizedResult, emitter: BirEmitter): String? =
        if (frontend.configuration.get(declarationModuleKey) == null) null
        else serializeDeclarations(frontend, result, bindings, emitter)

    private fun IrFunction.fir(): FirCallableDeclaration? {
        val property = (this as? IrSimpleFunction)?.correspondingPropertySymbol?.owner
        return if (property?.getter === this) (property.metadata as? FirMetadataSource.Property)?.fir
            else (metadata as? FirMetadataSource.Function)?.fir
    }

    private fun visit(container: IrDeclarationContainer, owners: List<FirClass>, action: (IrFunction, List<FirClass>) -> Unit) {
        for (decl in container.declarations) {
            if (decl is IrDeclarationWithVisibility && Visibilities.isPrivate(decl.visibility.delegate)) continue
            when (decl) {
                is IrSimpleFunction -> if (!decl.isFakeOverride) action(decl, owners)
                is IrConstructor -> action(decl, owners)
                is IrProperty -> decl.getter?.takeUnless { it.isFakeOverride || Visibilities.isPrivate(it.visibility.delegate) }
                    ?.let { action(it, owners) }
                is IrClass -> {
                    val owner = (decl.metadata as? FirMetadataSource.Class)?.fir as? FirClass
                    // Static nesting starts a fresh generic frame; only inner classes capture enclosing parameters.
                    visit(decl, when {
                        owner == null -> owners
                        decl.isInner -> owners + owner
                        else -> listOf(owner)
                    }, action)
                }
            }
        }
    }

    override fun generate(moduleFragment: IrModuleFragment, pluginContext: IrPluginContext) {
        for (file in moduleFragment.files) visit(file, emptyList()) { fn, owners ->
            if (fn is IrSimpleFunction)
                fn.fir()?.let { originals[it] = Original(fn, fn.correspondingPropertySymbol?.owner, owners) }
        }
    }

    internal data class FileSources(val callables: List<SourceCallable>, val annotations: List<SourceDeclarationAnnotations>)

    internal fun select(result: Fir2IrActualizedResult): (IrFile, BirEmitter) -> FileSources {
        val live = mutableMapOf<IrFunction, IrFile>()
        val postPlugin = mutableListOf<Triple<IrFunction, FirCallableDeclaration, List<FirClass>>>()
        val representatives = mutableMapOf<FirCallableDeclaration, MutableList<IrSimpleFunction>>()
        for (file in result.irModuleFragment.files) visit(file, emptyList()) { fn, owners ->
            live[fn] = file
            fn.fir()?.let {
                if (fn is IrSimpleFunction && originals.isNotEmpty()) representatives.getOrPut(it) { mutableListOf() }.add(fn)
                postPlugin += Triple(fn, it, owners)
            }
        }
        val selected = originals.mapNotNull { (source, original) ->
            val candidates = representatives[source].orEmpty()
            val livePropertyGetter = original.property?.getter?.takeIf { it in live && it.correspondingPropertySymbol == original.property.symbol }
            val fn = when {
                livePropertyGetter != null -> livePropertyGetter
                original.function in candidates -> original.function // A helper may have copied its metadata.
                candidates.size == 1 -> candidates.single() // A replacement may have moved the metadata.
                candidates.isEmpty() -> original.function.takeIf { it in live } ?: return@mapNotNull null
                else -> error("Multiple IR replacements claim the Kotlin declaration ${source.symbol}")
            }
            Triple(fn, source, original.owners)
        }
        val preservedSources = selected.mapTo(hashSetOf()) { it.second }
        val ordinary = postPlugin.filter { it.second !in preservedSources }.groupBy { live.getValue(it.first) }
        val transformed = selected.groupBy { live.getValue(it.first) }
        for ((function, source) in ordinary.values.flatten() + selected)
            bindings[source] = function

        // A plugin can change a type-use annotation without changing IrType equality. FIR (including
        // registered metadata annotations), not a comparison of IR shapes, owns the projected signature.
        val additional = result.components.annotationsFromPluginRegistrar.createAdditionalMetadataProvider()
        fun <T> serialize(source: FirCallableDeclaration, owners: List<FirClass>,
            project: (FirKLibSerializerExtension, FirElementSerializer, () -> TypeAliasDeclarations.Projection) -> T): T {
            val module = frontend.frontendOutput.outputs.single { it.session === source.moduleData.session }
            val session = module.session
            val configuration = frontend.configuration
            val extension = FirKLibSerializerExtension(session, module.scopeSession, session.firProvider,
                configuration.metadataVersion(), false, additional)
            val approximator = TypeApproximatorForMetadataSerializer(session)
            val settings = configuration.languageVersionSettings
            val serializer = owners.fold(FirElementSerializer.createTopLevel(session, module.scopeSession,
                extension, approximator, settings, false)) { parent, owner ->
                FirElementSerializer.create(session, module.scopeSession, owner, extension, parent, approximator, settings, false)
            }
            fun projection(): TypeAliasDeclarations.Projection {
                val (strings, classifiers) = extension.stringTable.buildProto()
                return TypeAliasDeclarations.Projection(NameResolverImpl(strings, classifiers),
                    TypeAliasDeclarations.classifierIdentity(frontend, session))
            }
            return project(extension, serializer, ::projection)
        }
        return { file, emitter ->
            fun fieldProperty(fn: IrFunction, source: FirCallableDeclaration): SourceClassifier? {
                if (source !is FirProperty || fn !is IrSimpleFunction) return null
                val property = fn.correspondingPropertySymbol?.owner ?: return null
                val field = if (property.parent is IrFile) !emitter.accessorRoutedTopLevelProperty(property)
                    else property.isConst || emitter.isClrField(property)
                if (!field || emitter.companionReceiverType(property) != null) return null
                val callableId = source.symbol.callableId ?: return null
                return SourceClassifier(callableId.packageName.asString(),
                    callableId.classId?.relativeClassName?.pathSegments()?.map { it.asString() }.orEmpty(),
                    callableId.callableName.asString())
            }

            val signatureSources = transformed[file].orEmpty().mapNotNull { (fn, source, owners) ->
                if (fieldProperty(fn, source) != null) return@mapNotNull null
                val target = emitter.declarationIdForPhysicalAllocation(fn) ?: return@mapNotNull null
                serialize(source, owners) { _, serializer, projection ->
                    fun types(table: ProtoBuf.TypeTable? = null) =
                        TypeTable(table ?: serializer.typeTable.serialize() ?: ProtoBuf.TypeTable.getDefaultInstance())
                    val (signature, sites) = when (source) {
                        is FirNamedFunction -> {
                            val proto = checkNotNull(serializer.functionProto(source)).build()
                            val reader = projection()
                            reader.callable(target, proto, types(proto.typeTable.takeIf { proto.hasTypeTable() })) to
                                reader.functionSites(proto)
                        }
                        is FirProperty -> {
                            val proto = checkNotNull(serializer.propertyProto(source)).build()
                            val reader = projection()
                            reader.property(target, proto, types()) to reader.propertySites(proto)
                        }
                        else -> error("Unexpected source callable ${source.symbol}")
                    }
                    signature to sites.takeIf { it.isNotEmpty() }?.let {
                        SourceDeclarationAnnotations(declarationId = target, sites = it)
                    }
                }
            }

            val annotations = (ordinary[file].orEmpty() + transformed[file].orEmpty().filter { (fn, source, _) ->
                fieldProperty(fn, source) != null
            }).mapNotNull { (fn, source, owners) ->
                if (!hasDeclarationAnnotations(source)) return@mapNotNull null
                val field = fieldProperty(fn, source)
                val target = if (field == null) emitter.declarationIdForPhysicalAllocation(fn) ?: return@mapNotNull null else null
                val sites = serialize(source, owners) { extension, serializer, projection ->
                    when (source) {
                        is FirNamedFunction -> checkNotNull(serializer.functionProto(source)).build().let { projection().functionSites(it) }
                        is FirProperty -> checkNotNull(serializer.propertyProto(source)).build().let { projection().propertySites(it) }
                        is FirConstructor -> {
                            val session = source.moduleData.session
                            val encode = { annotation: org.jetbrains.kotlin.fir.expressions.FirAnnotation ->
                                extension.annotationSerializer.serializeAnnotation(annotation)
                            }
                            val ctor = source.nonSourceAnnotations(session).mapNotNull(encode)
                            val parameters = source.valueParameters.map { it.nonSourceAnnotations(session).mapNotNull(encode) }
                            val projected = projection()
                            buildList {
                                if (ctor.isNotEmpty()) add(SourceAnnotationSite("declaration", annotations = ctor.map(projected::annotation)))
                                parameters.forEachIndexed { index, list ->
                                    if (list.isNotEmpty()) add(SourceAnnotationSite("valueParameter", index = index,
                                        annotations = list.map(projected::annotation)))
                                }
                            }
                        }
                        else -> emptyList()
                    }
                }
                if (sites.isEmpty()) null else SourceDeclarationAnnotations(declarationId = target, fieldProperty = field, sites = sites)
            }
            FileSources(signatureSources.map { it.first }, annotations + signatureSources.mapNotNull { it.second })
        }
    }

    private fun hasDeclarationAnnotations(source: FirCallableDeclaration): Boolean {
        if (source.annotations.isNotEmpty() || source.receiverParameter?.annotations?.isNotEmpty() == true ||
            source.typeParameters.any { it.symbol.fir.annotations.isNotEmpty() }) return true
        return when (source) {
            is FirNamedFunction -> (source.valueParameters + source.contextParameters).any { it.annotations.isNotEmpty() }
            is FirConstructor -> source.valueParameters.any { it.annotations.isNotEmpty() }
            is FirProperty -> source.getter?.annotations?.isNotEmpty() == true || source.setter?.annotations?.isNotEmpty() == true ||
                source.setter?.valueParameters?.any { it.annotations.isNotEmpty() } == true ||
                source.backingField?.annotations?.isNotEmpty() == true || source.contextParameters.any { it.annotations.isNotEmpty() }
            else -> false
        }
    }
}
