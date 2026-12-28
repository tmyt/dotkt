using System.Collections.Immutable;

namespace DotKt.Build;

public enum CompilationStatus { Success, CompilationError, Superseded, PlanChanged, CompilerFailure }

public sealed record CompilationDiagnostic(string Severity, string Message, string? Code = null,
    string? File = null, int Line = 0, int Column = 0, int EndLine = 0, int EndColumn = 0);

/// <summary>Caller owns successful outputs until disposal. Failed requests have no outputs.
/// Cancellation throws OperationCanceledException, independently of compilation diagnostics.</summary>
public sealed record CompilationResult(long Revision, CompilationStatus Status,
    ImmutableArray<CompilationDiagnostic> Diagnostics, CompilationArtifacts? Artifacts);

/// <summary>Private request directory, never shared with another revision or with SDK build outputs.</summary>
public sealed class CompilationArtifacts : IDisposable
{
    readonly string directory;
    public string AssemblyPath { get; }
    public string? ReferencePath { get; }
    public string? PdbPath { get; }
    public string? CirDirectory { get; }
    public EditImage Image { get; }
    bool disposed;

    internal CompilationArtifacts(string directory, string name, BackendModuleRequest module, EditImage image)
    {
        this.directory = directory;
        AssemblyPath = Path.Combine(module.OutputDirectory, name + ".dll");
        ReferencePath = module.ReferenceAssemblyPath;
        PdbPath = module.PortablePdbPath;
        CirDirectory = module.CirExportDirectory;
        Image = image;
    }

    public void Dispose()
    {
        if (disposed) return;
        Directory.Delete(directory, recursive: true);
        disposed = true;
    }
}
