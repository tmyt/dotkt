@file:OptIn(org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI::class, org.jetbrains.kotlin.fir.symbols.SymbolInternals::class)

package kotc.backend

import org.jetbrains.kotlin.backend.common.extensions.IrGenerationExtension
import org.jetbrains.kotlin.backend.common.extensions.IrPluginContext
import org.jetbrains.kotlin.cli.pipeline.metadata.MetadataFrontendPipelineArtifact
import org.jetbrains.kotlin.descriptors.Visibilities
import org.jetbrains.kotlin.fir.backend.FirMetadataSource
import org.jetbrains.kotlin.fir.declarations.FirCallableDeclaration
import org.jetbrains.kotlin.fir.declarations.FirRegularClass
import org.jetbrains.kotlin.fir.pipeline.Fir2IrActualizedResult
import org.jetbrains.kotlin.ir.declarations.*

/** Associate FIR declarations with the surviving IR targets, including plugin replacements. */
class PluginCallableSources internal constructor(private val frontend: MetadataFrontendPipelineArtifact) : IrGenerationExtension {
    // Snapshot the binder and value occurrences, not just the mutable function.
    // A plugin may reorder parameters in place without changing their count.
    private fun IrFunction.layout() = Triple(
        typeParameters.map { it.symbol to it.superTypes.toList() },
        parameters.map { Triple(it.symbol, it.kind, it.type) },
        returnType,
    )
    private inner class Original(val function: IrFunction, val property: IrProperty?) {
        val layout = function.layout()
        val setterLayout = property?.setter?.layout()
    }
    private val originals = mutableMapOf<FirCallableDeclaration, Original>()

    private fun IrFunction.fir(): FirCallableDeclaration? {
        val property = (this as? IrSimpleFunction)?.correspondingPropertySymbol?.owner
        return if (property?.getter === this) (property.metadata as? FirMetadataSource.Property)?.fir
            else (metadata as? FirMetadataSource.Function)?.fir
    }

    private fun IrClass.fir() = (metadata as? FirMetadataSource.Class)?.fir as? FirRegularClass
    private fun IrClass.layout() = generateSequence(this) { if (it.isInner) it.parent as? IrClass else null }
        .flatMap { it.typeParameters }.map { Triple(it.symbol, it.variance, it.superTypes.toList()) }.toList()
    private inner class OriginalClass(val target: IrClass) {
        val layout = target.layout()
    }
    private val originalClasses = mutableMapOf<FirRegularClass, OriginalClass>()

    private fun visit(container: IrDeclarationContainer, onClass: (IrClass) -> Unit, action: (IrFunction) -> Unit) {
        for (decl in container.declarations) {
            // FIR may expose members inherited through a non-public supertype.
            // Visit its declarations too; the FIR serializer owns API visibility.
            if (decl !is IrClass && decl is IrDeclarationWithVisibility && Visibilities.isPrivate(decl.visibility.delegate)) continue
            when (decl) {
                is IrSimpleFunction -> if (!decl.isFakeOverride) action(decl)
                is IrConstructor -> action(decl)
                is IrProperty -> decl.getter?.takeUnless { it.isFakeOverride || Visibilities.isPrivate(it.visibility.delegate) }
                    ?.let { action(it) }
                is IrClass -> {
                    onClass(decl)
                    visit(decl, onClass, action)
                }
            }
        }
    }

    override fun generate(moduleFragment: IrModuleFragment, pluginContext: IrPluginContext) {
        for (file in moduleFragment.files) visit(file, { type ->
            type.fir()?.let { originalClasses[it] = OriginalClass(type) }
        }) { fn ->
            fn.fir()?.let { originals[it] = Original(fn, (fn as? IrSimpleFunction)?.correspondingPropertySymbol?.owner) }
        }
    }

    internal fun metadata(result: Fir2IrActualizedResult, emitter: BirEmitter): String {
        val live = mutableSetOf<IrFunction>()
        val bindings = mutableMapOf<FirCallableDeclaration, IrFunction>()
        val representatives = mutableMapOf<FirCallableDeclaration, MutableList<IrFunction>>()
        val liveClasses = mutableSetOf<IrClass>()
        for (file in result.irModuleFragment.files) visit(file, liveClasses::add) { fn ->
            live += fn
            fn.fir()?.let {
                if (it in originals) representatives.getOrPut(it) { mutableListOf() }.add(fn)
                bindings[it] = fn
            }
        }
        // A surviving original owns the link even if a plugin cleared its
        // metadata or copied it onto helpers earlier in traversal order.
        val classes = mutableMapOf<FirRegularClass, IrClass>()
        for ((source, original) in originalClasses)
            if (original.target in liveClasses) classes[source] = original.target
        for (type in liveClasses) {
            val source = type.fir() ?: continue
            if (originalClasses[source]?.target in liveClasses) continue
            check(classes.put(source, type) == null) { "Multiple IR replacements claim the Kotlin declaration ${source.symbol}" }
        }
        val changedClasses = classes.filter { (source, type) ->
            originalClasses[source]?.layout?.let { it != type.layout() } == true
        }.values.toSet()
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
        return serializeDeclarations(frontend, result, bindings, classes, changedClasses, emitter) { declaration, target ->
            // Without IR extensions the capture pass is not installed.
            val original = originals[declaration] ?: return@serializeDeclarations false
            val before = if (target === (target as? IrSimpleFunction)?.correspondingPropertySymbol?.owner?.setter)
                original.setterLayout else original.layout
            target.parent in changedClasses || before != target.layout()
        }
    }
}
