using System.Collections.Immutable;

namespace DotKt.Build;

/// <summary>One pending, inseparable code and symbol change. The debugger must confirm both before completion.</summary>
public sealed record DebuggerUpdate(PendingUpdate Code, Guid BaseEncId, ImmutableArray<byte> PortablePdb,
    ImmutableArray<DebuggerDocumentLines> LineUpdates, ImmutableArray<int> RequiresInactive) : EditResult;

/// <summary>Source coordinates in the previously acknowledged and proposed generations (both one-based).</summary>
public readonly record struct DebuggerSourceLine(int OldLine, int NewLine);
public sealed record DebuggerDocumentLines(string Document, ImmutableArray<DebuggerSourceLine> Lines);

/// <summary>A line-only breakpoint request and its latest debugger-reported binding.</summary>
public sealed record DebuggerBreakpoint(int Id, string Document, int RequestedLine, string? ResolvedDocument, int? ResolvedLine);
public sealed record DebuggerBreakpointUpdate(int Id, string Document, int Line);

public sealed partial class EditSession
{
    /// <summary>Open a debugger-owned session with the exact baseline symbols.</summary>
    public EditSession(string path, EditImage origins, string portablePdbPath) : this(path, origins)
    {
        try { initial.Symbols = DebugSymbolSnapshot.Read(initial, portablePdbPath); }
        catch { Dispose(); throw; }
    }

    /// <summary>Prepare code and symbol changes. Only the debugger can establish inactivity and acknowledge application.</summary>
    public EditResult PrepareForDebugger(string path, EditImage origins, string portablePdbPath) =>
        PrepareCore(path, origins, portablePdbPath ?? throw new ArgumentNullException(nameof(portablePdbPath)));

    /// <summary>Require provable continuity for the host's observed line bindings before any code is sent.</summary>
    public ImmutableArray<DebuggerBreakpointUpdate> PlanBreakpointUpdates(DebuggerUpdate proposal,
        IReadOnlyCollection<DebuggerBreakpoint> breakpoints)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (pending is not { Symbols: { } symbols } item || !ReferenceEquals(proposal.Code, item.Update) || committed.Symbols == null)
            throw new InvalidOperationException("The debugger proposal is not pending.");
        return DebuggerBreakpointPlan.Build(committed.Symbols, item.Source.Symbols!, symbols, breakpoints);
    }
}
