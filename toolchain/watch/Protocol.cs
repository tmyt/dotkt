using System.IO.Pipes;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DotKt.Watch;

internal enum Command { Query, Apply, Notify, Bind, ApplyGraph }
internal enum Status { Ready, Applied, Rejected, Unknown, Unsupported }
internal enum Notification { None, NoHandlers, CacheCleared, Delivered, Failed }
internal readonly record struct Generation(Guid Session, Guid Module, int Number, Guid EncId);
internal sealed record Request(Command Command, Generation Update, byte[]? Metadata = null, byte[]? IL = null,
    int[]? ChangedTypes = null, Request[]? Members = null, string? LibraryPath = null);
internal sealed record Receipt(Generation Current, Status Status, Notification Notification = Notification.None,
    string? Diagnostic = null, Generation[]? Members = null);

[JsonSerializable(typeof(Request))]
[JsonSerializable(typeof(Receipt))]
internal partial class ProtocolJson : JsonSerializerContext { }

internal static class Protocol
{
    internal const string SessionKey = "DOTKT_WATCH_SESSION";
    internal const string PriorHooks = "DOTKT_WATCH_PRIOR_HOOKS";
    internal const string PriorModifiable = "DOTKT_WATCH_PRIOR_MODIFIABLE";
    internal static string Pipe(Guid id) => $"dotkt-watch-{id:N}";

    internal static async Task Send<T>(PipeStream pipe, T value, CancellationToken stop)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, typeof(T), ProtocolJson.Default);
        await pipe.WriteAsync(BitConverter.GetBytes(bytes.Length), stop);
        await pipe.WriteAsync(bytes, stop);
        await pipe.FlushAsync(stop);
    }

    internal static async Task<T> Receive<T>(PipeStream pipe, CancellationToken stop)
    {
        var length = new byte[4];
        await pipe.ReadExactlyAsync(length, stop);
        var bytes = new byte[BitConverter.ToInt32(length)];
        await pipe.ReadExactlyAsync(bytes, stop);
        return (T)(JsonSerializer.Deserialize(bytes, typeof(T), ProtocolJson.Default) ??
            throw new InvalidDataException("Missing update message."));
    }
}
