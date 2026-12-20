package kotc.backend

import kotc.pipeline.ClrKlibScopeCodec
import org.jetbrains.kotlin.cli.pipeline.metadata.MetadataFrontendPipelineArtifact
import org.jetbrains.kotlin.config.languageVersionSettings
import org.jetbrains.kotlin.descriptors.ClassKind
import org.jetbrains.kotlin.fir.backend.utils.extractFirDeclarations
import org.jetbrains.kotlin.fir.declarations.FirCallableDeclaration
import org.jetbrains.kotlin.fir.declarations.FirDeclaration
import org.jetbrains.kotlin.fir.declarations.FirRegularClass
import org.jetbrains.kotlin.fir.moduleData
import org.jetbrains.kotlin.fir.pipeline.Fir2IrActualizedResult
import org.jetbrains.kotlin.fir.pipeline.Fir2KlibMetadataSerializer
import org.jetbrains.kotlin.fir.serialization.FirAdditionalMetadataProvider
import org.jetbrains.kotlin.fir.serialization.FirElementSerializer
import org.jetbrains.kotlin.fir.serialization.TypeApproximatorForMetadataSerializer
import org.jetbrains.kotlin.fir.serialization.isNotPrivateOrShouldBeSerialized
import org.jetbrains.kotlin.fir.serialization.FirKLibSerializerExtension
import org.jetbrains.kotlin.fir.serialization.serializeSingleFirFile
import org.jetbrains.kotlin.ir.declarations.IrFunction
import org.jetbrains.kotlin.ir.declarations.IrSimpleFunction
import org.jetbrains.kotlin.ir.declarations.IrFile
import org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI
import org.jetbrains.kotlin.library.metadata.KlibMetadataHeaderFlags
import org.jetbrains.kotlin.library.metadata.KlibMetadataProtoBuf
import org.jetbrains.kotlin.util.metadataVersion
import org.msgpack.core.MessagePack
import java.util.Base64

/** Let the upstream serializer associate declarations with the selected IR symbols. No
 * matching by declaration order or by the (possibly plugin-modified) physical signature. */
@OptIn(UnsafeDuringIrConstructionAPI::class, org.jetbrains.kotlin.fir.declarations.DirectDeclarationsAccess::class)
internal fun serializeDeclarations(
    frontend: MetadataFrontendPipelineArtifact,
    result: Fir2IrActualizedResult,
    targets: Map<FirCallableDeclaration, IrFunction>,
    emitter: BirEmitter,
): String {
    val configuration = frontend.configuration
    val authority = configuration.getNotNull(declarationModuleKey)
    val components = result.components
    val plugins = components.annotationsFromPluginRegistrar.createAdditionalMetadataProvider()
    val links = object : FirAdditionalMetadataProvider() {
        override fun findGeneratedAnnotationsFor(declaration: FirDeclaration) = plugins.findGeneratedAnnotationsFor(declaration)
        override fun hasGeneratedAnnotationsFor(declaration: FirDeclaration) = plugins.hasGeneratedAnnotationsFor(declaration)
        override fun findMetadataExtensionsFor(declaration: FirDeclaration): Map<String, ByteArray> {
            val data = plugins.findMetadataExtensionsFor(declaration)
            val target = targets[declaration] ?: return data
            val property = (target as? IrSimpleFunction)?.correspondingPropertySymbol?.owner
            if (property != null && emitter.companionReceiverType(property) == null &&
                (if (property.parent is IrFile) !emitter.accessorRoutedTopLevelProperty(property)
                 else property.isConst || emitter.isClrField(property)))
                return data + ("dotkt.field" to emitter.storageDeclarationId(property, "property").encodeToByteArray())
            val id = emitter.declarationIdForPhysicalAllocation(target) ?: return data
            val setter = property?.setter?.let { emitter.declarationIdForPhysicalAllocation(it) }
            val bound = data + ("dotkt.binding" to id.encodeToByteArray())
            return if (setter == null) bound else bound + ("dotkt.setter" to setter.encodeToByteArray())
        }
    }
    val settings = configuration.languageVersionSettings
    val actualized = result.irActualizedResult?.actualizedExpectDeclarations?.extractFirDeclarations()
    val serializer = Fir2KlibMetadataSerializer(configuration, frontend.frontendOutput.outputs, result, produceHeaderKlib = true)
    val parts = mutableListOf<ByteArray>()
    val packages = sortedSetOf<String>()
    serializer.forEachFile { _, _, file, _, packageName ->
        val extension = FirKLibSerializerExtension(components.session, components.scopeSession, components.firProvider,
            configuration.metadataVersion(), false, links)
        // Header serialization skips private classes. An annotation and its
        // enclosing classes can still participate in public API (e.g. opt-in
        // and DSL markers). Serialize those declarations with the same tables,
        // without exposing unrelated private callables or changing visibility.
        val hidden = mutableListOf<FirRegularClass>()
        fun collect(klass: FirRegularClass, enclosingHidden: Boolean): Boolean {
            val omitted = enclosingHidden || !klass.isNotPrivateOrShouldBeSerialized(true)
            var needed = klass.classKind == ClassKind.ANNOTATION_CLASS
            for (member in klass.declarations)
                if (member is FirRegularClass && collect(member, omitted)) needed = true
            if (omitted && needed) hidden += klass
            return needed
        }
        for (decl in file.declarations) if (decl is FirRegularClass) collect(decl, false)
        val extra = hidden.map { klass ->
            FirElementSerializer.create(components.session, components.scopeSession, klass, extension,
                null, TypeApproximatorForMetadataSerializer(components.session), settings, produceHeaderKlib = true)
                .classProto(klass, file).build()
        }
        val headerPart = serializeSingleFirFile(file, components.session, components.scopeSession,
            actualized, extension, settings, produceHeaderKlib = true)
        val fragment = if (extra.isEmpty()) headerPart else headerPart.toBuilder().apply {
            for (proto in extra) {
                addClass_(proto)
                addExtension(KlibMetadataProtoBuf.className, proto.fqName)
            }
            setExtension(KlibMetadataProtoBuf.isEmpty, false)
        }.build()
        val selection = TypeAliasDeclarations.classifierIdentity(frontend, file.moduleData.session)
        val scoped = ClrKlibScopeCodec.encode(fragment, authority, selection)
        // Preserve UTF-16 code units before protobuf's UTF-8 writer can replace
        // lone surrogates. Use the same indexed string-table transport as KLIB.
        val strings = scoped.strings.toBuilder()
        val utf8 = Charsets.UTF_8.newEncoder()
        val escaped = mutableListOf<Int>()
        for (index in 0 until strings.stringCount) {
            val text = strings.getString(index)
            if (utf8.canEncode(text)) continue
            val units = java.nio.ByteBuffer.allocate(text.length * 2).order(java.nio.ByteOrder.LITTLE_ENDIAN)
            units.asCharBuffer().put(text)
            strings.setString(index, Base64.getEncoder().encodeToString(units.array()))
            escaped += index
        }
        strings.addString(escaped.joinToString(","))
        parts += scoped.toBuilder().setStrings(strings).build().toByteArray()
        packages += packageName.asString()
    }
    val header = KlibMetadataProtoBuf.Header.newBuilder()
    header.moduleName = components.session.moduleData.name.asString()
    if (settings.isPreRelease()) header.flags = KlibMetadataHeaderFlags.PRE_RELEASE
    header.addAllPackageFragmentName(packages)
    return MessagePack.newDefaultBufferPacker().use { packer ->
        packer.packArrayHeader(1 + parts.size)
        fun binary(bytes: ByteArray) { packer.packBinaryHeader(bytes.size).writePayload(bytes) }
        binary(header.build().toByteArray())
        parts.forEach(::binary)
        Base64.getEncoder().encodeToString(packer.toByteArray())
    }
}
