package kotc.pipeline

import org.jetbrains.kotlin.library.metadata.KlibMetadataProtoBuf
import org.jetbrains.kotlin.metadata.ProtoBuf
import org.jetbrains.kotlin.metadata.SerializationPluginMetadataExtensions
import org.jetbrains.kotlin.metadata.deserialization.NameResolverImpl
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

    // The wire field numbers are defined in dll2klib/KlibMetadata.proto.
    private val classifierAuthority = GeneratedMessageLite.newRepeatedGeneratedExtension<ProtoBuf.PackageFragment, List<Int>>(
        ProtoBuf.PackageFragment.getDefaultInstance(), null, null, 190,
        WireFormat.FieldType.INT32, true, Int::class.javaObjectType,
    )
    private val declaringAssembly = GeneratedMessageLite.newSingularGeneratedExtension<ProtoBuf.PackageFragment, String>(
        ProtoBuf.PackageFragment.getDefaultInstance(), "", null, null, 191,
        WireFormat.FieldType.STRING, String::class.java,
    )
    private val registry = ExtensionRegistryLite.newInstance().apply {
        KlibMetadataProtoBuf.registerAllExtensions(this)
        SerializationPluginMetadataExtensions.registerAllExtensions(this)
        add(classifierAuthority)
        add(declaringAssembly)
    }

    fun parse(bytes: ByteArray): ProtoBuf.PackageFragment = ProtoBuf.PackageFragment.parseFrom(bytes, registry)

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
