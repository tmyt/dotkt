using System.IO.Pipes;
using System.Reflection;
using DotKt.Watch;

// Loaded only in the process launched by the SDK watch host.
internal static class StartupHook
{
    public static void Initialize()
    {
        if (!Guid.TryParse(Environment.GetEnvironmentVariable(Protocol.SessionKey), out var session)) return;
        Environment.SetEnvironmentVariable(Protocol.SessionKey, null);
        var entry = Assembly.GetEntryAssembly() ?? throw new InvalidOperationException("No entry module.");
        var pipe = new NamedPipeServerStream(Protocol.Pipe(session), PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        _ = Serve(pipe, new UpdateTarget(entry, session));
    }

    static async Task Serve(NamedPipeServerStream pipe, UpdateTarget target)
    {
        using (pipe)
        {
            try
            {
                while (true)
                {
                    await pipe.WaitForConnectionAsync().ConfigureAwait(false);
                    try
                    {
                        while (pipe.IsConnected)
                        {
                            var request = await Protocol.Receive<Request>(pipe, default).ConfigureAwait(false);
                            var result = target.Handle(request);
                            await Protocol.Send(pipe, result, default).ConfigureAwait(false);
                        }
                    }
                    catch (IOException) { /* Reconnect to reconcile the last receipt. */ }
                    finally { pipe.Disconnect(); }
                }
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"DotKt update channel stopped: {error.Message}");
            }
        }
    }
}
