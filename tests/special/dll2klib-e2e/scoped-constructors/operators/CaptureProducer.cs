namespace Probe.Scope;

public interface IFrameItem { int Id { get; } }
public sealed class Item(int id) : IFrameItem { public int Id { get; } = id; }
public sealed class CaptureBox<T>(T value) where T : IFrameItem
{
    public T Value { get; } = value;
}

public static class Reader
{
    public static int Read<T>(CaptureBox<T> box, ref int count) where T : IFrameItem
        => count += box.Value.Id;
}
