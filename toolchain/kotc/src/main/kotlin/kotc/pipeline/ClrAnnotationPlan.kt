package kotc.pipeline

import org.jetbrains.kotlin.fir.backend.FirMetadataSource
import org.jetbrains.kotlin.fir.declarations.FirConstructor
import org.jetbrains.kotlin.fir.declarations.utils.compilerPluginMetadata
import org.jetbrains.kotlin.fir.lazy.Fir2IrLazyConstructor
import org.jetbrains.kotlin.ir.declarations.IrConstructor
import org.msgpack.core.MessagePack

/** A reference KLIB owns which original declaration each legal presence set selects. */
internal class ClrAnnotationPlan(private val rows: List<Row>) {
    internal data class Row(val key: String, val arity: Int, val required: Set<Int>)

    val arity = rows.maxOf { it.arity }

    fun select(supplied: Set<Int>): Row? = rows.singleOrNull { row ->
        supplied.all { it < row.arity } && supplied.containsAll(row.required)
    }
}

internal const val unsupportedClrAnnotationArguments =
    "These CLR attribute arguments do not select a constructor; use a supported argument combination or an explicit constructor spelling"

internal fun FirConstructor.clrAnnotationPlan(): ClrAnnotationPlan? {
    val metadata = compilerPluginMetadata?.get("dotkt.attributeConstructors") ?: return null
    return MessagePack.newDefaultUnpacker(metadata).use { input ->
        ClrAnnotationPlan(List(input.unpackArrayHeader()) {
            check(input.unpackArrayHeader() == 3) { "Malformed CLR annotation constructor plan" }
            val identity = input.unpackString()
            val arity = input.unpackInt()
            val required = buildSet { repeat(input.unpackArrayHeader()) { add(input.unpackInt()) } }
            check(identity.isNotEmpty() && arity >= 0 && required.all { it in 0 until arity })
            ClrAnnotationPlan.Row(identity, arity, required)
        }).also { check(!input.hasNext()) { "Malformed CLR annotation constructor plan" } }
    }
}

internal fun IrConstructor.clrAnnotationPlan(): ClrAnnotationPlan? =
    ((this as? Fir2IrLazyConstructor)?.fir ?: (metadata as? FirMetadataSource.Function)?.fir as? FirConstructor)
        ?.clrAnnotationPlan()
