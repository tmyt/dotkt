/*
 * Metadata glue adapted from Kotlin 2.5.0's MetadataLibraryBasedSymbolProvider.
 * Copyright 2010-2026 JetBrains s.r.o. and Kotlin Programming Language contributors.
 * Apache-2.0: https://github.com/JetBrains/kotlin/blob/v2.5.0/license/LICENSE.txt
 */
@file:OptIn(org.jetbrains.kotlin.fir.symbols.SymbolInternals::class)

package kotc.pipeline

import org.jetbrains.kotlin.config.AnalysisFlags
import org.jetbrains.kotlin.descriptors.annotations.AnnotationUseSiteTarget
import org.jetbrains.kotlin.fir.FirModuleData
import org.jetbrains.kotlin.fir.FirSession
import org.jetbrains.kotlin.fir.SessionConfiguration
import org.jetbrains.kotlin.fir.declarations.FirDeclarationOrigin
import org.jetbrains.kotlin.fir.declarations.FirFunction
import org.jetbrains.kotlin.fir.declarations.FirProperty
import org.jetbrains.kotlin.fir.declarations.utils.klibFileAnnotations
import org.jetbrains.kotlin.fir.declarations.utils.klibSourceFile
import org.jetbrains.kotlin.fir.deserialization.*
import org.jetbrains.kotlin.fir.isNewPlaceForBodyGeneration
import org.jetbrains.kotlin.fir.languageVersionSettings
import org.jetbrains.kotlin.fir.resolve.providers.FirSymbolProvider
import org.jetbrains.kotlin.fir.resolve.providers.FirProvider
import org.jetbrains.kotlin.fir.resolve.providers.symbolProvider
import org.jetbrains.kotlin.fir.resolve.providers.impl.FirCachingCompositeSymbolProvider
import org.jetbrains.kotlin.fir.resolve.providers.impl.FirLibrarySessionProvider
import org.jetbrains.kotlin.fir.scopes.FirKotlinScopeProvider
import org.jetbrains.kotlin.fir.session.KlibBasedAnnotationDeserializer
import org.jetbrains.kotlin.fir.session.KlibBasedSymbolProvider
import org.jetbrains.kotlin.fir.session.StructuredProviders
import org.jetbrains.kotlin.fir.session.structuredProviders
import org.jetbrains.kotlin.fir.symbols.impl.FirClassLikeSymbol
import org.jetbrains.kotlin.library.KotlinLibrary
import org.jetbrains.kotlin.library.components.metadata
import org.jetbrains.kotlin.library.metadata.*
import org.jetbrains.kotlin.metadata.ProtoBuf
import org.jetbrains.kotlin.metadata.deserialization.Flags
import org.jetbrains.kotlin.metadata.deserialization.NameResolver
import org.jetbrains.kotlin.metadata.deserialization.NameResolverImpl
import org.jetbrains.kotlin.metadata.deserialization.getExtensionOrNull
import org.jetbrains.kotlin.name.ClassId
import org.jetbrains.kotlin.name.FqName
import org.jetbrains.kotlin.name.Name
import org.jetbrains.kotlin.protobuf.GeneratedMessageLite
import org.jetbrains.kotlin.resolve.CommonCompilerDeserializationConfiguration
import org.jetbrains.kotlin.serialization.deserialization.getClassId
import org.jetbrains.kotlin.util.toMetadataVersion
import java.nio.file.Files
import java.util.Base64

private const val STRING_TABLE_CODEC = "dotkt_string_table_codec"
private const val UTF16_STRING_TABLE_CODEC = "utf16le-base64-indexed"
private const val CORE_LIBRARY = "dotkt_core_library"

/** A compiler-authored platform type belongs to the library that declares the core types,
 * not to the claimant of its ordinary Kotlin source name. */
internal fun FirSession.coreClassifierId(logical: ClassId): ClassId? {
    fun find(provider: FirSymbolProvider): Sequence<ClassId> = when (provider) {
        is ClrKlibSymbolProvider -> sequenceOf(provider.coreClassifierId(logical)).filterNotNull()
        is FirCachingCompositeSymbolProvider -> provider.providers.asSequence().flatMap(::find)
        else -> emptySequence()
    }
    val matches = find(symbolProvider).distinct().take(2).toList()
    check(matches.size <= 1) { "Multiple core declarations for $logical in the compile references" }
    return matches.singleOrNull()
}

internal fun packagesWithAncestors(declared: Set<String>): Set<String> = buildSet {
    for (name in declared) {
        var current = name
        while (add(current)) {
            val separator = current.lastIndexOf('.')
            if (separator < 0) break // The root package is present only when explicitly declared.
            current = current.substring(0, separator)
        }
    }
}

internal class ClrKlibStringTables(val libraries: List<KotlinLibrary>, private val classifierIds: ClrFirClassifierIds) {
    private val needsClrReader = libraries.any {
        it.manifestProperties.containsKey(STRING_TABLE_CODEC) ||
            it.manifestProperties.getProperty(ClrKlibScopeCodec.MANIFEST_KEY) == "true"
    }
    // Keep one class namespace, in dependency order, so both kinds of library
    // use the same symbol for a selected classifier.
    val standard = if (needsClrReader) emptyList() else libraries

    fun providers(session: FirSession, modules: ModuleDataProvider, scopes: FirKotlinScopeProvider): List<FirSymbolProvider> =
        if (!needsClrReader) emptyList() else listOf(ClrKlibSymbolProvider(session, modules, scopes, libraries, classifierIds))
}

/** Separate HMPP compilation creates each non-leaf library session inside the Kotlin CLI.
 * Its additional-provider callback runs *after* a stock KLIB reader is selected. Replace
 * that reader in place before any source session snapshots its dependencies; appending a
 * reader would expose the encoded string (or duplicate the same declaration). */
internal class ClrFragmentStringTables(private val classifierIds: ClrFirClassifierIds) {
    private val replacements = mutableMapOf<FirSession, FirSymbolProvider>()

    fun record(session: FirSession, modules: ModuleDataProvider, scopes: FirKotlinScopeProvider, libraries: List<KotlinLibrary>) {
        ClrKlibStringTables(libraries, classifierIds).providers(session, modules, scopes).singleOrNull()?.let { replacements[session] = it }
    }

    @OptIn(SessionConfiguration::class)
    fun beforeSourceSessions() {
        for ((session, reader) in replacements) {
            val dependencies = session.structuredProviders
            val stock = dependencies.dependencyProviders.filterIsInstance<KlibBasedSymbolProvider>().single()
            fun List<FirSymbolProvider>.withReader() = map { if (it === stock) reader else it }
            session.register(StructuredProviders::class, StructuredProviders(dependencies.sourceProviders, dependencies.incrementalProvider,
                dependencies.dependencyProviders.withReader(), dependencies.sharedProvider))
            val providers = (session.symbolProvider as FirCachingCompositeSymbolProvider).providers.withReader()
            val composite = FirCachingCompositeSymbolProvider(session, providers)
            session.register(FirSymbolProvider::class, composite)
            session.register(FirProvider::class, FirLibrarySessionProvider(composite))
        }
        replacements.clear()
    }
}

/** Decode at the metadata boundary, before any declaration/annotation is deserialized. */
internal fun clrKlibNameResolver(library: KotlinLibrary, fragment: ProtoBuf.PackageFragment): NameResolverImpl {
    val codec = library.manifestProperties.getProperty(STRING_TABLE_CODEC)
        ?: return NameResolverImpl(fragment.strings, fragment.qualifiedNames)
    require(codec == UTF16_STRING_TABLE_CODEC) { "Unsupported KLIB string table codec: $codec" }
    val rows = fragment.strings.stringList
    require(rows.isNotEmpty()) { "Missing UTF-16 string table index" }
    val indexes = if (rows.last().isEmpty()) emptyList() else rows.last().split(',').map(String::toInt)
    require(indexes.toSet().size == indexes.size && indexes.all { it in 0 until rows.size - 1 }) {
        "Malformed UTF-16 string table index"
    }
    val selected = indexes.toSet()
    val strings = ProtoBuf.StringTable.newBuilder().addAllString(rows.dropLast(1).mapIndexed { index, encoded ->
        if (index !in selected) return@mapIndexed encoded
        val bytes = Base64.getDecoder().decode(encoded)
        require(bytes.size % 2 == 0) { "Malformed UTF-16 KLIB string" }
        CharArray(bytes.size / 2) { index ->
            ((bytes[index * 2].toInt() and 255) or ((bytes[index * 2 + 1].toInt() and 255) shl 8)).toChar()
        }.concatToString()
    }).build()
    return NameResolverImpl(strings, fragment.qualifiedNames)
}

/** The stock public declaration deserializers, with a codec-selected NameResolver.
 * Session/metadata glue follows Kotlin 2.5.0's MetadataLibraryBasedSymbolProvider;
 * no overload, type, annotation or constant semantics are reimplemented here. */
private class ClrKlibSymbolProvider(
    session: FirSession,
    modules: ModuleDataProvider,
    scopes: FirKotlinScopeProvider,
    libraries: List<KotlinLibrary>,
    private val classifierIds: ClrFirClassifierIds,
) : AbstractFirDeserializedSymbolProvider(
    session, modules, scopes, FirDeclarationOrigin.Library, KlibMetadataSerializerProtocol,
) {
    private val annotationDeserializer = KlibBasedAnnotationDeserializer(session)
    private val flexibleTypes = FirTypeDeserializer.FlexibleTypeFactory.Default
    private val configuration = CommonCompilerDeserializationConfiguration(session.languageVersionSettings)
    private val headers = distinctProjectedArchives(libraries).associateWith { parseModuleHeader(it.metadata.moduleHeaderData) }

    // An exact packed copy is not a second declaration. The manifest name
    // only limits which files to compare; it cannot establish equality.
    private fun distinctProjectedArchives(libraries: List<KotlinLibrary>): List<KotlinLibrary> {
        val accepted = mutableListOf<KotlinLibrary>()
        val positions = mutableMapOf<String, MutableList<Int>>()
        for (library in libraries) {
            val module = moduleDataProvider.getModuleData(library.path) ?: continue
            val manifest = library.manifestProperties
            val name = manifest.getProperty("unique_name")?.takeIf {
                manifest.getProperty(ClrKlibScopeCodec.MANIFEST_KEY) == "true" && Files.isRegularFile(library.path)
            }
            val peers = name?.let { positions.getOrPut(it) { mutableListOf() } }
            val copy = peers?.firstOrNull { Files.mismatch(accepted[it].path, library.path) == -1L }
            if (copy == null) {
                peers?.add(accepted.size)
                accepted.add(library)
            } else if (module !== moduleDataProvider.regularDependenciesModuleData &&
                moduleDataProvider.getModuleData(accepted[copy].path) === moduleDataProvider.regularDependenciesModuleData) {
                accepted[copy] = library
            }
        }
        return accepted
    }
    private val librariesByPackage = buildMap<String, MutableList<KotlinLibrary>> {
        for (library in headers.keys)
            for (name in library.metadata.getPackageNames()) getOrPut(name) { mutableListOf() }.add(library)
    }
    private val packages = packagesWithAncestors(librariesByPackage.keys)
    private inner class Part(
        val library: KotlinLibrary,
        val packageName: FqName,
        val fragment: ProtoBuf.PackageFragment,
        val rawNames: NameResolverImpl,
        val scopes: ClrKlibDeclarationScopes?,
        val module: FirModuleData,
        val source: KlibDeserializedContainerSource,
    ) : PackagePartsCacheData.Extra {
        private val declarations = fragment.class_List.mapTo(hashSetOf()) { it.fqName }
        private val scopedAliasNames = mutableListOf<String>()
        // A package typealias declares a short-name string, not a qualified
        // name row. Give just that declaration's occurrence a private string
        // index; other uses of the same string-table value stay unchanged.
        val packageProto: ProtoBuf.Package by lazy {
            val assembly = scopes?.assembly
            val original = fragment.`package`
            val aliases = original.typeAliasList.mapNotNull { alias ->
                val logical = ClassId.topLevel(packageName.child(Name.identifier(rawNames.getString(alias.name))))
                if (assembly == null) {
                    // The stock alias cache indexes package parts by the resulting
                    // FIR key. Do not give an unselected alias that same key.
                    val index = classifierIndex(packageName)
                    val entry = if (namespaceCollision(logical, index)) sourceEntry(logical, index) else null
                    return@mapNotNull alias.takeIf { entry == null || entry.part === this && entry.alias === alias }
                }
                val key = referenceId(logical, assembly)
                if (logical == key) alias
                else {
                    val name = rawNames.strings.stringCount + scopedAliasNames.size
                    scopedAliasNames.add(key.shortClassName.asString())
                    alias.toBuilder().setName(name).build()
                }
            }
            if (original.typeAliasList == aliases) original
            else original.toBuilder().clearTypeAlias().addAllTypeAlias(aliases).build()
        }
        val names: NameResolver = object : NameResolver by rawNames {
            private val scopedNames = mutableMapOf<Int, String>()
            override fun getString(index: Int): String = scopedAliasNames.getOrNull(index - rawNames.strings.stringCount)
                ?: rawNames.getString(index)
            override fun getQualifiedClassName(index: Int): String = scopedNames.getOrPut(index) {
                val spelling = rawNames.getQualifiedClassName(index)
                val authority = scopes?.referenceAssembly(index) ?: scopes?.assembly?.takeIf { index in declarations }
                if (authority == null || rawNames.isLocalClassName(index)) spelling
                else referenceId(ClassId.fromString(spelling), authority).asString()
            }
        }
    }
    private data class ClassifierEntry(val part: Part, val flags: Int,
        val klass: ProtoBuf.Class? = null, val alias: ProtoBuf.TypeAlias? = null)
    private val parts = mutableMapOf<FqName, List<Part>>()
    private val scopedEntries = mutableMapOf<ClrFirClassifierIds.Identity, ClassifierEntry>()
    private val boundEntries = mutableMapOf<ClassId, ClassifierEntry>()
    private val sourceEntries = mutableMapOf<ClassId, ClassifierEntry>()

    private fun parts(packageName: FqName): List<Part> = parts.getOrPut(packageName) {
        librariesByPackage[packageName.asString()].orEmpty().flatMap { library ->
            val module = moduleDataProvider.getModuleData(library.path) ?: return@flatMap emptyList()
            val incompatibility = if (session.languageVersionSettings.getFlag(AnalysisFlags.skipMetadataVersionCheck)) null
                else library.getIncompatibility(session.languageVersionSettings.languageVersion.toMetadataVersion())
            val source = KlibDeserializedContainerSource(library, headers.getValue(library), configuration, packageName, incompatibility)
            library.metadata.getPackageFragmentNames(packageName.asString()).map { name ->
                val bytes = library.metadata.getPackageFragment(packageName.asString(), name)
                val projected = library.manifestProperties.getProperty(ClrKlibScopeCodec.MANIFEST_KEY) == "true"
                val fragment = if (projected) ClrKlibScopeCodec.parse(bytes) else parsePackageFragment(bytes)
                val names = clrKlibNameResolver(library, fragment)
                val scopes = if (projected) ClrKlibScopeCodec.scopes(fragment, names) else null
                if (scopes?.assembly == ClrKlibScopeCodec.STDLIB_AUTHORITY)
                    classifierIds.registerStdlibSource(source)
                Part(library, packageName, fragment, names, scopes, module, source)
            }
        }
    }

    // Build the logical index from the raw resolver. Deserializing a package's
    // signatures may follow references to any other package (including itself).
    private val classifierIndexes = mutableMapOf<FqName, Map<ClassId, List<ClassifierEntry>>>()
    private fun classifierIndex(packageName: FqName) = classifierIndexes.getOrPut(packageName) {
        buildMap<ClassId, MutableList<ClassifierEntry>> {
            fun put(id: ClassId, entry: ClassifierEntry) {
                getOrPut(id) { mutableListOf() }.add(entry)
                entry.part.scopes?.assembly?.let { assembly ->
                    check(scopedEntries.putIfAbsent(ClrFirClassifierIds.Identity(id, assembly), entry) == null) {
                        "KLIB authority '$assembly' declares classifier '$id' more than once"
                    }
                }
            }
            for (part in parts(packageName)) {
                fun name(alias: ProtoBuf.TypeAlias) = Name.identifier(part.rawNames.getString(alias.name))
                for (alias in part.fragment.`package`.typeAliasList)
                    put(ClassId.topLevel(packageName.child(name(alias))), ClassifierEntry(part, alias.flags, alias = alias))
                for (proto in part.fragment.class_List) {
                    val id = part.rawNames.getClassId(proto.fqName)
                    put(id, ClassifierEntry(part, proto.flags, proto))
                    for (alias in proto.typeAliasList)
                        put(id.createNestedClassId(name(alias)), ClassifierEntry(part, alias.flags, alias = alias))
                }
            }
        }.also { index ->
            // Reserve the canonical source key at admission, before reading any
            // metadata reference that might use a different declaration.
            for ((id, entries) in index)
                if (id.outerClassId == null) sourceEntries[id] = preferredSourceEntry(entries)!!
        }
    }
    private fun namespaceCollision(logical: ClassId, index: Map<ClassId, List<ClassifierEntry>>): Boolean =
        generateSequence(logical) { it.outerClassId }.any { id ->
            val entries = index[id].orEmpty()
            entries.size > 1 && entries.any { it.part.scopes != null }
        }

    private fun referenceId(logical: ClassId, assembly: String): ClassId {
        val index = classifierIndex(logical.packageFqName)
        val entry = scopedEntries[ClrFirClassifierIds.Identity(logical, assembly)]
        // The ordinary source winner may retain its logical FIR ClassId, which
        // Kotlin and compiler plugins also use as a semantic name. A metadata
        // edge may use that key only if it denotes the very same declaration.
        // Reserve the entire containing classifier tree for the source winner;
        // do not mix nested declarations from different assembly owners.
        val root = generateSequence(logical) { it.outerClassId }.last()
        val canonical = if (classifierIds.hasSourceRoot(root)) null else sourceEntries[root]?.part
        val key = if (entry != null && canonical?.scopes?.assembly == assembly && entry.part.library === canonical.library) {
            classifierIds.useCanonicalRoot(root)
            logical
        } else classifierIds.scoped(logical, assembly, index::containsKey)
        if (entry != null) bindEntry(key, entry)
        return key
    }

    fun coreClassifierId(logical: ClassId): ClassId? {
        val entries = classifierIndex(logical.packageFqName)[logical].orEmpty().filter {
            it.klass != null && it.part.library.manifestProperties.getProperty(CORE_LIBRARY) == "true"
        }
        check(entries.size <= 1) { "Multiple core declarations for $logical in the compile references" }
        val assembly = entries.singleOrNull()?.part?.scopes?.assembly ?: return null
        return referenceId(logical, assembly)
    }

    private fun declarationId(logical: ClassId, entry: ClassifierEntry): ClassId =
        entry.part.scopes?.assembly?.let { referenceId(logical, it) } ?: logical.also { bindEntry(it, entry) }

    private fun bindEntry(key: ClassId, entry: ClassifierEntry) {
        val previous = boundEntries.putIfAbsent(key, entry)
        check(previous == null || previous === entry) { "FIR classifier key '$key' has conflicting KLIB declarations" }
    }

    private fun accessible(entry: ClassifierEntry): Boolean = when (Flags.VISIBILITY.get(entry.flags)) {
        ProtoBuf.Visibility.PUBLIC, ProtoBuf.Visibility.PROTECTED -> true
        ProtoBuf.Visibility.INTERNAL -> entry.part.module !== moduleDataProvider.regularDependenciesModuleData
        else -> false
    }

    private fun preferredSourceEntry(eligible: List<ClassifierEntry>): ClassifierEntry? =
        eligible.firstOrNull(::accessible) ?: eligible.firstOrNull()

    private fun sourceEntry(logical: ClassId, index: Map<ClassId, List<ClassifierEntry>>): ClassifierEntry? {
        sourceEntries[logical]?.let { return it }
        val choices = index[logical].orEmpty()
        val ownerId = logical.outerClassId
        val eligible = if (ownerId != null && namespaceCollision(ownerId, index)) {
            val owner = sourceEntry(ownerId, index) ?: return null
            choices.filter { it.part.library === owner.part.library }
        } else choices
        return preferredSourceEntry(eligible)?.also { sourceEntries[logical] = it }
    }

    override fun getClassLikeSymbolByClassId(classId: ClassId): FirClassLikeSymbol<*>? {
        // The import sees ordinary names. Metadata type tags can directly name
        // their private IDs and do not go through the import visibility policy.
        var key = classId
        if (classifierIds.identity(classId) == null && classId !in boundEntries) {
            val index = classifierIndex(classId.packageFqName)
            if (index[classId]?.any { it.part.scopes != null } == true || namespaceCollision(classId, index)) {
                val entry = sourceEntry(classId, index) ?: return null
                key = declarationId(classId, entry)
            }
        }
        val symbol = super.getClassLikeSymbolByClassId(key)
        val alias = boundEntries[key]?.takeIf { it.alias != null }
        if (symbol != null && alias != null)
            alias.part.scopes?.assembly?.let { classifierIds.bind(symbol, classifierIds.logical(key), it) }
        return symbol
    }

    override fun computePackagePartsInfos(packageFqName: FqName) = parts(packageFqName).map { part ->
        PackagePartsCacheData(part.packageProto, FirDeserializationContext.createForPackage(
            packageFqName, part.packageProto, part.names, part.module,
            annotationDeserializer, flexibleTypes, FirConstDeserializer(KlibMetadataSerializerProtocol), kdocDeserializer, part.source,
        ), part, fileAnnotations = fileAnnotations(part))
    }

    override fun computePackageSetWithNonClassDeclarations() = librariesByPackage.keys

    override fun knownTopLevelClassesInPackage(packageFqName: FqName) = buildSet {
        for (part in parts(packageFqName)) {
            for (index in part.fragment.getExtension(KlibMetadataProtoBuf.className).orEmpty()) {
                add(part.rawNames.getClassId(index).shortClassName.asString())
                add(part.names.getClassId(index).shortClassName.asString())
            }
            for (alias in part.fragment.`package`.typeAliasList)
                add(part.rawNames.getString(alias.name))
            for (alias in part.packageProto.typeAliasList)
                add(part.names.getString(alias.name))
        }
    }

    override fun extractClassMetadata(classId: ClassId, parentContext: FirDeserializationContext?): ClassMetadataFindResult? {
        val identity = classifierIds.identity(classId)
        val logical = identity?.logical ?: classId
        val entry = boundEntries[classId] ?: run {
            val index = classifierIndex(logical.packageFqName)
            if (identity != null) {
                // FIR can derive a nested key from an already scoped parent.
                scopedEntries[identity]?.also { bindEntry(classId, it) }
            } else {
                // No selection yet: a plain Kotlin lookup chooses once.
                val candidates = index[logical].orEmpty()
                val selected = if (candidates.any { it.part.scopes != null } || namespaceCollision(logical, index))
                    sourceEntry(logical, index) else candidates.firstOrNull { it.klass != null }
                selected?.takeIf { declarationId(logical, it) == classId }
            }
        } ?: return null
        val proto = entry.klass ?: return null
        val part = entry.part
        return ClassMetadataFindResult.NoMetadata { symbol ->
            part.scopes?.assembly?.let { assembly ->
                // Copy the selected projection, never infer a CLR name from the ClassId.
                val binding = proto.annotationList.firstOrNull {
                    part.rawNames.getQualifiedClassName(it.id) == "kotlin/clr/ClrExternal"
                }
                fun argument(name: String) = binding?.argumentList?.firstOrNull {
                    part.rawNames.getString(it.nameId) == name
                }?.value
                fun string(name: String) = argument(name)?.let { part.rawNames.getString(it.stringValue) }
                // An exported alias to a constructor view must retain the selected
                // KLIB classifier. Remapping to the native TypeDef erases that choice.
                val native = if (argument("annotationOnly")?.intValue != 1L &&
                    string("declaringAssembly") == assembly) string("physicalOwner") else null
                classifierIds.bind(symbol, logical, assembly, native)
            }
            deserializeClassToSymbol(classId, proto, symbol, part.names, session, part.module,
                annotationDeserializer, kdocDeserializer, flexibleTypes, kotlinScopeProvider,
                KlibMetadataSerializerProtocol, parentContext, part.source,
                origin = defaultDeserializationOrigin, deserializeNestedClass = this::getClass,
                deserializeNestedTypeAlias = this::getTypeAlias)
            if (isClrArray(logical)) coreClassifierId(nativeArrayBase)?.let { symbol.fir.addClrArrayBase(it) }
            symbol.fir.klibSourceFile = sourceFile(part, proto, KlibMetadataProtoBuf.classFile)
            symbol.fir.isNewPlaceForBodyGeneration = false
            val annotations = fileAnnotations(part)
            if (annotations.isNotEmpty()) symbol.fir.klibFileAnnotations = annotations
        }
    }

    private fun fileAnnotations(part: Part) = loadAnnotationsFromMetadata(
        session, part.fragment.fileAnnotationList, part.names, AnnotationUseSiteTarget.FILE)

    override fun loadFunctionExtensions(packagePart: PackagePartsCacheData, proto: ProtoBuf.Function, fir: FirFunction) {
        fir.klibSourceFile = sourceFile(packagePart.extra as Part, proto, KlibMetadataProtoBuf.functionFile) ?: return
    }

    override fun loadPropertyExtensions(packagePart: PackagePartsCacheData, proto: ProtoBuf.Property, fir: FirProperty) {
        fir.klibSourceFile = sourceFile(packagePart.extra as Part, proto, KlibMetadataProtoBuf.propertyFile) ?: return
    }

    private fun <T : GeneratedMessageLite.ExtendableMessage<T>> sourceFile(
        part: Part, proto: T, extension: GeneratedMessageLite.GeneratedExtension<T, Int>,
    ) = proto.getExtensionOrNull(extension)?.let { DeserializedSourceFile(part.names.getString(it), part.library) }

    override fun isNewPlaceForBodyGeneration(classProto: ProtoBuf.Class) = false

    override fun hasPackage(fqName: FqName) = fqName.asString() in packages
}
