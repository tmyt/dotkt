package roundtriptests.inlinearrayfactory

import NUnit.Framework.TestAttribute
import ProjectedConstructionInterop.NativeListShape
import roundtrip.inlinearrayfactory.*

class InlineArrayCollectionFactoryTests {
    @TestAttribute
    fun importedInlineFactoryClosesItsElementAfterSubstitution() {
        val leaf = arrayOf(7)
        val exact = packArray { leaf }
        check(exact[0] === leaf && NativeListShape.IsExact<Array<Int>>(exact))
        check(NativeListShape.IsExact<Array<Int>>(exactIntRows(leaf)))
        check(NativeListShape.IsExact<Array<Int>>(packForwardedArray { leaf }))
        val nativeRow = arrayOf(leaf)
        val nativeRows = packArray { nativeRow }
        check(nativeRows[0] === nativeRow && NativeListShape.IsExact<Array<Array<Int>>>(nativeRows))

        val row = arrayOf<Array<*>>(leaf)
        check(row[0] === leaf)
        var calls = 0
        val rows = packArray<Array<*>> { calls++; row }
        check(calls == 1 && rows[0] === row)
        check((packArrayOpaque<Array<*>> { row } as List<*>)[0] === row)
        val empty = arrayOf<Array<*>>()
        check(packArray<Array<*>> { empty }[0] === empty)
        check(packNullableArray<Array<*>> { row }[0] === row)
        check(packNullableArray<Array<*>> { null }[0] == null)
        check(packForwardedArray<Array<*>> { row }[0] === row)
    }
}
