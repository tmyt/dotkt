package kotc.backend

import kotc.bir.BirDeclarationPosition
import kotc.bir.BirSourceSpan
import org.jetbrains.kotlin.ir.declarations.IrDeclarationOrigin
import org.jetbrains.kotlin.ir.declarations.impl.IrFactoryImpl
import org.jetbrains.kotlin.ir.symbols.UnsafeDuringIrConstructionAPI
import org.jetbrains.kotlin.ir.symbols.impl.IrTypeParameterSymbolImpl
import org.jetbrains.kotlin.ir.util.NaiveSourceBasedFileEntryImpl
import org.jetbrains.kotlin.name.Name
import org.jetbrains.kotlin.types.Variance
import kotlin.test.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull

@OptIn(UnsafeDuringIrConstructionAPI::class)
class DiagnosticLocationTest {
    private fun node(offset: Int) = IrFactoryImpl.createTypeParameter(offset, offset + 1,
        IrDeclarationOrigin.DEFINED, Name.identifier("T"), IrTypeParameterSymbolImpl(),
        Variance.INVARIANT, 0, false)

    private fun emitter() = BirEmitter().apply {
        fileEntry = NaiveSourceBasedFileEntryImpl("Offsets.kt", intArrayOf(0, 10, 25), 40, 0)
    }

    @Test
    fun diagnosticsUseOneBasedLinesAndColumns() {
        val emitter = emitter()
        for ((offset, line, column) in listOf(Triple(0, 1, 1), Triple(10, 2, 1), Triple(28, 3, 4))) {
            val location = emitter.locationOf(node(offset))!!
            assertEquals("Offsets.kt", location.path)
            assertEquals(line, location.line)
            assertEquals(column, location.column)
        }
    }

    @Test
    fun declarationAndSteppingPositionsStayOneBased() {
        val emitter = emitter()
        val node = node(28)
        assertEquals(BirDeclarationPosition("Offsets.kt", 3, 4), emitter.sourcePosition(node))
        assertEquals(BirSourceSpan("Offsets.kt", 3, 4, 3, 5), emitter.sourcePoint(node)!!.span)
    }

    @Test
    fun syntheticAndMissingNodesKeepFileOnlyLocations() {
        val emitter = emitter()
        for (node in listOf(null, node(-1))) {
            val location = emitter.locationOf(node)!!
            assertEquals("Offsets.kt", location.path)
            assertEquals(-1, location.line)
            assertEquals(-1, location.column)
            assertEquals(BirDeclarationPosition("Offsets.kt"), emitter.sourcePosition(node))
        }
        assertNull(BirEmitter().locationOf(node(0)))
        assertNull(BirEmitter().sourcePosition(node(0)))
    }

    @Test
    fun unmappableOffsetKeepsFileOnlyLocation() {
        val emitter = BirEmitter().apply {
            fileEntry = NaiveSourceBasedFileEntryImpl("Offsets.kt", intArrayOf(), 0, 0)
        }
        val node = node(0)
        val location = emitter.locationOf(node)!!
        assertEquals("Offsets.kt", location.path)
        assertEquals(-1, location.line)
        assertEquals(-1, location.column)
        assertEquals(BirDeclarationPosition("Offsets.kt"), emitter.sourcePosition(node))
        assertNull(emitter.sourcePoint(node))
    }
}
