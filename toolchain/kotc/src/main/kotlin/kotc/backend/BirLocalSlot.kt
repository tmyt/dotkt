package kotc.backend

import java.util.IdentityHashMap
import kotc.bir.BirAttribute
import kotc.bir.BirDefaultBody
import kotc.bir.BirExpression
import kotc.bir.BirField
import kotc.bir.BirLambdaParameter
import kotc.bir.BirLocal
import kotc.bir.BirLocalBinding
import kotc.bir.BirModifiers
import kotc.bir.BirParameter
import kotc.bir.BirSetLocal
import kotc.bir.BirSourceLocal
import kotc.bir.BirVariable
import kotc.bir.TypeNode
import org.jetbrains.kotlin.ir.declarations.IrValueDeclaration

/** Author a binding and retain its source/display name separately. */
internal class BirLocalSlot(val displayName: String) {
    val binding = BirLocalBinding()
    fun read(outer: Boolean? = null, type: TypeNode? = null) = BirLocal(binding, outer, type)
    fun write(value: BirExpression) = BirSetLocal(binding, value)

    fun variable(
        type: TypeNode,
        init: BirField<BirExpression> = BirField.Absent,
        joinNullBranch: Boolean? = null,
        outer: Boolean? = null,
        sourceLocal: BirSourceLocal? = null,
    ) = BirVariable(binding, type, name = displayName, init = init, joinNullBranch = joinNullBranch,
        outer = outer, sourceLocal = sourceLocal)

    fun parameter(
        type: TypeNode,
        outer: Boolean? = null,
        mods: BirModifiers? = null,
        defaultValue: BirExpression? = null,
        defaultBir: BirDefaultBody? = null,
        ctxFnType: Int? = null,
        sharedCellType: TypeNode? = null,
        attrs: List<BirAttribute>? = null,
    ) = BirParameter(displayName, binding, type, outer, mods, defaultValue, defaultBir, ctxFnType, sharedCellType, attrs)

    fun lambdaParameter(type: TypeNode) = BirLambdaParameter(displayName, binding, type)
}

internal fun List<BirLocalSlot>.methodParameters(types: List<TypeNode>) =
    zip(types) { binding, type -> binding.parameter(type) }

internal fun List<BirLocalSlot>.lambdaParameters(types: List<TypeNode>) =
    zip(types) { binding, type -> binding.lambdaParameter(type) }

internal fun List<BirLocalSlot>.arguments() = map { it.read() }

/** Child projections allocate their own occurrences, but still select already
 * bound enclosing declarations by IR identity, never by slot spelling. */
internal class BirLocalFrame(private val enclosing: BirLocalFrame? = null) {
    private val owned = IdentityHashMap<IrValueDeclaration, BirLocalSlot>()

    fun formal(declaration: IrValueDeclaration, create: () -> BirLocalSlot): BirLocalSlot =
        owned.getOrPut(declaration, create)

    fun declare(declaration: IrValueDeclaration, binding: BirLocalSlot): BirLocalSlot {
        check(owned.put(declaration, binding) == null) { "Local declared twice in one BIR projection: ${declaration.name}" }
        return binding
    }

    fun select(declaration: IrValueDeclaration): BirLocalSlot? =
        owned[declaration] ?: enclosing?.select(declaration)
}
