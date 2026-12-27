namespace UnsignedArrayMemberInterop;

public sealed class ArrayReader<T>(T result)
{
    public T Read(uint[] values)
    {
        values[0] = 37;
        return result;
    }
}

public static class NativeArrays
{
    public static byte[] Bytes() => [0, 128, byte.MaxValue];
    public static ushort[] Shorts() => [0, 32768, ushort.MaxValue];
    public static uint[] Ints() => [0, 2147483648u, uint.MaxValue];
    private static readonly uint[][] Slots = [Ints()];
    public static ref uint[] RefInts() => ref Slots[0];
    public static ulong[] Longs() => [0, 9223372036854775808uL, ulong.MaxValue];

    public static uint[] ReplaceDuringCallback(ref uint[] slot, System.Action callback)
    {
        slot = [uint.MaxValue];
        callback();
        return slot;
    }

    public static object RawArray() => Ints();

    public static uint[][] Exchange(uint[][] rows, uint[] row)
    {
        rows[0] = row;
        return rows;
    }

    public static void Touch(byte[] bytes, ushort[] shorts, uint[] ints, ulong[] longs)
    {
        bytes[0] = byte.MaxValue;
        shorts[0] = ushort.MaxValue;
        ints[0] = uint.MaxValue;
        longs[0] = ulong.MaxValue;
    }

    public static void Replace(ref byte[] bytes, ref ushort[] shorts, ref uint[] ints, out ulong[] longs)
    {
        bytes = [7];
        shorts = [7];
        ints = [7];
        longs = [7];
    }

    public static void TouchScalars(ref byte b, ref ushort s, ref uint i, out ulong l)
    {
        b ^= 1;
        s ^= 2;
        i ^= 4;
        l = 0x8000_0000_0000_0008UL;
    }
}
