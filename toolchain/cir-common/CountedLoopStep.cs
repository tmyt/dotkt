namespace DotKt.Cir;

// The Int32 counter cannot wrap to the opposite end of the comparison range.
// Shared by the CIR emitter and the suspend pass that expands this loop to CFG.
internal static class CountedLoopStep
{
    internal static (int LastSafe, bool Increasing)? Guard(int step, string comparison) => step switch
    {
        1 when comparison == "<" => null, // the header already excludes Int32.MaxValue
        > 0 => (int.MaxValue - step, true),
        < 0 => (int.MinValue - step, false),
        _ => null,
    };
}
