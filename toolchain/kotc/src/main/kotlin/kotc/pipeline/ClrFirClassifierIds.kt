@file:OptIn(org.jetbrains.kotlin.fir.symbols.SymbolInternals::class)

package kotc.pipeline

import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSourceLocation
import org.jetbrains.kotlin.cli.common.messages.MessageCollector
import org.jetbrains.kotlin.config.CommonConfigurationKeys
import org.jetbrains.kotlin.config.CompilerConfiguration
import org.jetbrains.kotlin.config.CompilerConfigurationKey
import org.jetbrains.kotlin.descriptors.ClassKind
import org.jetbrains.kotlin.fir.FirSession
import org.jetbrains.kotlin.fir.backend.Fir2IrComponents
import org.jetbrains.kotlin.fir.extensions.FirExtensionApiInternals
import org.jetbrains.kotlin.fir.extensions.declarationGenerators
import org.jetbrains.kotlin.fir.extensions.extensionService
import org.jetbrains.kotlin.fir.symbols.impl.FirClassLikeSymbol
import org.jetbrains.kotlin.fir.symbols.impl.FirRegularClassSymbol
import org.jetbrains.kotlin.ir.symbols.IrClassSymbol
import org.jetbrains.kotlin.name.ClassId
import org.jetbrains.kotlin.name.FqName
import org.jetbrains.kotlin.psi.KtClassLikeDeclaration
import org.jetbrains.kotlin.psi.KtFile

/** FIR's deserialized type tags store a ClassId, not an assembly. A source name
 * has one canonical claimant; other bound references need private keys. Those
 * keys are never emitted into Kotlin signatures. */
internal class ClrFirClassifierIds {
    data class Identity(val logical: ClassId, val assembly: String)

    private val roots = mutableMapOf<Identity, String>()
    private val logicalIds = mutableMapOf<ClassId, Identity>()
    private val boundSymbols = java.util.IdentityHashMap<FirClassLikeSymbol<*>, Identity>()
    private val enumDeclarations = java.util.IdentityHashMap<IrClassSymbol, Identity>()
    private val displayNames = mutableMapOf<String, String>()
    private val sourceRoots = hashSetOf<ClassId>()
    private val earlyCanonicalRoots = hashSetOf<ClassId>()
    private var planningSourceRoots = true
    private var claimsChanged = false
    private var displayMatcher: Regex? = null
    private var next = 0

    fun reserveSourceClassifiers(files: Iterable<KtFile>) {
        for (file in files) for (declaration in file.declarations)
            if (declaration is KtClassLikeDeclaration) declaration.getClassId()?.let(sourceRoots::add)
    }

    fun hasSourceRoot(root: ClassId): Boolean = root in sourceRoots

    fun reserveGeneratedClassifiers(ids: Iterable<ClassId>) {
        for (id in ids) {
            val root = id.outermostClassId
            if (sourceRoots.add(root) && root in earlyCanonicalRoots) claimsChanged = true
        }
    }

    fun useCanonicalRoot(root: ClassId) {
        if (planningSourceRoots) earlyCanonicalRoots.add(root)
    }

    // FIR can retain the lookup tags and symbols it loaded during annotation
    // resolution. They cannot be re-keyed after a source claimant is known.
    // Keep the claims, but rebuild the sessions and all transient bindings
    // if an already-observed canonical ID would change meaning.
    fun finishSourceRootPlanning(): Boolean {
        earlyCanonicalRoots.clear()
        if (!claimsChanged) {
            planningSourceRoots = false
            return true
        }
        claimsChanged = false
        roots.clear()
        logicalIds.clear()
        boundSymbols.clear()
        displayNames.clear()
        displayMatcher = null
        next = 0
        return false
    }

    fun scoped(logical: ClassId, assembly: String, declared: (ClassId) -> Boolean): ClassId {
        val path = logical.relativeClassName.pathSegments()
        val root = ClassId.topLevel(logical.packageFqName.child(path.first()))
        val scopedRoot = roots.getOrPut(Identity(root, assembly)) {
            var name: String
            do {
                name = "${path.first().asString()}\$dotkt\$${++next}"
            } while (ClassId(logical.packageFqName, FqName(name), false).let { it in sourceRoots || declared(it) })
            logicalIds[ClassId(logical.packageFqName, FqName(name), false)] = Identity(root, assembly)
            displayNames[name] = root.shortClassName.asString()
            displayMatcher = null
            name
        }
        val scoped = ClassId(logical.packageFqName,
            FqName((listOf(scopedRoot) + path.drop(1).map { it.asString() }).joinToString(".")), logical.isLocal)
        logicalIds[scoped] = Identity(logical, assembly)
        return scoped
    }

    fun bind(symbol: FirClassLikeSymbol<*>, logical: ClassId, assembly: String) {
        boundSymbols[symbol] = Identity(logical, assembly)
    }

    fun identity(symbol: FirClassLikeSymbol<*>): Identity? = boundSymbols[symbol]

    // Source-built KLIB enums need not have a ClrExternal annotation. Carry the
    // already bound classifier through FIR2IR, including its canonical key.
    fun convertEnumDeclarations(components: Fir2IrComponents) {
        for ((symbol, identity) in boundSymbols.toList()) {
            if (symbol !is FirRegularClassSymbol || symbol.fir.classKind != ClassKind.ENUM_CLASS) continue
            val ir = components.classifierStorage.getIrClassSymbol(symbol)
            val prior = enumDeclarations.putIfAbsent(ir, identity)
            check(prior == null || prior == identity) { "IR enum classifier has conflicting KLIB declarations" }
        }
    }

    fun enumDeclaration(symbol: IrClassSymbol): Identity? = enumDeclarations[symbol]
    fun identity(id: ClassId?): Identity? = id?.let {
        logicalIds[it] ?: identity(it.outerClassId)?.let { owner ->
            Identity(owner.logical.createNestedClassId(it.shortClassName), owner.assembly)
        }
    }
    fun logical(id: ClassId): ClassId = identity(id)?.logical ?: id

    @OptIn(org.jetbrains.kotlin.config.MessageCollectorAccess::class)
    fun installDiagnosticNames(configuration: CompilerConfiguration) {
        val original = configuration.get(CommonConfigurationKeys.MESSAGE_COLLECTOR_KEY) ?: return
        configuration.put(CommonConfigurationKeys.MESSAGE_COLLECTOR_KEY, object : MessageCollector by original {
            override fun report(severity: CompilerMessageSeverity, message: String, location: CompilerMessageSourceLocation?) {
                original.report(severity, logicalDiagnostic(message), location)
            }
        })
    }

    private fun logicalDiagnostic(message: String): String {
        if (displayNames.isEmpty() || "\$dotkt\$" !in message) return message
        val pattern = displayMatcher ?: Regex(displayNames.keys.sortedByDescending { it.length }
            .joinToString("|", "(?<![\\p{L}\\p{N}_\$])(?:", ")(?![\\p{L}\\p{N}_\$])", transform = Regex::escape))
            .also { displayMatcher = it }
        return pattern.replace(message) { displayNames.getValue(it.value) }
    }
}

// The generator's source predicates are not populated before FIR resolves
// compiler-required annotations. Use the same name cache as the provider.
@OptIn(FirExtensionApiInternals::class)
internal fun FirSession.generatedClassifierReservation(ids: ClrFirClassifierIds): (() -> Unit)? {
    val generators = extensionService.declarationGenerators
    if (generators.isEmpty()) return null
    return { generators.forEach { ids.reserveGeneratedClassifiers(it.topLevelClassIdsCache.getValue()) } }
}

internal val clrFirClassifierIdsKey = CompilerConfigurationKey.create<ClrFirClassifierIds>("DotKt classifier identities")

internal fun CompilerConfiguration.clrFirClassifierIds(): ClrFirClassifierIds =
    get(clrFirClassifierIdsKey) ?: ClrFirClassifierIds().also { put(clrFirClassifierIdsKey, it) }
