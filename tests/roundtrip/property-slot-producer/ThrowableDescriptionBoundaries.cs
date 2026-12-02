using System;

namespace DotKt.Tests.Suppression;

public sealed class NativeObservableDescription(string text, Exception? failure) : Exception("native-message")
{
    public int Calls { get; private set; }

    public override string ToString()
    {
        Calls++;
        if (failure is not null) throw failure;
        return text;
    }
}

public sealed class NativeMessageDescription(string? message) : Exception
{
    public override string Message => message!;
}

public sealed class NativeGenericDescription<T>(string message) : Exception(message);

public static class ThrowableDescriptionBoundaryFactory
{
    public static Exception Generic() => new NativeGenericDescription<string>("generic");

    public static Exception Captured()
    {
        try { throw new Exception("native-root", new Exception("native-cause")); }
        catch (Exception error) { return error; }
    }
}
