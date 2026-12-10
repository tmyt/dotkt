namespace ScopedConstraints;

public sealed class Carrier<T>(T value)
{
    public readonly T Value = value;
}

public sealed class Ticket(int number)
{
    public readonly int Number = number;
}

public static class ConstraintApi
{
    public static Carrier<int> Value() => new(42);
    public static Ticket Existing() => new(1);
    public static T Create<T>(T existing) where T : new() => new T();
}
