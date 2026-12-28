using System.IO.Pipes;
using System.Text.Json;

namespace DotKt.Watch;

internal enum Command { Query, Apply, Notify }
internal enum Status { Ready, Applied, Rejected, Unknown, Unsupported }
internal enum Notification { None, NoHandlers, Delivered, Failed }
internal readonly record struct Generation(Guid Session, Guid Module, int Number, Guid EncId);
internal sealed record Request(Command Command, Generation Update, byte[]? Metadata = null, byte[]? IL = null,
    int[]? ChangedTypes = null);
internal sealed record Receipt(Generation Current, Status Status, Notification Notification = Notification.None,
    string? Diagnostic = null);

internal static class Protocol
{
    internal const string SessionKey = "DOTKT_WATCH_SESSION";
    internal static string Pipe(Guid id) => $"dotkt-watch-{id:N}";

    internal static async Task Send<T>(PipeStream pipe, T value, CancellationToken stop)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value);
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
        return JsonSerializer.Deserialize<T>(bytes) ?? throw new InvalidDataException("Missing update message.");
    }
}
