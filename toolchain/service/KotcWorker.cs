using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;

namespace DotKt.Build;

internal sealed record KotcReply(int ExitCode, IReadOnlyList<KotcDiagnostic> Diagnostics);

internal sealed record KotcDiagnostic(string Severity, string Message, string? Id, KotcLocation? Location);

internal sealed record KotcLocation(string Path, int Line, int Column, int EndLine, int EndColumn);

// Owns one child and its private binary control streams (docs/kotc-worker.md).
// The caller serializes requests and cancels/awaits any active request before disposal.
internal sealed class KotcWorker : IAsyncDisposable
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private const int ResponseHeaderSize = sizeof(long) + sizeof(int) + sizeof(int);
    private const int DiagnosticMinimumSize = 4 * sizeof(int);
    private const int LogFragmentSize = 4096;

    private readonly Process _process;
    private readonly Stream _input;
    private readonly Stream _output;
    private readonly StreamReader _error;
    private readonly Task _stderr;
    private Task? _shutdown;
    private long _requestId;
    private int _requestActive;
    private bool _retired;

    internal KotcWorker(ProcessStartInfo startInfo, Action<string> log)
    {
        startInfo.UseShellExecute = false;
        startInfo.RedirectStandardInput = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        // Process creates a StreamWriter for stdin even when using its raw stream.
        startInfo.StandardInputEncoding = Utf8;
        _process = Process.Start(startInfo) ?? throw new InvalidOperationException("Could not start the kotc worker.");
        _input = _process.StandardInput.BaseStream;
        _output = _process.StandardOutput.BaseStream;
        _error = _process.StandardError;
        _stderr = DrainStderrAsync(_error, log);
    }

    internal bool IsReusable => !_retired && !_process.HasExited;

    internal async Task<KotcReply> CompileAsync(string declarationModule, IReadOnlyList<string> arguments,
        CancellationToken cancellation)
    {
        if (Interlocked.Exchange(ref _requestActive, 1) != 0)
            throw new InvalidOperationException("The kotc worker already has a request in flight.");

        try
        {
            if (!IsReusable)
                throw new InvalidOperationException("The kotc worker cannot accept another request.");

            Task<KotcReply>? exchange = null;
            try
            {
                cancellation.ThrowIfCancellationRequested();
                exchange = ExchangeAsync(++_requestId, declarationModule, arguments);
                // A redirected pipe read/write need not be interruptible on every platform.
                // Stop the process first on cancellation, then await the pipe operation.
                var reply = await exchange.WaitAsync(cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                if (reply.ExitCode is not (0 or 1))
                    await StopAsync(terminate: true).ConfigureAwait(false);
                return reply;
            }
            catch
            {
                await StopAsync(terminate: true, exchange).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                throw;
            }
        }
        finally
        {
            Volatile.Write(ref _requestActive, 0);
        }
    }

    private async Task<KotcReply> ExchangeAsync(long id, string declarationModule, IReadOnlyList<string> arguments)
    {
        using var request = new MemoryStream();
        request.Position = sizeof(int); // Reserve the frame length.
        WriteInt64(request, id);
        request.WriteByte(0); // BIR mode.
        WriteString(request, declarationModule);
        WriteString(request, null); // No stdlib declaration rows in BIR mode.
        WriteInt32(request, arguments.Count);
        foreach (var argument in arguments)
            WriteString(request, argument);
        var length = checked((int)request.Length);
        request.Position = 0;
        WriteInt32(request, length - sizeof(int));
        await _input.WriteAsync(request.GetBuffer().AsMemory(0, length)).ConfigureAwait(false);
        await _input.FlushAsync().ConfigureAwait(false);

        var header = new byte[sizeof(int) + ResponseHeaderSize];
        await _output.ReadExactlyAsync(header.AsMemory(0, sizeof(int))).ConfigureAwait(false);
        var size = BinaryPrimitives.ReadInt32BigEndian(header);
        if (size < ResponseHeaderSize)
            throw new InvalidDataException($"Invalid kotc worker response length: {size}.");
        await _output.ReadExactlyAsync(header.AsMemory(sizeof(int))).ConfigureAwait(false);
        var actualId = BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(sizeof(int)));
        if (actualId != id)
            throw new InvalidDataException($"Unexpected kotc worker response ID {actualId}; expected {id}.");
        var status = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(sizeof(int) + sizeof(long)));
        var count = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(2 * sizeof(int) + sizeof(long)));
        var bodySize = size - ResponseHeaderSize;
        if (count < 0 || count > bodySize / DiagnosticMinimumSize || (count == 0 && bodySize != 0))
            throw new InvalidDataException($"Invalid kotc worker diagnostic count: {count} for {bodySize} bytes.");

        var body = new byte[bodySize];
        await _output.ReadExactlyAsync(body).ConfigureAwait(false);
        var frame = new ResponseBody(body);
        var diagnostics = new KotcDiagnostic[count];
        for (var i = 0; i < count; i++)
        {
            var severity = frame.ReadRequiredString();
            var message = frame.ReadRequiredString();
            var code = frame.ReadString();
            var path = frame.ReadString();
            var location = path is null ? null : new KotcLocation(path, frame.ReadInt32(), frame.ReadInt32(),
                frame.ReadInt32(), frame.ReadInt32());
            diagnostics[i] = new KotcDiagnostic(severity, message, code, location);
        }
        if (!frame.IsEmpty)
            throw new InvalidDataException("Unexpected data after the kotc worker diagnostics.");
        return new KotcReply(status, diagnostics);
    }

    public ValueTask DisposeAsync() => RetireAsync(default);

    internal ValueTask RetireAsync(CancellationToken cancellation) =>
        new(StopAsync(terminate: false, cancellation: cancellation));

    private Task StopAsync(bool terminate, Task? exchange = null, CancellationToken cancellation = default)
    {
        _retired = true;
        return _shutdown ??= StopCoreAsync(terminate, exchange, cancellation);
    }

    private void Terminate()
    {
        try { _process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (_process.HasExited) { }
        catch (System.ComponentModel.Win32Exception) when (_process.HasExited) { }
    }

    private async Task StopCoreAsync(bool terminate, Task? exchange, CancellationToken cancellation)
    {
        try
        {
            if (terminate) Terminate();

            // Only one read of the control stream may be active at a time. Closing stdin
            // following a normal reply is the worker's graceful shutdown signal.
            if (exchange is not null)
            {
                try { await exchange.ConfigureAwait(false); }
                catch (Exception) { /* The request path reports the transport error or cancellation. */ }
            }
            _input.Dispose();
            var drained = Task.WhenAll(_process.WaitForExitAsync(), _output.CopyToAsync(Stream.Null), _stderr);
            if (!terminate)
            {
                // A plugin may leave a non-daemon thread alive after EOF. The
                // grace period applies to retirement, never compilation.
                try { await drained.WaitAsync(TimeSpan.FromSeconds(5), cancellation).ConfigureAwait(false); }
                catch (Exception e) when (e is TimeoutException || e is OperationCanceledException && cancellation.IsCancellationRequested)
                {
                    Terminate();
                }
            }
            await drained.ConfigureAwait(false);
        }
        finally
        {
            _input.Dispose();
            _output.Dispose();
            _error.Dispose();
            _process.Dispose();
        }
    }

    private static async Task DrainStderrAsync(StreamReader error, Action<string> log)
    {
        // Preserve ordinary lines, but don't accumulate arbitrarily large unterminated log records.
        var buffer = new char[LogFragmentSize];
        var line = new StringBuilder(LogFragmentSize);
        int read;
        while ((read = await error.ReadAsync(buffer.AsMemory()).ConfigureAwait(false)) != 0)
        {
            for (var i = 0; i < read; i++)
            {
                var ch = buffer[i];
                if (ch == '\n')
                {
                    if (line.Length != 0 && line[^1] == '\r')
                        line.Length--;
                    Emit();
                }
                else
                {
                    if (line.Length == LogFragmentSize)
                        Emit();
                    line.Append(ch);
                }
            }
        }
        if (line.Length != 0)
            Emit();

        void Emit()
        {
            try { log(line.ToString()); }
            catch (Exception) { /* A log sink must not stop draining the child pipe. */ }
            line.Clear();
        }
    }

    private static void WriteInt32(Stream stream, int value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(int)];
        BinaryPrimitives.WriteInt32BigEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteInt64(Stream stream, long value)
    {
        Span<byte> bytes = stackalloc byte[sizeof(long)];
        BinaryPrimitives.WriteInt64BigEndian(bytes, value);
        stream.Write(bytes);
    }

    private static void WriteString(Stream stream, string? value)
    {
        if (value is null)
        {
            WriteInt32(stream, -1);
            return;
        }
        var bytes = Utf8.GetBytes(value);
        WriteInt32(stream, bytes.Length);
        stream.Write(bytes);
    }

    private ref struct ResponseBody(ReadOnlySpan<byte> remaining)
    {
        private ReadOnlySpan<byte> _remaining = remaining;

        internal bool IsEmpty => _remaining.IsEmpty;

        internal int ReadInt32() => BinaryPrimitives.ReadInt32BigEndian(Take(sizeof(int)));

        internal string ReadRequiredString() => ReadString()
            ?? throw new InvalidDataException("Missing required string in kotc worker response.");

        internal string? ReadString()
        {
            var size = ReadInt32();
            return size == -1 ? null : Utf8.GetString(Take(size));
        }

        private ReadOnlySpan<byte> Take(int size)
        {
            if (size < 0 || size > _remaining.Length)
                throw new InvalidDataException("Truncated or invalid kotc worker diagnostic.");
            var result = _remaining[..size];
            _remaining = _remaining[size..];
            return result;
        }
    }
}
