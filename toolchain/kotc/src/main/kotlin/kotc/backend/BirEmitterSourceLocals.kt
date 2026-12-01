package kotc.backend

import kotc.bir.BirSourceLocal
import kotc.bir.BirSourcePoint
import kotc.bir.BirSourceScope
import kotc.bir.BirStatement
import org.jetbrains.kotlin.ir.IrElement
import org.jetbrains.kotlin.ir.declarations.IrDeclarationOrigin
import org.jetbrains.kotlin.ir.declarations.IrVariable
import org.jetbrains.kotlin.ir.declarations.IrFunction
import org.jetbrains.kotlin.ir.expressions.IrBlock
import org.jetbrains.kotlin.ir.expressions.IrBlockBody
import org.jetbrains.kotlin.ir.expressions.IrBody
import org.jetbrains.kotlin.ir.visitors.IrVisitorVoid
import org.jetbrains.kotlin.ir.visitors.acceptChildrenVoid
import java.util.IdentityHashMap

internal class SourceLocalScopes {
    private val scopes = IdentityHashMap<IrElement, String>()
    private val declarations = IdentityHashMap<IrVariable, BirSourceLocal>()
    private val used = HashSet<String>()

    fun index(module: IrElement) {
        var scope: String? = null
        module.acceptChildrenVoid(object : IrVisitorVoid() {
            override fun visitElement(element: IrElement) {
                val previous = scope
                if (element is IrFunction) scope = null
                if (element is IrBlock || element is IrBlockBody) {
                    scope = scopes.getOrPut(element) { "scope:${scopes.size}" }
                }
                if (element is IrVariable && scope != null)
                    declarations.getOrPut(element) { BirSourceLocal("local:${declarations.size}", element.name.asString(), scope) }
                element.acceptChildrenVoid(this)
                scope = previous
            }
        })
    }

    fun local(variable: IrVariable): BirSourceLocal? = declarations[variable]?.also { used.add(it.scopeId!!) }
    fun scope(element: IrElement): String? = scopes[element]?.takeIf { it in used }
}

internal fun BirEmitter.sourceBodyStatements(body: IrBody?): List<BirStatement> =
    if (body is IrBlockBody) sourceScopedStatements(body) { body.statements.flatMap { stmt(it) } } else emptyList()

internal fun BirEmitter.sourceLocal(variable: IrVariable): BirSourceLocal? {
    // Capture reconstruction is not a source-local slot: its declaration owns a shared location instead.
    if (variable.origin != IrDeclarationOrigin.DEFINED || isRefCell(variable) || sourcePoint(variable) == null) return null
    return sourceLocalScopes.local(variable)
}

internal fun <T> BirEmitter.withSourceScope(node: IrElement, render: () -> T): Pair<T, String?> {
    val value = render()
    return value to if (suppressSourcePoints || fileEntry?.supportsDebugInfo != true) null else sourceLocalScopes.scope(node)
}

internal fun sourceScopeStatements(statements: List<BirStatement>, scope: String?): List<BirStatement> =
    if (scope == null) statements else listOf(BirSourcePoint(scope = BirSourceScope(scope, true))) +
        statements + BirSourcePoint(scope = BirSourceScope(scope, false))

internal fun BirEmitter.sourceScopedStatements(node: IrElement, render: () -> List<BirStatement>): List<BirStatement> {
    val (statements, scope) = withSourceScope(node, render)
    return sourceScopeStatements(statements, scope)
}
