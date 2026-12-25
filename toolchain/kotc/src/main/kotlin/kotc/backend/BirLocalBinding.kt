package kotc.backend

import java.util.IdentityHashMap
import kotc.bir.BirAttribute
import kotc.bir.BirDefaultBody
import kotc.bir.BirExpression
import kotc.bir.BirField
import kotc.bir.BirLambdaParameter
import kotc.bir.BirLocal
import kotc.bir.BirModifiers
import kotc.bir.BirParameter
import kotc.bir.BirSetLocal
import kotc.bir.BirSourceLocal
import kotc.bir.BirVariable
import kotc.bir.TypeNode
import org.jetbrains.kotlin.ir.declarations.IrValueDeclaration

/** One emitted binding occurrence, independent of its source/debug name. Until
 * the wire migrates, only the BIR projection uses the occurrence's slot spelling. */
internal class BirLocalBinding(val wireName: String) {
    fun read(outer: Boolean? = null, type: TypeNode? = null) = BirLocal(wireName, outer, type)
    fun write(value: BirExpression) = BirSetLocal(wireName, value)

    fun variable(
        type: TypeNode,
        init: BirField<BirExpression> = BirField.Absent,
        joinNullBranch: Boolean? = null,
        outer: Boolean? = null,
        sourceLocal: BirSourceLocal? = null,
    ) = BirVariable(wireName, type, init, joinNullBranch, outer, sourceLocal)

    fun parameter(
        type: TypeNode,
        outer: Boolean? = null,
        mods: BirModifiers? = null,
        defaultValue: BirExpression? = null,
        defaultBir: BirDefaultBody? = null,
        ctxFnType: Int? = null,
        sharedCellType: TypeNode? = null,
        attrs: List<BirAttribute>? = null,
    ) = BirParameter(wireName, type, outer, mods, defaultValue, defaultBir, ctxFnType, sharedCellType, attrs)

    fun lambdaParameter(type: TypeNode) = BirLambdaParameter(wireName, type)
}

internal fun List<BirLocalBinding>.methodParameters(types: List<TypeNode>) =
    zip(types) { binding, type -> binding.parameter(type) }

internal fun List<BirLocalBinding>.lambdaParameters(types: List<TypeNode>) =
    zip(types) { binding, type -> binding.lambdaParameter(type) }

internal fun List<BirLocalBinding>.arguments() = map { it.read() }

/** Child projections allocate their own occurrences, but still select already
 * bound enclosing declarations by IR identity, never by slot spelling. */
internal class BirLocalFrame(private val enclosing: BirLocalFrame? = null) {
    private val owned = IdentityHashMap<IrValueDeclaration, BirLocalBinding>()

    fun formal(declaration: IrValueDeclaration, create: () -> BirLocalBinding): BirLocalBinding =
        owned.getOrPut(declaration, create)

    fun declare(declaration: IrValueDeclaration, binding: BirLocalBinding): BirLocalBinding {
        check(owned.put(declaration, binding) == null) { "Local declared twice in one BIR projection: ${declaration.name}" }
        return binding
    }

    fun select(declaration: IrValueDeclaration): BirLocalBinding? =
        owned[declaration] ?: enclosing?.select(declaration)
}
