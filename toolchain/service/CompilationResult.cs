using System.Collections.Immutable;

namespace DotKt.Build;

public enum CompilationStatus { Success, CompilationError, Superseded, PlanChanged, CompilerFailure }

public sealed record CompilationDiagnostic(string Severity, string Message, string? Code = null,
    string? File = null, int Line = 0, int Column = 0, int EndLine = 0, int EndColumn = 0);

/// <summary>Caller owns successful outputs until disposal. Failed requests have no outputs.
/// Cancellation throws OperationCanceledException, independently of compilation diagnostics.</summary>
public sealed record CompilationResult(long Revision, CompilationStatus Status,
    ImmutableArray<CompilationDiagnostic> Diagnostics, CompilationArtifacts? Artifacts)
{
    /// <summary>No compiler ran; the same complete, validated inputs produced a new output lease.</summary>
    public bool ReusedIdenticalInputs { get; init; }

    /// <summary>Optional shadow observation; never a proof that omitted source files are valid.</summary>
    public CompilationInvalidationTrace? Invalidation { get; init; }
}

/// <param name="ChangedSources">Byte or resolved-link changes since the previous validated success.</param>
/// <param name="DirtySources">Sources conservatively invalidated for this request.</param>
/// <param name="ObservedInlineDependents">Source files reached by witnessed local inline body uses
/// with exact authored function or constructor origins. This subset omits unresolved consumers,
/// field/closure/suspend-lambda bodies, lookup sets, defaults and module-wide synthesis.</param>
/// <param name="Reason">Why the module was invalidated or an identical result could be leased.</param>
public sealed record CompilationInvalidationTrace(ImmutableArray<string> ChangedSources,
    ImmutableArray<string> DirtySources, ImmutableArray<string> ObservedInlineDependents, string Reason);

/// <summary>Private request directory, never shared with another revision or with SDK build outputs.</summary>
public sealed class CompilationArtifacts : IDisposable
{
    readonly string directory;
    public string AssemblyPath { get; }
    public string? ReferencePath { get; }
    public string? PdbPath { get; }
    public string? CirDirectory { get; }
    public EditImage Image { get; }
    public ImmutableDictionary<string, string> SourceChecksums { get; }
    bool disposed;

    internal CompilationArtifacts(string directory, string name, BackendModuleRequest module, EditImage image, SourceRevision revision)
    {
        this.directory = directory;
        AssemblyPath = Path.Combine(module.OutputDirectory, name + ".dll");
        ReferencePath = module.ReferenceAssemblyPath;
        PdbPath = module.PortablePdbPath;
        CirDirectory = module.CirExportDirectory;
        Image = image;
        SourceChecksums = revision.CaptureChecksums();
    }

    public void Dispose()
    {
        if (disposed) return;
        Directory.Delete(directory, recursive: true);
        disposed = true;
    }
}
