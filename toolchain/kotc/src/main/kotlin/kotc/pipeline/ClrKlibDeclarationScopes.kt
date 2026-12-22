package kotc.pipeline

import org.jetbrains.kotlin.library.metadata.KlibMetadataProtoBuf
import org.jetbrains.kotlin.metadata.ProtoBuf
import org.jetbrains.kotlin.metadata.SerializationPluginMetadataExtensions
import org.jetbrains.kotlin.metadata.deserialization.NameResolverImpl
import org.jetbrains.kotlin.name.ClassId
import org.jetbrains.kotlin.protobuf.ExtensionRegistryLite
import org.jetbrains.kotlin.protobuf.GeneratedMessageLite
import org.jetbrains.kotlin.protobuf.WireFormat

/** Logical names and the assembly that declared each occurrence are separate.
 * Read the authority before the name resolver gives two rows the same ClassId. */
internal class ClrKlibDeclarationScopes(
    val assembly: String,
    private val references: Map<Int, String>,
) {
    fun referenceAssembly(qualifiedNameIndex: Int): String? = references[qualifiedNameIndex]
}

internal object ClrKlibScopeCodec {
    const val MANIFEST_KEY = "dotkt_clr_projection"
    // dll2klib projects both marked CLR stdlib twins onto this one frontend authority.
    const val STDLIB_AUTHORITY = "DotKt.Stdlib"

    // The wire field numbers are defined in dll2klib/KlibMetadata.proto.
    private val classifierAuthority = GeneratedMessageLite.newRepeatedGeneratedExtension<ProtoBuf.PackageFragment, List<Int>>(
        ProtoBuf.PackageFragment.getDefaultInstance(), null, null, 190,
        WireFormat.FieldType.INT32, true, Int::class.javaObjectType,
    )
    private val declaringAssembly = GeneratedMessageLite.newSingularGeneratedExtension<ProtoBuf.PackageFragment, String>(
        ProtoBuf.PackageFragment.getDefaultInstance(), "", null, null, 191,
        WireFormat.FieldType.STRING, String::class.java,
    )
    private val nativeAuthority = GeneratedMessageLite.newRepeatedGeneratedExtension<ProtoBuf.PackageFragment, List<Int>>(
        ProtoBuf.PackageFragment.getDefaultInstance(), null, null, 192,
        WireFormat.FieldType.INT32, true, Int::class.javaObjectType,
    )
    private val registry = ExtensionRegistryLite.newInstance().apply {
        KlibMetadataProtoBuf.registerAllExtensions(this)
        SerializationPluginMetadataExtensions.registerAllExtensions(this)
        add(classifierAuthority)
        add(nativeAuthority)
        add(declaringAssembly)
    }

    fun parse(bytes: ByteArray): ProtoBuf.PackageFragment = ProtoBuf.PackageFragment.parseFrom(bytes, registry)

    // The stock serializer writes FIR lookup keys. Resolve each occurrence
    // before it leaves that session, keeping separate rows for homonyms.
    fun encode(
        fragment: ProtoBuf.PackageFragment,
        assembly: String,
        selection: (ClassId) -> ClrFirClassifierIds.Identity?,
        nativeOwner: ((ClrFirClassifierIds.Identity) -> String?)? = null,
    ): ProtoBuf.PackageFragment {
        val result = fragment.toBuilder().setExtension(declaringAssembly, assembly)
        val names = NameResolverImpl(fragment.strings, fragment.qualifiedNames)
        val strings = fragment.strings.toBuilder()
        val qualified = fragment.qualifiedNames.toBuilder()
        val indexes = fragment.strings.stringList.withIndex().associate { it.value to it.index }.toMutableMap()
        fun text(value: String): Int = indexes.getOrPut(value) {
            strings.stringCount.also { strings.addString(value) }
        }
        for ((index, row) in fragment.qualifiedNames.qualifiedNameList.withIndex()) {
            if (row.kind != ProtoBuf.QualifiedNameTable.QualifiedName.Kind.CLASS || names.isLocalClassName(index)) continue
            val id = ClassId.fromString(names.getQualifiedClassName(index))
            val selected = selection(id) ?: continue
            if (id.shortClassName != selected.logical.shortClassName)
                qualified.setQualifiedName(index, row.toBuilder().setShortName(text(selected.logical.shortClassName.asString())))
            val physical = nativeOwner?.invoke(selected)
            val key = if (physical == null) classifierAuthority else nativeAuthority
            result.addExtension(key, index)
            result.addExtension(key, text(selected.assembly))
            if (physical != null) {
                val same = physical == selected.logical.asSingleFqName().asString()
                result.addExtension(key, if (same) 0 else text(physical) + 1)
            }
        }
        return result.setStrings(strings).setQualifiedNames(qualified).build()
    }

    fun scopes(fragment: ProtoBuf.PackageFragment, names: NameResolverImpl): ClrKlibDeclarationScopes {
        val assembly = fragment.getExtension(declaringAssembly)
        val pairs = fragment.getExtension(classifierAuthority)
        require(assembly.isNotEmpty() && pairs.size % 2 == 0)
        return ClrKlibDeclarationScopes(assembly, buildMap(pairs.size / 2) {
            for (i in pairs.indices step 2) {
                val index = pairs[i]
                require(fragment.qualifiedNames.getQualifiedName(index).kind == ProtoBuf.QualifiedNameTable.QualifiedName.Kind.CLASS)
                require(put(index, names.getString(pairs[i + 1])) == null)
            }
        })
    }
}
