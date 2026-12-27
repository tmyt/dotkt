@file:OptIn(org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI::class)

package kotc.backend

import java.io.File
import java.nio.ByteBuffer
import java.nio.ByteOrder
import kotc.pipeline.clrFirClassifierIdsKey
import org.jetbrains.kotlin.cli.pipeline.metadata.MetadataFrontendPipelineArtifact
import org.jetbrains.kotlin.fir.backend.FirMetadataSource
import org.jetbrains.kotlin.fir.scopes.processAllFunctions
import org.jetbrains.kotlin.fir.scopes.unsubstitutedScope
import org.jetbrains.kotlin.fir.symbols.SymbolInternals
import org.jetbrains.kotlin.fir.declarations.impl.FirResolvedDeclarationStatusImpl
import org.jetbrains.kotlin.fir.pipeline.Fir2IrActualizedResult
import org.jetbrains.kotlin.ir.declarations.*

internal const val STDLIB_CONTRACT_REFERENCE_ROLE = "dotkt.stdlibContractReference"
internal const val STDLIB_CALLABLE_SOURCE_ROLE = "dotkt.stdlibCallableSource"
internal const val STDLIB_MUTATOR_SOURCE_ROLE = "dotkt.stdlibMutatorSource"

/** The stdlib KLIB is compiled from source, not projected from the reference PE.
 * Join its declarations while the reference build's temporary keys still exist. */
@OptIn(SymbolInternals::class)
internal fun bindStdlibRows(frontend: MetadataFrontendPipelineArtifact, result: Fir2IrActualizedResult, rows: File) {
    val input = ByteBuffer.wrap(rows.readBytes()).order(ByteOrder.LITTLE_ENDIAN)
    fun read(size: Int) = ByteArray(size).also { input.get(it) }.decodeToString()
    val module = read(32)
    val definitions = buildMap {
        while (input.hasRemaining()) {
            val token = input.int
            val key = read(input.int)
            put(key, module + ":" + token.toString(16).uppercase().padStart(8, '0'))
        }
    }
    val files = result.irModuleFragment.files
    val emitter = BirEmitter(null, result.irBuiltIns, files.toSet(), null, true)
    emitter.classifierIds = frontend.configuration.get(clrFirClassifierIdsKey)
    data class SelectedRow(val source: String, val physical: String)
    fun selectedRow(fn: IrFunction?) = fn?.let(emitter::declarationIdForPhysicalAllocation)?.let { source ->
        definitions[source]?.let { SelectedRow(source, it) }
    }
    fun callableRow(fn: IrFunction?) = selectedRow(fn
        ?.takeUnless { it is IrSimpleFunction && emitter.hasCompilerSuppliedOverrideBody(it) })
    val registrar = result.components.annotationsFromPluginRegistrar
    fun bind(target: IrDeclaration, first: SelectedRow?, setter: SelectedRow? = null) {
        fun bindRow(row: SelectedRow?, physicalRole: String, sourceRole: String) {
            row ?: return
            registrar.addCustomMetadataExtension(target, physicalRole, row.physical.encodeToByteArray())
            registrar.addCustomMetadataExtension(target, sourceRole, row.source.encodeToByteArray())
        }
        bindRow(first, "dotkt.method", STDLIB_CALLABLE_SOURCE_ROLE)
        bindRow(setter, "dotkt.mutator", STDLIB_MUTATOR_SOURCE_ROLE)
    }
    fun visit(container: IrDeclarationContainer) {
        for (decl in container.declarations) when (decl) {
            is IrClass -> visit(decl)
            is IrProperty -> {
                if (decl.isFakeOverride) {
                    if (decl.getter?.let(emitter::ownsInheritedAbstractDeclaration) != true) continue
                    if (callableRow(decl.getter) == null) continue
                    registrar.registerPropertyAsMetadataVisible(decl)
                }
                bind(decl, callableRow(decl.getter), callableRow(decl.setter))
            }
            is IrSimpleFunction -> if (!decl.isFakeOverride) {
                val fir = (decl.metadata as? FirMetadataSource.Function)?.fir
                if (fir?.origin?.generatedAnyMethod == true) {
                    // FIR2IR and the serializer synthesize distinct FIR objects for
                    // the same data/value class Any slot. The registrar keys by
                    // object identity; attach the row to the serializer's symbol.
                    val klass = ((container as IrClass).metadata as FirMetadataSource.Class).fir
                    val scope = klass.unsubstitutedScope(result.components.session, result.components.scopeSession, false, null)
                    val slot = buildList {
                        scope.processAllFunctions {
                            if (it.origin == fir.origin && it.callableId == fir.symbol.callableId) add(it.fir)
                        }
                    }.single()
                    decl.metadata = FirMetadataSource.Function(slot)
                }
                if (emitter.hasCompilerSuppliedOverrideBody(decl)) {
                    // The private image retains the declaration, but there is no executable
                    // MethodDef. Keep its selected source identity stable across stdlib families.
                    selectedRow(decl)?.let { selected ->
                        registrar.addCustomMetadataExtension(decl, STDLIB_CONTRACT_REFERENCE_ROLE, selected.source.encodeToByteArray())
                    }
                } else bind(decl, callableRow(decl))
            } else if (emitter.ownsInheritedAbstractDeclaration(decl)) {
                // Like dll2klib, expose a retained abstract class obligation as
                // its own declaration. It is absent from the original FIR file.
                callableRow(decl)?.let { selected ->
                    registrar.registerFunctionAsMetadataVisible(decl)
                    // The registrar copies infix and suspend, but not operator.
                    val generated = (decl.metadata as FirMetadataSource.Function).fir
                    (generated.status as FirResolvedDeclarationStatusImpl).isOperator = decl.isOperator
                    bind(decl, selected)
                }
            }
            is IrConstructor -> bind(decl, callableRow(decl))
        }
    }
    files.forEach(::visit)
}
