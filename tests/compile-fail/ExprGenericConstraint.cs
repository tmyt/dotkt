namespace ExpressionQuoteConstraint;

public static class Native
{
    public static int NeedsNew<T>() where T : new() => 42;
}
