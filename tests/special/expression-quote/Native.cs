namespace expressionquote;

public class Owner<T>(T age)
{
    public T Age { get; } = age;
    public T Value = age;
    public static int Calls { get; set; }

    public T ReadValue() => Value;

    public bool Accept<U>(T age, U note)
    {
        Calls++;
        return note is string text && text == "selected" && age is int n && n >= 18;
    }

    public bool Accept<U>(T age, U note, int extra) =>
        throw new System.InvalidOperationException("the unselected overload ran");
}

public sealed class User(int age) : Owner<int>(age);

public sealed class NeedsDefault<T> where T : new();

public static class QuotedCalls
{
    public static int Read<T>(NeedsDefault<T> value) where T : new() => value is null ? -1 : 42;
    public static T? Echo<T>(T? value) where T : class => value;
}
