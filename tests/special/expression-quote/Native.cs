namespace expressionquote;

public class Owner<T>(T age)
{
    public T Age { get; } = age;
    public static int Calls { get; set; }

    public bool Accept<U>(T age, U note)
    {
        Calls++;
        return note is string text && text == "selected" && age is int n && n >= 18;
    }

    public bool Accept<U>(T age, U note, int extra) =>
        throw new System.InvalidOperationException("the unselected overload ran");
}

public sealed class User(int age) : Owner<int>(age);
