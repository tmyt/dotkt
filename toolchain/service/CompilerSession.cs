using System.Collections.Immutable;
using System.Diagnostics;

namespace DotKt.Build;

/// <summary>Serial, full-module application compilation for one SDK plan.
/// Create a new session after SDK re-evaluation. The host must keep the toolchain
/// and reference inputs fixed and retire this process if the tools change.</summary>
public sealed class CompilerSession : IAsyncDisposable
{
    readonly PlanInputs inputs;
    readonly CompilationPlan plan;
    readonly HostedBackend.Session backend;
    readonly DirectoryInfo references;
    readonly bool shareWorker;
    readonly Action<string> log;
    readonly SemaphoreSlim gate = new(1, 1);
    KotcWorker? worker;
    volatile bool closing, invalid;

    /// <param name="planPath">Output of the DotKtWriteCompilationPlan SDK target.</param>
    /// <param name="reuseCompilerPlugins">The caller has established that all selected
    /// plugins support repeated isolated requests in the same JVM.</param>
    /// <param name="log">Optional unstructured JVM/plugin output sink. It is not a diagnostics channel.</param>
    public CompilerSession(string planPath, bool reuseCompilerPlugins = false, Action<string>? log = null)
    {
        inputs = new(planPath);
        plan = inputs.Plan;
        references = Directory.CreateTempSubdirectory("dotkt-references-");
        try
        {
            backend = HostedBackend.OpenSession(inputs.PinReferences(references));
        }
        catch
        {
            references.Delete(recursive: true);
            throw;
        }
        shareWorker = plan.CompilerPlugins.Count == 0 || reuseCompilerPlugins;
        this.log = log ?? (_ => { });
    }

    /// <summary>Optional development startup hook selected by the fixed SDK plan.</summary>
    public string? DevelopmentStartupHook => plan.DevelopmentStartupHook;

    /// <summary>The initial debugger implementation needs an unoptimized net10.0 build and no plugin-managed state.</summary>
    public bool SupportsDebuggerEdits => plan.TargetFramework == "net10.0" && plan.Configuration == "Debug" &&
        plan.Backend.JitDebugging == true && plan.Module.PortablePdbPath != null && plan.CompilerPlugins.Count == 0 &&
        plan.DevelopmentStartupHook == null;

    public SourceRevision Capture(long revision) => new(this, revision, plan.Sources);

    /// <summary>Recheck fixed SDK inputs before consuming a prepared result.
    /// A false result requires a newly evaluated plan and session.</summary>
    public bool IsPlanCurrent(CancellationToken cancellation = default)
    {
        ObjectDisposedException.ThrowIf(closing, this);
        if (invalid) return false;
        if (inputs.IsCurrent(cancellation)) return true;
        invalid = true;
        return false;
    }

    public async Task<CompilationResult> CompileAsync(SourceRevision revision, CancellationToken cancellation = default)
    {
        if (revision.Owner != this) throw new ArgumentException("Revision belongs to another plan.", nameof(revision));
        ObjectDisposedException.ThrowIf(closing, this);
        await gate.WaitAsync(cancellation).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(closing, this);
            return await CompileCore(revision, cancellation).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    async Task<CompilationResult> CompileCore(SourceRevision revision, CancellationToken cancellation)
    {
        var diagnostics = ImmutableArray.CreateBuilder<CompilationDiagnostic>();
        string? owned = null;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (invalid || !inputs.IsCurrent(cancellation)) return Expire();
            if (!revision.IsCurrent()) return Result(CompilationStatus.Superseded);

            owned = Directory.CreateTempSubdirectory("dotkt-module-").FullName;
            var bir = Directory.CreateDirectory(Path.Combine(owned, "bir")).FullName;
            var origins = Path.Combine(owned, "origins.json");
            if (plan.Sources.Count != 0)
            {
                if (worker is { IsReusable: false }) await RetireWorker(cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                worker ??= new KotcWorker(StartInfo(), log);
                var reply = await worker.CompileAsync(plan.Backend.AssemblyName,
                    [.. plan.Sources, .. plan.FrontendArguments, "-d", bir, "-Xdotkt-edit-origins=" + origins],
                    cancellation).ConfigureAwait(false);
                // Retire per-request plugin workers before the final cancellation,
                // input checks and transfer of artifact ownership.
                if (!shareWorker || !worker.IsReusable)
                    await RetireWorker(cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                foreach (var d in reply.Diagnostics)
                    diagnostics.Add(new(d.Severity, d.Message, d.Id, d.Location?.Path,
                        d.Location?.Line ?? 0, d.Location?.Column ?? 0, d.Location?.EndLine ?? 0, d.Location?.EndColumn ?? 0));
                if (reply.ExitCode != 0)
                {
                    if (!inputs.IsCurrent(cancellation)) return Expire();
                    if (!revision.IsCurrent()) return Result(CompilationStatus.Superseded);
                    return Result(reply.ExitCode == 1 ? CompilationStatus.CompilationError : CompilationStatus.CompilerFailure);
                }
            }

            cancellation.ThrowIfCancellationRequested();
            string? Artifact(string? configured, string subdir) =>
                configured == null ? null : Path.Combine(owned, subdir, Path.GetFileName(configured));
            var module = plan.Module with
            {
                BirInputs = Directory.GetFiles(bir, "*.bir." + plan.BirFormat).Order(StringComparer.Ordinal).ToArray(),
                OutputDirectory = Path.Combine(owned, "out"),
                ReferenceAssemblyPath = Artifact(plan.Module.ReferenceAssemblyPath, "ref"),
                PortablePdbPath = Artifact(plan.Module.PortablePdbPath, "out"),
                CirExportDirectory = plan.Module.CirExportDirectory == null ? null : Path.Combine(owned, "cir"),
                CirOutputsManifest = Artifact(plan.Module.CirOutputsManifest, "receipts"),
            };
            var image = backend.RunWithOrigins(module, plan.Sources.Count == 0 ? null : origins, Report, cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (!inputs.IsCurrent(cancellation)) return Expire();
            if (!revision.IsCurrent()) return Result(CompilationStatus.Superseded);
            if (image == null) return Result(CompilationStatus.CompilationError);
            if (!revision.Matches(image.Documents)) return Result(CompilationStatus.Superseded);
            var artifacts = new CompilationArtifacts(owned, plan.Backend.AssemblyName, module, image with
            {
                StructuralEdits = plan.GroupedEdits ? StructuralEditPolicy.Grouped :
                    plan.CompilerPlugins.Count == 0 ? StructuralEditPolicy.NoPlugins : StructuralEditPolicy.Unsupported
            });
            owned = null;
            return Result(CompilationStatus.Success, artifacts);
        }
        catch (OperationCanceledException) { throw; }
        catch (IlEmitCompilationException ex)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!inputs.IsCurrent(cancellation)) return Expire();
            if (!revision.IsCurrent()) return Result(CompilationStatus.Superseded);
            diagnostics.Add(new("ERROR", ex.Message));
            return Result(CompilationStatus.CompilationError);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            cancellation.ThrowIfCancellationRequested();
            diagnostics.Add(new("ERROR", ex.Message));
            return Result(CompilationStatus.CompilerFailure);
        }
        finally
        {
            try
            {
                if (worker != null && (!shareWorker || invalid || !worker.IsReusable || cancellation.IsCancellationRequested))
                    await RetireWorker(cancellation).ConfigureAwait(false);
            }
            finally
            {
                if (owned != null)
                {
                    try { Directory.Delete(owned, recursive: true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        log($"Could not clean request directory '{owned}': {ex.Message}");
                    }
                }
            }
        }

        CompilationResult Result(CompilationStatus status, CompilationArtifacts? artifacts = null) =>
            new(revision.Number, status, diagnostics.ToImmutable(), artifacts);

        CompilationResult Expire()
        {
            invalid = true;
            return Result(CompilationStatus.PlanChanged);
        }

        void Report(BackendDiagnostic d) =>
            diagnostics.Add(new(d.Kind.ToString().ToUpperInvariant(), d.Message, d.Code, d.File, d.Line, d.Column));
    }

    ProcessStartInfo StartInfo()
    {
        var start = new ProcessStartInfo(plan.CompilerPath) { WorkingDirectory = plan.WorkingDirectory };
        if (OperatingSystem.IsWindows() && string.Equals(Path.GetExtension(plan.CompilerPath), ".bat",
            StringComparison.OrdinalIgnoreCase))
        {
            start.FileName = Path.Combine(Environment.SystemDirectory, "cmd.exe");
            start.Environment["DOTKT_WORKER_LAUNCHER"] = plan.CompilerPath;
            start.Arguments = "/d /s /v:off /c \"\"%DOTKT_WORKER_LAUNCHER%\" --worker\"";
        }
        else start.ArgumentList.Add("--worker");
        foreach (var (name, value) in plan.CompilerEnvironment)
            start.Environment[name] = value.Length == 0 ? null : value;
        return start;
    }

    async ValueTask RetireWorker(CancellationToken cancellation = default)
    {
        var current = worker;
        worker = null;
        if (current != null) await current.RetireAsync(cancellation).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        closing = true;
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            try { await RetireWorker().ConfigureAwait(false); }
            finally
            {
                try { backend.Dispose(); }
                finally { if (Directory.Exists(references.FullName)) references.Delete(recursive: true); }
            }
        }
        finally { gate.Release(); }
    }
}
