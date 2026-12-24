@file:OptIn(org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI::class)

package kotc.backend

import org.jetbrains.kotlin.ir.declarations.IrDeclarationOrigin
import org.jetbrains.kotlin.ir.declarations.IrModuleFragment
import org.jetbrains.kotlin.ir.declarations.IrSimpleFunction
import org.jetbrains.kotlin.ir.expressions.*
import org.jetbrains.kotlin.ir.expressions.impl.IrBlockImpl
import org.jetbrains.kotlin.ir.expressions.impl.IrFunctionReferenceImpl
import org.jetbrains.kotlin.ir.expressions.impl.IrLocalDelegatedPropertyReferenceImpl
import org.jetbrains.kotlin.ir.expressions.impl.IrPropertyReferenceImpl
import org.jetbrains.kotlin.ir.symbols.IrLocalDelegatedPropertySymbol
import org.jetbrains.kotlin.ir.symbols.IrPropertySymbol
import org.jetbrains.kotlin.ir.visitors.IrElementTransformerVoid
import org.jetbrains.kotlin.ir.visitors.transformChildrenVoid

/** Give all BIR passes the same reference shape, including capture analysis. FIR 2.5 uses rich
 * references even for direct calls. Only the adapter's call carries the instantiated type arguments;
 * the selected declaration itself comes from the symbol, never a signature lookup. */
internal fun IrModuleFragment.normalizeCallableReferences() = transformChildrenVoid(object : IrElementTransformerVoid() {
    override fun visitRichFunctionReference(expression: IrRichFunctionReference): IrExpression = with(expression) {
        transformChildrenVoid()
        val adapter = invokeFunction
        val target = reflectionTargetSymbol
        val call = adapter.forwardedExpression() as? IrFunctionAccessExpression
        if (target == null || adapter.origin == IrDeclarationOrigin.ADAPTER_FOR_CALLABLE_REFERENCE || call?.symbol != target) {
            val reference = IrFunctionReferenceImpl(startOffset, endOffset, type, adapter.symbol, 0, target, origin).also {
                boundValues.forEachIndexed { i, value -> it.arguments[i] = value }
            }
            // Keep the adapter declaration reachable by capture analysis, as for source local functions.
            return IrBlockImpl(startOffset, endOffset, type, origin, listOf(adapter, reference))
        }
        IrFunctionReferenceImpl(startOffset, endOffset, type, target, call.typeArguments.size, target, origin).also {
            it.bindCall(call, adapter, boundValues)
        }
    }

    override fun visitRichPropertyReference(expression: IrRichPropertyReference): IrExpression = with(expression) {
        transformChildrenVoid()
        when (val target = reflectionTargetSymbol) {
            is IrLocalDelegatedPropertySymbol -> IrLocalDelegatedPropertyReferenceImpl(
                startOffset, endOffset, type, target, requireNotNull(target.owner.delegate).symbol,
                target.owner.getter.symbol, target.owner.setter?.symbol, origin,
            )
            is IrPropertySymbol -> {
                val read = getterFunction.forwardedExpression()
                val call = read as? IrCall
                val field = read as? IrGetField
                val setter = setterFunction?.forwardedExpression() as? IrCall
                val reference = IrPropertyReferenceImpl(startOffset, endOffset, type, target, call?.typeArguments?.size ?: 0,
                    field?.symbol, call?.symbol, setter?.symbol, origin).also {
                    if (call != null) it.bindCall(call, getterFunction, boundValues)
                    else if (field?.receiver != null && boundValues.isNotEmpty()) it.arguments[0] = boundValues.single()
                }
                // A static getter may discard the receiver, but evaluating it is still observable.
                if (boundValues.isNotEmpty() && reference.arguments.none { it != null })
                    IrBlockImpl(startOffset, endOffset, type, origin, boundValues + reference)
                else reference
            }
            else -> expression
        }
    }
})

private tailrec fun IrExpression.unwrapped(): IrExpression =
    if (this is IrTypeOperatorCall) argument.unwrapped() else this

private fun IrSimpleFunction.forwardedExpression(): IrExpression? =
    ((body as? IrBlockBody)?.statements?.singleOrNull() as? IrReturn)?.value?.unwrapped()

// The adapter takes bound values first, in capture order. The target may have a different
// parameter order (in particular, context arguments precede a bound receiver in the adapter).
private fun IrCallableReference<*>.bindCall(call: IrFunctionAccessExpression, adapter: IrSimpleFunction, bound: List<IrExpression>) {
    call.typeArguments.forEachIndexed { i, type -> typeArguments[i] = type }
    if (bound.isEmpty()) return
    call.arguments.forEachIndexed { index, argument ->
        val read = argument?.unwrapped() as? IrGetValue ?: return@forEachIndexed
        val slot = adapter.parameters.indexOfFirst { it.symbol == read.symbol }
        if (slot in bound.indices) arguments[index] = bound[slot]
    }
}
