package kotc.backend

import kotc.pipeline.ClrKlibScopeCodec
import org.jetbrains.kotlin.cli.pipeline.metadata.MetadataFrontendPipelineArtifact
import org.jetbrains.kotlin.config.languageVersionSettings
import org.jetbrains.kotlin.descriptors.ClassKind
import org.jetbrains.kotlin.fir.backend.utils.extractFirDeclarations
import org.jetbrains.kotlin.fir.declarations.FirCallableDeclaration
import org.jetbrains.kotlin.fir.declarations.FirDeclaration
import org.jetbrains.kotlin.fir.declarations.FirEnumEntry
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
import org.jetbrains.kotlin.ir.declarations.IrClass
import org.jetbrains.kotlin.ir.declarations.IrEnumEntry
import org.jetbrains.kotlin.ir.expressions.IrSyntheticBodyKind
import org.jetbrains.kotlin.ir.declarations.IrFunction
import org.jetbrains.kotlin.ir.declarations.IrSimpleFunction
import org.jetbrains.kotlin.ir.declarations.IrFile
import org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI
import org.jetbrains.kotlin.library.metadata.KlibMetadataHeaderFlags
import org.jetbrains.kotlin.library.metadata.KlibMetadataProtoBuf
import org.jetbrains.kotlin.metadata.ProtoBuf
import org.jetbrains.kotlin.protobuf.CodedInputStream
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
    classes: Map<FirRegularClass, IrClass>,
    changedClasses: Set<IrClass>,
    emitter: BirEmitter,
    changedLayout: (FirCallableDeclaration, IrFunction) -> Boolean,
): String {
    val configuration = frontend.configuration
    val authority = configuration.getNotNull(declarationModuleKey)
    val components = result.components
    val plugins = components.annotationsFromPluginRegistrar.createAdditionalMetadataProvider()
    val targetsByIndex = mutableListOf<String>()
    val transformed = mutableSetOf<String>()
    fun reference(id: String): ByteArray {
        val index = targetsByIndex.size
        targetsByIndex += id
        return java.nio.ByteBuffer.allocate(Int.SIZE_BYTES).putInt(index).array()
    }
    val links = object : FirAdditionalMetadataProvider() {
        override fun findGeneratedAnnotationsFor(declaration: FirDeclaration) = plugins.findGeneratedAnnotationsFor(declaration)
        override fun hasGeneratedAnnotationsFor(declaration: FirDeclaration) = plugins.hasGeneratedAnnotationsFor(declaration)
        override fun findMetadataExtensionsFor(declaration: FirDeclaration): Map<String, ByteArray> {
            val data = plugins.findMetadataExtensionsFor(declaration)
            if (declaration is FirRegularClass) {
                val target = classes[declaration] ?: return data
                val key = emitter.classDefinitions.getOrPut(target) {
                    "type:${emitter.classDefinitions.size}".also { emitter.editOrigins?.recordClassifier(declaration, it) }
                }
                if (target in changedClasses) transformed += key
                val role = if (target.declaresClrClassAbi()) "dotkt.nativeType" else "dotkt.type"
                val bound = data + (role to reference(key))
                if (!emitter.isRichEnum(target)) return bound
                // EnumEntry has no compiler-plugin extension slot. Attach its
                // selected FieldDef to the containing FIR class in FIR order.
                val entries = declaration.declarations.filterIsInstance<FirEnumEntry>()
                val fields = java.nio.ByteBuffer.allocate((4 + entries.size) * Int.SIZE_BYTES)
                fields.put(reference(emitter.storageDeclarationId(target, "enum-name")))
                fields.put(reference(emitter.storageDeclarationId(target, "enum-ordinal")))
                fields.put(reference(emitter.declarationId(target.richEnumApi(IrSyntheticBodyKind.ENUM_VALUES))))
                fields.put(reference(emitter.declarationId(target.richEnumApi(IrSyntheticBodyKind.ENUM_VALUEOF))))
                // A plugin can replace the class. FIR storage still points at
                // the original entries; IR copies retain their attribute owner.
                val live = target.declarations.filterIsInstance<IrEnumEntry>().groupBy { it.attributeOwnerId }
                for (entry in entries) {
                    val original = components.classifierStorage.getIrEnumEntrySymbol(entry).owner
                    val candidates = live.getValue(original.attributeOwnerId)
                    val selected = if (original in candidates) original else candidates.single()
                    fields.put(reference(emitter.storageDeclarationId(selected, "enum-entry")))
                }
                return bound + ("dotkt.richEnum" to fields.array())
            }
            if (declaration !is FirCallableDeclaration) return data
            val target = targets[declaration] ?: return data
            val property = (target as? IrSimpleFunction)?.correspondingPropertySymbol?.owner
            if (property != null && emitter.companionReceiverType(property) == null &&
                (if (property.parent is IrFile) !emitter.accessorRoutedTopLevelProperty(property)
                 else property.isConst || emitter.isClrField(property))) {
                val id = emitter.storageDeclarationId(property, "property")
                if (changedLayout(declaration, target)) transformed += id
                return data + ("dotkt.field" to reference(id))
            }
            val id = emitter.declarationIdForPhysicalAllocation(target) ?: return data
            if (changedLayout(declaration, target)) transformed += id
            val setter = property?.setter?.let { fn ->
                emitter.declarationIdForPhysicalAllocation(fn)?.also {
                    if (changedLayout(declaration, fn)) transformed += it
                }
            }
            val bound = data + ("dotkt.binding" to reference(id))
            return if (setter == null) bound else bound + ("dotkt.setter" to reference(setter))
        }
    }
    val settings = configuration.languageVersionSettings
    val metadataVersion = configuration.metadataVersion()
    val actualized = result.irActualizedResult?.actualizedExpectDeclarations?.extractFirDeclarations()
    val serializer = Fir2KlibMetadataSerializer(configuration, frontend.frontendOutput.outputs, result, produceHeaderKlib = true)
    class Fragment(val bytes: ByteArray, val offsets: List<Int>)
    val parts = mutableListOf<Fragment>()
    val packages = sortedSetOf<String>()
    serializer.forEachFile { _, _, file, _, packageName ->
        val extension = FirKLibSerializerExtension(components.session, components.scopeSession, components.firProvider,
            metadataVersion, false, links)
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
                .classProto(klass).build()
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
        val ids = configuration.get(kotc.pipeline.clrFirClassifierIdsKey)
        val scoped = ClrKlibScopeCodec.encode(fragment, authority, selection) { ids?.nativeOwner(it) }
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
        val part = scoped.toBuilder().setStrings(strings).build()
        val bytes = part.toByteArray()
        parts += Fragment(bytes, buildList { declarationOffsets(part, bytes) { add(it) } })
        packages += packageName.asString()
    }
    val header = KlibMetadataProtoBuf.Header.newBuilder()
    header.moduleName = components.session.moduleData.name.asString()
    if (settings.isPreRelease()) header.flags = KlibMetadataHeaderFlags.PRE_RELEASE
    header.addAllPackageFragmentName(packages)
    val locations = mutableMapOf<Int, String>()
    val payload = MessagePack.newDefaultBufferPacker().use { packer ->
        // This is the producer dialect the KLIB manifest would report.
        packer.packArrayHeader(2 + parts.size).packString(metadataVersion.toString())
        fun binary(bytes: ByteArray) { packer.packBinaryHeader(bytes.size).writePayload(bytes) }
        binary(header.build().toByteArray())
        for (part in parts) {
            val bytes = part.bytes
            packer.packBinaryHeader(bytes.size)
            val base = packer.totalWrittenBytes.toInt()
            for (offset in part.offsets) {
                val placeholder = java.nio.ByteBuffer.wrap(bytes, offset, Int.SIZE_BYTES)
                locations[base + offset] = targetsByIndex[placeholder.int]
                placeholder.putInt(offset, 0)
            }
            packer.writePayload(bytes)
        }
        packer.toByteArray()
    }
    // Only BIR carries the temporary selection keys. The declaration fragment
    // itself has a fixed-width operand, independent of the lowering target.
    return MessagePack.newDefaultBufferPacker().use { packer ->
        packer.packArrayHeader(3).packBinaryHeader(payload.size).writePayload(payload)
        packer.packMapHeader(locations.size)
        for ((offset, key) in locations) packer.packInt(offset).packString(key)
        packer.packArrayHeader(transformed.size)
        for (key in transformed) packer.packString(key)
        Base64.getEncoder().encodeToString(packer.toByteArray())
    }
}

// The upstream serializer owns field order and extensions. Visit only the
// compiler-plugin records on the declarations, never arbitrary byte strings.
private fun declarationOffsets(part: ProtoBuf.PackageFragment, bytes: ByteArray, record: (Int) -> Unit) {
    val input = CodedInputStream.newInstance(bytes)
    fun fields(visit: (Int) -> Boolean) {
        while (true) {
            val tag = input.readTag()
            if (tag == 0) return
            if (!visit(tag ushr 3)) input.skipField(tag)
        }
    }
    fun nested(visit: (Int) -> Boolean): Boolean {
        val limit = input.pushLimit(input.readRawVarint32())
        fields(visit)
        input.popLimit(limit)
        return true
    }
    fun operand(): Boolean {
        var plugin = -1
        var offset = -1
        var size = 0
        nested pluginData@{ key ->
            when (key) {
                ProtoBuf.CompilerPluginData.PLUGIN_ID_FIELD_NUMBER -> plugin = input.readInt32()
                ProtoBuf.CompilerPluginData.DATA_FIELD_NUMBER -> {
                    size = input.readRawVarint32()
                    offset = input.totalBytesRead
                    input.skipRawBytes(size)
                }
                else -> return@pluginData false
            }
            true
        }
        when (part.strings.getString(plugin)) {
            "dotkt.binding", "dotkt.setter", "dotkt.field", "dotkt.type", "dotkt.nativeType" -> record(offset)
            "dotkt.richEnum" -> for (i in 0 until size step Int.SIZE_BYTES) record(offset + i)
        }
        return true
    }
    fun callable(pluginField: Int) = nested { field -> field == pluginField && operand() }
    fields { outer ->
        when (outer) {
            ProtoBuf.PackageFragment.PACKAGE_FIELD_NUMBER -> nested {
                when (it) {
                    ProtoBuf.Package.FUNCTION_FIELD_NUMBER -> callable(ProtoBuf.Function.COMPILER_PLUGIN_DATA_FIELD_NUMBER)
                    ProtoBuf.Package.PROPERTY_FIELD_NUMBER -> callable(ProtoBuf.Property.COMPILER_PLUGIN_DATA_FIELD_NUMBER)
                    else -> false
                }
            }
            ProtoBuf.PackageFragment.CLASS_FIELD_NUMBER -> nested {
                when (it) {
                    ProtoBuf.Class.COMPILER_PLUGIN_DATA_FIELD_NUMBER -> operand()
                    ProtoBuf.Class.CONSTRUCTOR_FIELD_NUMBER -> callable(ProtoBuf.Constructor.COMPILER_PLUGIN_DATA_FIELD_NUMBER)
                    ProtoBuf.Class.FUNCTION_FIELD_NUMBER -> callable(ProtoBuf.Function.COMPILER_PLUGIN_DATA_FIELD_NUMBER)
                    ProtoBuf.Class.PROPERTY_FIELD_NUMBER -> callable(ProtoBuf.Property.COMPILER_PLUGIN_DATA_FIELD_NUMBER)
                    else -> false
                }
            }
            else -> false
        }
    }
}
