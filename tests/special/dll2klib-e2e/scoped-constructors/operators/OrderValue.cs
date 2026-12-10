using scoped.constructor;

namespace ScopedComparison;

public sealed class OrderValue
{
    private readonly int sign;
    public OrderValue(int sign) => this.sign = sign;

    public static ComparisonOperand<string, int, object>? EmptyOperand() => null;

    public static bool operator <(OrderValue left, ComparisonOperand<string, int, object>? right) =>
        Compare(left, right) < 0;
    public static bool operator >(OrderValue left, ComparisonOperand<string, int, object>? right) =>
        Compare(left, right) > 0;

    private static int Compare(OrderValue left, ComparisonOperand<string, int, object>? right) =>
#if COMPARISON_DECOY
        throw new System.InvalidOperationException("Wrong comparison declaration.");
#else
        right is null ? left.sign : 0;
#endif
}
