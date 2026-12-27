@file:OptIn(ExperimentalUnsignedTypes::class)

import NUnit.Framework.TestAttribute
import UnsignedArrayMemberInterop.NativeArrays
import UnsignedArrayMemberInterop.ArrayReader
import kotlin.clr.byref

class UnsignedArrayMemberInteropTests {
    @TestAttribute
    fun nativeArgumentsMutationAndRefOutKeepMemberQueriesLive() {
        var bytes = NativeArrays.Bytes()
        var shorts = NativeArrays.Shorts()
        var ints = NativeArrays.Ints()
        var longs = NativeArrays.Longs()
        check(bytes.containsAll(listOf<UByte>(0u, 128u, UByte.MAX_VALUE)))
        check(shorts.containsAll(listOf<UShort>(0u, 32768u, UShort.MAX_VALUE)))
        check(ints.containsAll(listOf(0u, 2147483648u, UInt.MAX_VALUE)))
        val copied: Any = NativeArrays.RefInts()
        check(copied is UIntArray && NativeArrays.RefInts().containsAll(listOf(UInt.MAX_VALUE)))
        check(longs.containsAll(listOf(0uL, 9223372036854775808uL, ULong.MAX_VALUE)))
        val signed = ints.asIntArray()
        NativeArrays.Touch(bytes, shorts, ints, longs)
        check(UByte.MAX_VALUE in bytes && UShort.MAX_VALUE in shorts)
        check(UInt.MAX_VALUE in ints && ULong.MAX_VALUE in longs && signed[0] == -1)
        NativeArrays.Replace(byref(bytes), byref(shorts), byref(ints), byref(longs))
        check(bytes.size == 1 && bytes.containsAll(listOf<UByte>(7u)))
        check(shorts.size == 1 && shorts.containsAll(listOf<UShort>(7u)))
        check(ints.size == 1 && ints.containsAll(listOf(7u)))
        check(longs.size == 1 && longs.containsAll(listOf(7uL)))
        check(signed[0] == -1)

        val saved: Collection<UInt> = ints
        val after = NativeArrays.ReplaceDuringCallback(byref(ints), System.Action {
            check(ints[0] == UInt.MAX_VALUE)
            ints = uintArrayOf(42u)
        })
        check(saved.single() == 7u && after.single() == 42u)
        after[0] = 23u
        check(ints[0] == 23u)
        check(NativeArrays.RawArray() !is UIntArray)
        val rows = arrayOf(uintArrayOf(1u))
        val replacement = intArrayOf(-1)
        check(NativeArrays.Exchange(rows, replacement.asUIntArray()) === rows)
        val row: Any = rows[0]
        check(row is UIntArray && row[0] == UInt.MAX_VALUE)
        row[0] = 9u
        check(replacement[0] == 9)
        val reader: ArrayReader<*> = ArrayReader<String>("read")
        val view = replacement.asUIntArray()
        check(reader.Read(view) == "read" && replacement[0] == 37)
        val cloneable: System.ICloneable = view
        check(cloneable.Clone() is System.Array)

        var b: UByte = 0x80u
        var s: UShort = 0x8000u
        var i = 0x8000_0000u
        var l = 0uL
        NativeArrays.TouchScalars(byref(b), byref(s), byref(i), byref(l))
        check(b == 0x81u.toUByte() && s == 0x8002u.toUShort())
        check(i == 0x8000_0004u && l == 0x8000_0000_0000_0008uL)
    }
}
