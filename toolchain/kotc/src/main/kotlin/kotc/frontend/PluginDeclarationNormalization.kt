@file:OptIn(org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI::class)

package kotc.frontend

import org.jetbrains.kotlin.backend.common.extensions.IrGenerationExtension
import org.jetbrains.kotlin.backend.common.extensions.IrPluginContext
import org.jetbrains.kotlin.descriptors.Modality
import org.jetbrains.kotlin.ir.IrElement
import org.jetbrains.kotlin.ir.declarations.*
import org.jetbrains.kotlin.ir.expressions.IrFunctionExpression
import org.jetbrains.kotlin.ir.expressions.IrReturn
import org.jetbrains.kotlin.ir.types.*
import org.jetbrains.kotlin.ir.types.impl.makeTypeProjection
import org.jetbrains.kotlin.ir.util.AbstractTypeRemapper
import org.jetbrains.kotlin.ir.util.eraseIfTypeParameter
import org.jetbrains.kotlin.ir.util.remapTypes
import org.jetbrains.kotlin.ir.visitors.IrVisitorVoid
import org.jetbrains.kotlin.ir.visitors.acceptChildrenVoid
import org.jetbrains.kotlin.types.Variance

/** Normalize plugin IR before capture analysis and lifting. FIR remains the source declaration. */
internal object PluginDeclarationNormalization : IrGenerationExtension {
    override fun generate(moduleFragment: IrModuleFragment, pluginContext: IrPluginContext) {
        val context = IrTypeSystemContextImpl(pluginContext.irBuiltIns)
        val top = pluginContext.irBuiltIns.anyNType
        moduleFragment.acceptChildrenVoid(object : IrVisitorVoid() {
            override fun visitElement(element: IrElement) {
                if (element is IrFunctionExpression && element.function.typeParameters.isNotEmpty())
                    closeLambdaParameters(element.function)
                // A generated factory(): Wrapper<Bounded<T>> may omit Bounded's constraints on T.
                if (element is IrSimpleFunction && element.origin is IrDeclarationOrigin.GeneratedByPlugin &&
                    element.typeParameters.isNotEmpty() && element.modality == Modality.FINAL &&
                    element.overriddenSymbols.isEmpty()) {
                    // Never strengthen one side of a virtual contract.
                    for (parameter in element.typeParameters) {
                        if (parameter.superTypes.any { it != top }) continue
                        val bounds = resultBounds(element, parameter) - top
                        if (bounds.isNotEmpty()) parameter.superTypes = bounds.filterNot { bound ->
                            bounds.any { other -> other != bound && other.isSubtypeOf(bound, context) }
                        }
                    }
                }
                element.acceptChildrenVoid(this)
            }
        })
    }

    // A plugin can move a lambda into a non-generic scope and give the implementation
    // its own copies of type parameters. A function value has no type argument slots:
    // close those binders at their erased Kotlin bounds throughout the signature and
    // body. Real outer type parameters remain free for ordinary capture analysis.
    private fun closeLambdaParameters(function: IrSimpleFunction) {
        val parameters = function.typeParameters
        val substitution = IrTypeSubstitutor(parameters.map { it.symbol }, parameters.map {
            makeTypeProjection(it.defaultType.eraseIfTypeParameter(), Variance.INVARIANT)
        }, allowEmptySubstitution = true)
        function.typeParameters = emptyList()
        function.remapTypes(object : AbstractTypeRemapper() {
            override fun remapTypeOrNull(type: IrType): IrType = substitution.substitute(type)
        })
    }

    private fun resultBounds(factory: IrSimpleFunction, parameter: IrTypeParameter): Set<IrType> {
        val bounds = linkedSetOf<IrType>()
        fun visit(type: IrType) {
            val application = type as? IrSimpleType ?: return
            val arguments = application.arguments
            for (arg in arguments) if (arg is IrTypeProjection) visit(arg.type)
            // A projection is not an exact substitution for a dependent bound.
            if (arguments.isEmpty() || arguments.any { it !is IrTypeProjection || it.variance != Variance.INVARIANT }) return
            val owner = application.classOrNull?.owner ?: return
            val parameters = extractTypeParameters(owner)
            for ((index, arg) in arguments.withIndex()) {
                if ((arg as IrTypeProjection).type.classifierOrNull != parameter.symbol) continue
                val substitution = IrTypeSubstitutor(parameters.map { it.symbol }, arguments, true)
                for (bound in parameters[index].superTypes) {
                    val closed = substitution.substitute(bound)
                    if (closed.classifierOrNull != parameter.symbol) bounds += closed
                }
            }
        }
        visit(factory.returnType)
        // The declared result may be projected. A return of Dep<T, String> as
        // Dep<T, out String> still constructs the exact former application.
        factory.body?.acceptChildrenVoid(object : IrVisitorVoid() {
            override fun visitElement(element: IrElement) {
                if (element is IrReturn && element.returnTargetSymbol == factory.symbol)
                    visit(element.value.type)
                if (element !is IrDeclaration) element.acceptChildrenVoid(this)
            }
        })
        return bounds
    }
}
