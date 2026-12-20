@file:OptIn(org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI::class, org.jetbrains.kotlin.fir.symbols.SymbolInternals::class)

package kotc.backend

import org.jetbrains.kotlin.backend.common.extensions.IrGenerationExtension
import org.jetbrains.kotlin.backend.common.extensions.IrPluginContext
import org.jetbrains.kotlin.cli.pipeline.metadata.MetadataFrontendPipelineArtifact
import org.jetbrains.kotlin.descriptors.Visibilities
import org.jetbrains.kotlin.fir.backend.FirMetadataSource
import org.jetbrains.kotlin.fir.declarations.FirCallableDeclaration
import org.jetbrains.kotlin.fir.pipeline.Fir2IrActualizedResult
import org.jetbrains.kotlin.ir.declarations.*

/** Associate FIR declarations with IR targets, even when a plugin replaces a callable. */
class PluginCallableSources internal constructor(private val frontend: MetadataFrontendPipelineArtifact) : IrGenerationExtension {
    private data class Original(val function: IrSimpleFunction, val property: IrProperty?)
    private val originals = mutableMapOf<FirCallableDeclaration, Original>()

    private fun IrFunction.fir(): FirCallableDeclaration? {
        val property = (this as? IrSimpleFunction)?.correspondingPropertySymbol?.owner
        return if (property?.getter === this) (property.metadata as? FirMetadataSource.Property)?.fir
            else (metadata as? FirMetadataSource.Function)?.fir
    }

    private fun visit(container: IrDeclarationContainer, action: (IrFunction) -> Unit) {
        for (decl in container.declarations) {
            // FIR may expose members inherited through a non-public supertype.
            // Visit its declarations too; the FIR serializer owns API visibility.
            if (decl !is IrClass && decl is IrDeclarationWithVisibility && Visibilities.isPrivate(decl.visibility.delegate)) continue
            when (decl) {
                is IrSimpleFunction -> if (!decl.isFakeOverride) action(decl)
                is IrConstructor -> action(decl)
                is IrProperty -> decl.getter?.takeUnless { it.isFakeOverride || Visibilities.isPrivate(it.visibility.delegate) }
                    ?.let { action(it) }
                is IrClass -> visit(decl, action)
            }
        }
    }

    override fun generate(moduleFragment: IrModuleFragment, pluginContext: IrPluginContext) {
        for (file in moduleFragment.files) visit(file) { fn ->
            if (fn is IrSimpleFunction)
                fn.fir()?.let { originals[it] = Original(fn, fn.correspondingPropertySymbol?.owner) }
        }
    }

    internal fun metadata(result: Fir2IrActualizedResult, emitter: BirEmitter): String {
        val live = mutableSetOf<IrFunction>()
        val bindings = mutableMapOf<FirCallableDeclaration, IrFunction>()
        val representatives = mutableMapOf<FirCallableDeclaration, MutableList<IrSimpleFunction>>()
        for (file in result.irModuleFragment.files) visit(file) { fn ->
            live += fn
            fn.fir()?.let {
                if (fn is IrSimpleFunction && originals.isNotEmpty()) representatives.getOrPut(it) { mutableListOf() }.add(fn)
                bindings[it] = fn
            }
        }
        for ((source, original) in originals) {
            val candidates = representatives[source].orEmpty()
            val livePropertyGetter = original.property?.getter?.takeIf { it in live && it.correspondingPropertySymbol == original.property.symbol }
            val fn = when {
                livePropertyGetter != null -> livePropertyGetter
                original.function in candidates -> original.function // A helper may have copied its metadata.
                candidates.size == 1 -> candidates.single() // A replacement may have moved the metadata.
                candidates.isEmpty() -> original.function.takeIf { it in live } ?: continue
                else -> error("Multiple IR replacements claim the Kotlin declaration ${source.symbol}")
            }
            bindings[source] = fn
        }
        return serializeDeclarations(frontend, result, bindings, emitter)
    }
}
