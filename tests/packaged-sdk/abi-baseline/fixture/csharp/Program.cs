#nullable enable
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

string?[] shared = { "first", null };
var calls = 0;
string?[] updated = MiddleKt.updateSharedTexts(shared, (string? value) => (++calls) switch
{
    1 when value == "first" => null,
    2 when value is null && shared[0] is null => "second",
    _ => throw new InvalidOperationException("Unexpected shared-text callback")
});
if (!ReferenceEquals(updated, shared) || calls != 2 || shared[0] is not null || shared[1] != "second")
    throw new InvalidOperationException("Shared-text mutation changed identity or values");
Console.WriteLine($"shared={shared[0] ?? "null"}/{shared[1]}");

public sealed class ClrStep : Step
{
    public ClrStep() : base(7) { }
    public override int step(int value) => base.step(value + 1) + 2;
}

public sealed class ClrCombine : Combine
{
    public int mix(int left, int right) => 100 * left + right;
}
