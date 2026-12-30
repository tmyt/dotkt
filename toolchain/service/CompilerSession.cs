using System.Collections.Immutable;
using System.Diagnostics;

namespace DotKt.Build;

public sealed record CompilerSessionOptions
{
    /// <summary>The host attests that the SDK plan and selected source files cover all compilation inputs,
    /// including custom preparation, and that it will re-evaluate project and source membership changes.
    /// A plan with opaque inputs cannot reuse outputs even when enabled here.</summary>
    public bool ReuseIdenticalOutputs { get; init; }

    /// <summary>Observe invalidation alongside full builds, without authorizing partial reuse.</summary>
    public bool TraceInvalidation { get; init; }
}

/// <summary>Serial application compilation for one SDK plan. SDK-described
/// compiler arguments allow a healthy JVM to be reused by default, including
/// for declared plugins. Opaque arguments always require a fresh JVM.
/// Create a new session after SDK re-evaluation. The host must keep the toolchain
/// and reference inputs fixed and retire this process if the tools change.</summary>
public sealed partial class CompilerSession : IAsyncDisposable
{
    readonly PlanInputs inputs;
    readonly CompilationPlan plan;
    HostedBackend.Session? backend;
    Task preparation = Task.CompletedTask;
    CancellationTokenSource? stopPreparation;
    readonly DirectoryInfo references;
    readonly bool shareWorker;
    readonly bool reuseOutputs, traceInvalidation;
    readonly Action<string> log;
    readonly SemaphoreSlim gate = new(1, 1);
    KotcWorker? worker;
    RetainedCompilation? retained;
    SourceRevision? lastTracedRevision;
    ImmutableArray<InlineBodyDependency> lastTracedInlineUses = [];
    volatile bool closing, invalid;

    /// <param name="planPath">Output of the DotKtWriteCompilationPlan SDK target.</param>
    /// <param name="reuseCompilerPlugins">Pass false to isolate each request with declared plugins in a fresh JVM.</param>
    /// <param name="log">Optional unstructured JVM/plugin output sink. It is not a diagnostics channel.</param>
    public CompilerSession(string planPath, bool reuseCompilerPlugins = true, Action<string>? log = null)
        : this(new PlanInputs(planPath), new CompilerSessionOptions(), reuseCompilerPlugins, log) { }

    /// <summary>Open an SDK plan with explicitly enabled output reuse or invalidation observation.</summary>
    /// <param name="planPath">Output of the DotKtWriteCompilationPlan SDK target.</param>
    /// <param name="options">Controls compilation output reuse and invalidation observation.</param>
    /// <param name="reuseCompilerPlugins">Pass false to isolate each request with declared plugins in a fresh JVM.</param>
    /// <param name="log">Optional unstructured JVM/plugin output sink. It is not a diagnostics channel.</param>
    public CompilerSession(string planPath, CompilerSessionOptions options,
        bool reuseCompilerPlugins = true, Action<string>? log = null)
        : this(new PlanInputs(planPath), options, reuseCompilerPlugins, log) { }

    internal CompilerSession(PlanInputs inputs, bool reuseCompilerPlugins = true, Action<string>? log = null)
        : this(inputs, new CompilerSessionOptions(), reuseCompilerPlugins, log) { }

    CompilerSession(PlanInputs inputs, CompilerSessionOptions options, bool reuseCompilerPlugins, Action<string>? log)
    {
        ArgumentNullException.ThrowIfNull(options);
        this.inputs = inputs;
        plan = inputs.Plan;
        references = Directory.CreateTempSubdirectory("dotkt-references-");
        try
        {
            if (plan.InitialAssembly == null) OpenBackend(default);
        }
        catch
        {
            references.Delete(recursive: true);
            throw;
        }
        shareWorker = plan.HasSdkCompilerArguments &&
            (plan.CompilerPlugins.Count == 0 || (reuseCompilerPlugins && !plan.IsolateCompilerPlugins));
        reuseOutputs = options.ReuseIdenticalOutputs && plan.SupportsIdenticalOutputReuse && plan.CompilerPlugins.Count == 0;
        traceInvalidation = options.TraceInvalidation;
        this.log = log ?? (_ => { });
    }

    HostedBackend.Session OpenBackend(CancellationToken cancellation) =>
        backend ??= HostedBackend.OpenSession(inputs.PinReferences(references, cancellation));

    /// <summary>After launching a restored generation, begin preparing the plan's fixed
    /// references. Does not compile sources or run plugins. Disposal drains this work.</summary>
    public void StartPreparingReferences(CancellationToken lifetime = default)
    {
        ObjectDisposedException.ThrowIf(closing, this);
        if (!gate.Wait(0)) return; // A real request already owns initialization.
        try
        {
            ObjectDisposedException.ThrowIf(closing, this);
            if (stopPreparation != null || backend != null || invalid || lifetime.IsCancellationRequested) return;
            stopPreparation = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            var token = stopPreparation.Token;
            preparation = Task.Run(() => Prepare(token));
        }
        finally { gate.Release(); }

        void Prepare(CancellationToken token)
        {
            try
            {
                if (!closing && IsPlanCurrent(token)) OpenBackend(token).PrepareReferences(token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The request path still owns diagnostics. A failed pin or snapshot
                // publishes no partial result; retry on demand under the same checks.
                if (closing) return;
                try { log($"Reference preparation deferred: {ex.Message}"); }
                catch (Exception) { /* A log sink cannot poison subsequent requests. */ }
            }
        }
    }

    /// <summary>Optional development startup hook selected by the fixed SDK plan.</summary>
    public string? DevelopmentStartupHook => plan.Adapter?.StartupHook;

    public string? DebuggerEditUnsupportedReason => plan.DebuggerEditUnsupportedReason;
    public bool SupportsDebuggerEdits => DebuggerEditUnsupportedReason == null;

    /// <summary>Save triggers selected by the SDK, not the module's complete source set.</summary>
    public IReadOnlyList<string> WatchSources => plan.WatchSources;

    public SourceRevision Capture(long revision, bool includeSourceChecksums = false) =>
        new(this, revision, plan.Sources, reuseOutputs || traceInvalidation || includeSourceChecksums);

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
        var inlineUses = traceInvalidation ? ImmutableArray.CreateBuilder<InlineBodyDependency>() : null;
        string? owned = null;
        string? privateCopy = null;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (invalid || !inputs.IsCurrent(cancellation)) return Expire();
            if (!revision.IsCurrent()) return Supersede();

            if (retained is { } ready && revision.SameFileInputs(ready.Revision))
            {
                owned = Directory.CreateTempSubdirectory("dotkt-module-").FullName;
                var destination = ModuleAt(owned, []);
                try
                {
                    RetainedCompilation.Copy(ready.Directory, owned, ready.Outputs, cancellation);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A disappearing private snapshot does not make a full compile impossible.
                    Clean(owned);
                    owned = null;
                }
                if (owned != null)
                {
                    if (CheckPublication() is { } rejected) return rejected;
                    var artifacts = new CompilationArtifacts(owned, plan.Backend.AssemblyName, destination, ready.Image, revision);
                    owned = null;
                    return new(revision.Number, CompilationStatus.Success, ready.Diagnostics, artifacts)
                    {
                        ReusedIdenticalInputs = true,
                        Invalidation = traceInvalidation
                            ? new([], [], [], "Complete plan and source inputs matched the retained success.") : null,
                    };
                }
            }
            // An attempted edit cannot later hit an earlier generation, even if
            // the user reverts after an unsuccessful or superseded compile.
            DropRetained();

            owned = Directory.CreateTempSubdirectory("dotkt-module-").FullName;
            var bir = Directory.CreateDirectory(Path.Combine(owned, "bir")).FullName;
            var origins = Path.Combine(owned, "origins.json");
            if (plan.Sources.Count != 0)
            {
                if (worker is { IsReusable: false }) await RetireWorker(cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                worker ??= new KotcWorker(StartInfo(), log);
                var reply = await worker.CompileAsync(plan.Backend.AssemblyName,
                    [.. plan.Sources, .. plan.FrontendArguments, .. plan.Adapter?.CompilerArguments() ?? [],
                     "-d", bir, "-Xdotkt-edit-origins=" + origins],
                    cancellation).ConfigureAwait(false);
                // Retire isolated or unhealthy workers before the final cancellation,
                // input checks and transfer of artifact ownership.
                if (!shareWorker || !worker.IsReusable)
                    await RetireWorker(cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                foreach (var d in reply.Diagnostics)
                    diagnostics.Add(new(d.Severity, d.Message, d.Id, d.Location?.Path,
                        d.Location?.Line ?? 0, d.Location?.Column ?? 0, d.Location?.EndLine ?? 0, d.Location?.EndColumn ?? 0));
                if (reply.ExitCode != 0)
                {
                    if (CheckPublication() is { } rejected) return rejected;
                    return Result(reply.ExitCode == 1 ? CompilationStatus.CompilationError : CompilationStatus.CompilerFailure);
                }
            }

            cancellation.ThrowIfCancellationRequested();
            var module = ModuleAt(owned,
                Directory.GetFiles(bir, "*.bir." + plan.BirFormat).Order(StringComparer.Ordinal).ToArray());
            // The frontend can run during preparation. Join only at the first backend use;
            // a single edit's cancellation must not abandon the session's shared snapshot.
            await preparation.WaitAsync(cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            if (invalid) return Expire();
            HostedBackend.Session current;
            try { current = OpenBackend(cancellation); }
            catch (IOException) when (!inputs.IsCurrent(cancellation)) { return Expire(); }
            var image = current.RunWithOrigins(module, plan.Sources.Count == 0 ? null : origins, Report, cancellation,
                inlineUses == null ? null : inlineUses.Add);
            if (image == null)
            {
                if (CheckPublication() is { } rejected) return rejected;
                return Result(CompilationStatus.CompilationError);
            }
            image = WithPolicy(image);
            if (!revision.Matches(image.Documents))
                return CheckPublication() ?? Supersede();
            RetainedCompilation? candidate = null;
            if (reuseOutputs)
            {
                try
                {
                    privateCopy = Directory.CreateTempSubdirectory("dotkt-success-").FullName;
                    var outputs = RetainedCompilation.Inventory(owned, plan.Backend.AssemblyName, module);
                    RetainedCompilation.Copy(owned, privateCopy, outputs, cancellation);
                    candidate = new(privateCopy, revision, image, diagnostics.ToImmutable(), outputs);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Retention is optional. Still publish a validated fresh compilation.
                }
            }
            var fresh = new CompilationArtifacts(owned, plan.Backend.AssemblyName, module, image, revision);
            var acceptedInlineUses = inlineUses?.Distinct().ToImmutableArray() ?? [];
            var result = Result(CompilationStatus.Success, fresh, acceptedInlineUses);
            if (CheckPublication() is { } publicationRejected) return publicationRejected;
            if (traceInvalidation)
            {
                lastTracedRevision = revision;
                lastTracedInlineUses = acceptedInlineUses;
            }
            retained = candidate;
            if (candidate != null) privateCopy = null;
            owned = null;
            return result;
        }
        catch (OperationCanceledException) { throw; }
        catch (IlEmitCompilationException ex)
        {
            if (CheckPublication() is { } rejected) return rejected;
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
                if (owned != null) Clean(owned);
                if (privateCopy != null) Clean(privateCopy);
            }
        }

        CompilationResult Result(CompilationStatus status, CompilationArtifacts? artifacts = null,
            ImmutableArray<InlineBodyDependency> current = default)
        {
            if (inlineUses == null) return new(revision.Number, status, diagnostics.ToImmutable(), artifacts);
            var changed = revision.ChangedFiles(lastTracedRevision);
            var observed = InlineDependents(changed, lastTracedInlineUses.Concat(current.IsDefault ? [] : current));
            var reason = status switch
            {
                CompilationStatus.PlanChanged => "Fixed plan inputs are no longer current.",
                CompilationStatus.Superseded => "The captured source revision is no longer current.",
                _ when !plan.HasSdkCompilerArguments => "Compiler arguments may introduce unknown dependencies.",
                _ when plan.CompilerPlugins.Count != 0 => "Compiler plugin dependencies are unknown.",
                _ => "Lookup, default-expression and module-synthesis dependencies are incomplete.",
            };
            return new(revision.Number, status, diagnostics.ToImmutable(), artifacts)
            {
                Invalidation = new(changed, [.. plan.Sources], observed, reason),
            };
        }

        CompilationResult? CheckPublication()
        {
            cancellation.ThrowIfCancellationRequested();
            if (invalid || !inputs.IsCurrent(cancellation)) return Expire();
            var sameRevision = revision.IsCurrent();
            cancellation.ThrowIfCancellationRequested();
            if (invalid) return Expire();
            return sameRevision ? null : Supersede();
        }

        CompilationResult Supersede()
        {
            DropRetained();
            return Result(CompilationStatus.Superseded);
        }

        CompilationResult Expire()
        {
            invalid = true;
            DropRetained();
            return Result(CompilationStatus.PlanChanged);
        }

        void Report(BackendDiagnostic d) =>
            diagnostics.Add(new(d.Kind.ToString().ToUpperInvariant(), d.Message, d.Code, d.File, d.Line, d.Column));
    }

    BackendModuleRequest ModuleAt(string owned, IReadOnlyList<string> bir)
    {
        string? Artifact(string? configured, string subdir) =>
            configured == null ? null : Path.Combine(owned, subdir, Path.GetFileName(configured));
        return plan.Module with
        {
            BirInputs = bir,
            OutputDirectory = Path.Combine(owned, "out"),
            ReferenceAssemblyPath = Artifact(plan.Module.ReferenceAssemblyPath, "ref"),
            PortablePdbPath = Artifact(plan.Module.PortablePdbPath, "out"),
            CirExportDirectory = plan.Module.CirExportDirectory == null ? null : Path.Combine(owned, "cir"),
            CirOutputsManifest = Artifact(plan.Module.CirOutputsManifest, "receipts"),
        };
    }

    static ImmutableArray<string> InlineDependents(ImmutableArray<string> changed, IEnumerable<InlineBodyDependency> uses)
    {
        var consumers = uses.ToLookup(use => use.ProducerDocument, use => use.ConsumerDocument, StringComparer.Ordinal);
        var visited = changed.ToHashSet(StringComparer.Ordinal);
        var pending = new Queue<string>(changed);
        while (pending.TryDequeue(out var producer))
            foreach (var consumer in consumers[producer])
                if (visited.Add(consumer)) pending.Enqueue(consumer);
        visited.ExceptWith(changed);
        return [.. visited.Order(StringComparer.Ordinal)];
    }

    void DropRetained()
    {
        var previous = retained;
        retained = null;
        if (previous != null) Clean(previous.Directory);
    }

    void Clean(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"Could not clean request directory '{path}': {ex.Message}");
        }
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

    async Task StopPreparation()
    {
        if (stopPreparation == null) return;
        using var stop = stopPreparation;
        stopPreparation = null;
        stop.Cancel();
        await preparation.ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        closing = true;
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            try { await StopPreparation().ConfigureAwait(false); }
            finally { await RetireWorker().ConfigureAwait(false); }
        }
        finally
        {
            try { DropRetained(); }
            finally
            {
                try { backend?.Dispose(); }
                finally
                {
                    try { if (Directory.Exists(references.FullName)) references.Delete(recursive: true); }
                    finally { gate.Release(); }
                }
            }
        }
    }
}
