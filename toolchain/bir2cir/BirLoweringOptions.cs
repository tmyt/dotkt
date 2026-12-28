#nullable enable

public sealed record BirLoweringOptions
{
    public required IReadOnlyList<string> CompileReferences { get; init; }
    /// <summary>Simple name of the emitted assembly, for checking CLR friend grants.
    /// Use a separate lowering session for each distinct output name.</summary>
    public string? AssemblyName { get; init; }
    public BirTargetRuntime? TargetRuntime { get; init; }
    public bool Release { get; init; }
    public bool ReflectionRestricted { get; init; }
    public Action<BirLoweringDiagnostic>? Diagnostic { get; init; }

    /// <summary>Maximum parallel input decoders, capped by the available processor count.
    /// Null uses at most four; one decodes serially. Explicit values must be positive.</summary>
    public int? MaxDegreeOfParallelism { get; init; }
}

public enum BirLoweringDiagnosticKind { Information, Warning, Trace }

public readonly record struct BirLoweringDiagnostic(BirLoweringDiagnosticKind Kind, string Message, string? Code = null);

/// <summary>A lowering failure with a stable diagnostic code and optional source location.</summary>
public class BirLoweringException : Exception
{
    internal BirLoweringException(string code, string? file, int line, int column, string message) : base(message)
        => (Code, File, Line, Column) = (code, file, line, column);

    public string Code { get; }
    public string? File { get; }
    public int Line { get; }
    public int Column { get; }
}
