using System.Collections.Immutable;

namespace DotKt.Build;

/// <summary>One pending, inseparable code and symbol change. The debugger must confirm both before completion.</summary>
public sealed record DebuggerUpdate(PendingUpdate Code, Guid BaseEncId, ImmutableArray<byte> PortablePdb) : EditResult;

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
}
