#nullable enable

namespace Probe.StructuralEnumeration
{
    public interface IForeignRange;

    public static class ForeignRange
    {
        public static kotlin.ranges.IntRange Create() => new();
    }
}

namespace kotlin.ranges
{
    public sealed class IntRange : Probe.StructuralEnumeration.IForeignRange;
}
