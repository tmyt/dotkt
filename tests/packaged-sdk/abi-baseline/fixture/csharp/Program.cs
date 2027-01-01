using System;
using System.Runtime.InteropServices;
using abi.baseline;

var record = new LayoutRecord { left = 4, right = 9 };
if (record.checksum() != 493 ||
    Marshal.OffsetOf<LayoutRecord>(nameof(LayoutRecord.left)).ToInt32() != 0 ||
    Marshal.OffsetOf<LayoutRecord>(nameof(LayoutRecord.right)).ToInt32() != 4)
    throw new InvalidOperationException("LayoutRecord storage contract changed");

Console.WriteLine($"dispatch={MiddleKt.route(new ClrStep(), new ClrCombine(), 4)}");
Console.WriteLine($"generic={ProducerKt.second<string, int>("discard", 19)}");

public sealed class ClrStep : Step
{
    public ClrStep() : base(7) { }
    public override int step(int value) => base.step(value + 1) + 2;
}

public sealed class ClrCombine : Combine
{
    public int mix(int left, int right) => 100 * left + right;
}
