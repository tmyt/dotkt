using System.Collections.Immutable;

namespace DotKt.Build;

/// <summary>One pending, inseparable code and symbol change. The debugger must confirm both before completion.</summary>
public sealed record DebuggerUpdate(PendingUpdate Code, Guid BaseEncId, ImmutableArray<byte> PortablePdb) : EditResult;

/// <summary>A line-only breakpoint request and its latest debugger-reported binding.</summary>
public sealed record DebuggerBreakpoint(int Id, string Document, int RequestedLine, string? ResolvedDocument, int? ResolvedLine);

public sealed partial class EditSession
{
    /// <summary>Open a debugger-owned session with the exact baseline symbols.</summary>
    public EditSession(string path, EditImage origins, string portablePdbPath) : this(path, origins)
    {
        try { initial.Symbols = DebugSymbolSnapshot.Read(initial, portablePdbPath); }
        catch { Dispose(); throw; }
    }

    /// <summary>Prepare an inactive-body proposal. Only the debugger can establish inactivity and acknowledge application.</summary>
    public EditResult PrepareForDebugger(string path, EditImage origins, string portablePdbPath) =>
        PrepareCore(path, origins, portablePdbPath ?? throw new ArgumentNullException(nameof(portablePdbPath)));

    /// <summary>Check the supported NetCoreDbg MI rebinding subset against the same symbol snapshots as the pending edit.</summary>
    public void RequireNetCoreDbgBreakpointContinuity(DebuggerUpdate proposal, IReadOnlyCollection<DebuggerBreakpoint> breakpoints)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (pending is not { } item || !ReferenceEquals(proposal.Code, item.Update) || committed.Symbols == null)
            throw new InvalidOperationException("The debugger proposal is not pending.");
        DebuggerSymbols.RequireBreakpointContinuity(committed, item.Source, proposal.Code.Methods.Single(), breakpoints);
    }
}
