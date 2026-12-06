package kotc.pipeline

import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSeverity
import org.jetbrains.kotlin.cli.common.messages.CompilerMessageSourceLocation
import org.jetbrains.kotlin.cli.common.messages.MessageCollector
import org.jetbrains.kotlin.config.CommonConfigurationKeys
import org.jetbrains.kotlin.config.CompilerConfiguration
import org.jetbrains.kotlin.config.CompilerConfigurationKey
import org.jetbrains.kotlin.fir.symbols.impl.FirClassLikeSymbol
import org.jetbrains.kotlin.name.ClassId
import org.jetbrains.kotlin.name.FqName

/** FIR's deserialized type tags store a ClassId, not an assembly. Only a
 * collision needs a private ID. Never emit that ID into a Kotlin signature. */
internal class ClrFirClassifierIds {
    data class Identity(val logical: ClassId, val assembly: String)

    private val roots = mutableMapOf<Identity, String>()
    private val logicalIds = mutableMapOf<ClassId, Identity>()
    private val boundSymbols = java.util.IdentityHashMap<FirClassLikeSymbol<*>, Identity>()
    private val displayNames = mutableMapOf<String, String>()
    private var displayMatcher: Regex? = null
    private var next = 0

    fun scoped(logical: ClassId, assembly: String, declared: (ClassId) -> Boolean): ClassId {
        val path = logical.relativeClassName.pathSegments()
        val root = ClassId.topLevel(logical.packageFqName.child(path.first()))
        val scopedRoot = roots.getOrPut(Identity(root, assembly)) {
            var name: String
            do {
                name = "${path.first().asString()}\$dotkt\$${++next}"
            } while (declared(ClassId(logical.packageFqName, FqName(name), false)))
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

internal val clrFirClassifierIdsKey = CompilerConfigurationKey.create<ClrFirClassifierIds>("DotKt classifier identities")

internal fun CompilerConfiguration.clrFirClassifierIds(): ClrFirClassifierIds =
    get(clrFirClassifierIdsKey) ?: ClrFirClassifierIds().also { put(clrFirClassifierIdsKey, it) }
