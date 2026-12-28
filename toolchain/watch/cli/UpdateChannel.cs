using System.IO.Pipes;

namespace DotKt.Watch;

// The host serializes operations. A broken stream is never reused, and Apply
// is never retried. A query on the new connection runs after the old request.
internal sealed class UpdateChannel(Guid session) : IDisposable
{
    NamedPipeClientStream? pipe;

    internal async Task<Receipt> Exchange(Request request, CancellationToken stop)
    {
        try
        {
            return await Send(request, stop).ConfigureAwait(false);
        }
        catch (IOException) when (request.Command != Command.Query && !stop.IsCancellationRequested)
        {
            var status = await Send(new Request(Command.Query, request.Update), stop).ConfigureAwait(false);
            if (status.Current == request.Update && status.Status == Status.Applied) return status;
            return status with { Status = Status.Unknown, Diagnostic = "The runtime could not confirm this update." };
        }
    }

    async Task<Receipt> Send(Request request, CancellationToken stop)
    {
        try
        {
            if (pipe == null)
            {
                pipe = new NamedPipeClientStream(".", Protocol.Pipe(session), PipeDirection.InOut,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.ConnectAsync(stop).ConfigureAwait(false);
            }
            await Protocol.Send(pipe, request, stop).ConfigureAwait(false);
            var receipt = await Protocol.Receive<Receipt>(pipe, stop).ConfigureAwait(false);
            if (receipt.Current.Session != session || receipt.Current.Module != request.Update.Module)
                throw new InvalidDataException("The runtime receipt belongs to a different module.");
            return receipt;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void Dispose()
    {
        pipe?.Dispose();
        pipe = null;
    }
}
