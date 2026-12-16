namespace EventPropertySlotInterop;

public interface IHasObject
{
    object Changed { get; }
}

public interface IHandleProperty
{
    object PropertyChanged { get; }
}

public interface IMixedEvent : System.ComponentModel.INotifyPropertyChanged, IHandleProperty { }

public class NativePublisher<T>
{
    public event System.Action<T>? Changed;
    public void FireNative(T value) => Changed?.Invoke(value);
}

public class NativePublisherWithStaticHider : NativePublisher<string>
{
    public static new event System.Action<int>? Changed;
    public static void FireHider(int value) => Changed?.Invoke(value);
}

public interface IDefaultChanged
{
    event System.Action<string> Changed { add { } remove { } }
}

public abstract class AbstractNativePublisher
{
    public abstract event System.Action<string> Changed;
}
