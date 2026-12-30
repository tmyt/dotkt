using DotKt.Cir;
using DotKt.Toolchain;

namespace DotKt.Build;

/// <summary>A witnessed local inline-body dependency between two authored documents.</summary>
public sealed record InlineBodyDependency(string ProducerDocument, string ConsumerDocument);

public static class HostedBackend
{
    public static void Run(BackendRequest request, Action<BackendDiagnostic> report, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        using var session = OpenSession(request.Plan);
        if (string.IsNullOrEmpty(request.EditOriginsPath))
            session.Run(request.Module, report, cancellation);
        else
            session.RunWithOrigins(request.Module, request.Module.BirInputs.Count == 0 ? null : request.EditOriginsPath,
                report, cancellation);
    }

    /// <summary>Open the application backend for one fixed compilation plan.</summary>
    /// <remarks>The ordered reference lists are copied. Supply absolute paths and keep their contents,
    /// including sidecars, and all other plan inputs unchanged until disposal. Reopen when the plan
    /// changes. The first nonempty request initializes the lowering snapshot unless
    /// the compiler service has already prepared it.</remarks>
    public static Session OpenSession(BackendPlan plan) => new(plan);

    public sealed class Session : IDisposable
    {
        readonly BackendPlan plan;
        readonly object gate = new();
        Bir2Cir.Session? lowering;
        List<BirLoweringDiagnostic>? referenceDiagnostics;
        volatile bool closed;

        internal Session(BackendPlan plan)
        {
            this.plan = plan with
            {
                CompileReferences = plan.CompileReferences.ToArray(),
                RuntimeReferences = plan.RuntimeReferences.ToArray(),
            };
        }

        /// <summary>Lower and emit a single module, reporting diagnostics synchronously to this caller.</summary>
        /// <remarks>Concurrent and reentrant calls on this session are rejected. A lowering error is
        /// reported as an error diagnostic and does not emit. Cancellation is checked between phases;
        /// output paths should be staged by a caller that needs all-or-nothing publication.</remarks>
        public void Run(BackendModuleRequest request, Action<BackendDiagnostic> report, CancellationToken cancellation)
            => RunCore(request, null, report, cancellation);

        /// <summary>Opt into edit tracking for a single application build. The sidecar and
        /// BIR must be the products of the same successful kotc request. Returns null on
        /// a reported lowering error. Null denotes a source-free module (no kotc
        /// invocation). A session never retains these links.</summary>
        public EditImage? RunWithOrigins(BackendModuleRequest request, string? originsPath,
            Action<BackendDiagnostic> report, CancellationToken cancellation,
            Action<InlineBodyDependency>? reportInlineDependency = null)
        {
            if (originsPath == null && request.BirInputs.Count != 0)
                throw new ArgumentException("Non-empty edit requests require the kotc sidecar.", nameof(originsPath));
            return RunCore(request, buffers => new EditLinks(originsPath == null
                ? new KotcEditOrigins(1, [], [], []) : KotcEditOrigins.Bind(originsPath, buffers)), report, cancellation,
                reportInlineDependency);
        }

        void Enter()
        {
            if (Monitor.IsEntered(gate) || !Monitor.TryEnter(gate))
                throw new InvalidOperationException("A backend session already has a request in progress.");
        }

        internal void PrepareReferences(CancellationToken cancellation)
        {
            Enter();
            try
            {
                ObjectDisposedException.ThrowIf(closed, this);
                EnsureLowering(referenceDiagnostics ?? [], cancellation);
            }
            finally { Monitor.Exit(gate); }
        }

        EditImage? RunCore(BackendModuleRequest request, Func<BirBuffer[], EditLinks>? track, Action<BackendDiagnostic> report,
            CancellationToken cancellation, Action<InlineBodyDependency>? reportInlineDependency = null)
        {
            Enter();
            try
            {
                ObjectDisposedException.ThrowIf(closed, this);
                cancellation.ThrowIfCancellationRequested();
                var reporterFailed = false;
                EditLinks? links = null;
                IReadOnlyList<(string OutputName, CirFileDeclaration Model)> cir;
                try
                {
                    IEnumerable<BirBuffer> inputs = request.BirInputs.Select(ReadInput);
                    if (track != null)
                    {
                        var buffers = inputs.ToArray();
                        links = track(buffers);
                        inputs = buffers;
                    }
                    // With no sources there is no BIR module to lower. Emission must still replace the old image.
                    cir = request.BirInputs.Count == 0 ? [] : Lower(inputs, links, ReportLoweringDiagnostic, cancellation,
                        reportInlineDependency);
                }
                catch (BirLoweringException ex) when (!reporterFailed)
                {
                    report(new(BackendDiagnosticKind.Error, ex.Message, ex.Code, ex.File, ex.Line, ex.Column));
                    return null;
                }

                cancellation.ThrowIfCancellationRequested();
                // Match the previous SDK's case-insensitive glob of default MessagePack files.
                // Use that suffix even for JSON inspection: export must not change emitted bytes.
                var files = cir.OrderBy(file => Path.ChangeExtension(file.OutputName, ".msgpack"),
                    StringComparer.OrdinalIgnoreCase).ToArray();
                var embed = links != null && !string.IsNullOrEmpty(request.PortablePdbPath);
                EditImage? embedded = null;
                IlEmit.Emit(files, new IlEmitOptions
                {
                    OutputDirectory = request.OutputDirectory,
                    AssemblyName = plan.AssemblyName,
                    CompileReferences = plan.CompileReferences,
                    RuntimeReferences = plan.RuntimeReferences,
                    TargetFrameworkMoniker = plan.TargetFrameworkMoniker,
                    TargetPlatform = plan.TargetPlatform,
                    SupportedOsPlatform = plan.SupportedOsPlatform,
                    TargetRid = plan.TargetRid,
                    RidGraphPath = plan.RidGraphPath,
                    AssemblyOptionsPath = plan.AssemblyOptionsPath,
                    ReferenceAssemblyPath = request.ReferenceAssemblyPath,
                    PortablePdbPath = request.PortablePdbPath,
                    JitDebugging = plan.JitDebugging,
                    ImplementationDefinitions = links == null || embed ? null : links.Emitted,
                    ImplementationDebugInformation = !embed ? null : rows =>
                    {
                        links!.Emitted(Guid.Empty, rows);
                        return EditImageFile.Write(links.Image!);
                    },
                    ImplementationModuleId = !embed ? null : mvid => embedded = links!.Image! with { ModuleVersionId = mvid },
                    ImplementationSourceChecksums = links?.SourceChecksums,
                    ImplementationConstant = links == null ? null : links.Constant,
                    ImplementationUses = links == null ? null : links.Uses,
                    Diagnostic = d =>
                    {
                        // Progress reports include a private staging path and
                        // are not diagnostics of the compiled source.
                        if (track == null || d.Kind != IlEmitDiagnosticKind.Progress)
                            report(new(d.Kind switch
                            {
                                IlEmitDiagnosticKind.Warning => BackendDiagnosticKind.Warning,
                                IlEmitDiagnosticKind.Trace => BackendDiagnosticKind.Trace,
                                _ => BackendDiagnosticKind.Information,
                            }, d.Message));
                    },
                });
                cancellation.ThrowIfCancellationRequested();
                if (request.CirFormat != null) Export(files, request, cancellation);
                return embed ? embedded ?? throw new InvalidOperationException("Missing implementation edit origins.") : links?.Image;

                BirBuffer ReadInput(string path)
                {
                    cancellation.ThrowIfCancellationRequested();
                    return BirBuffer.Read(path);
                }

                void ReportLoweringDiagnostic(BackendDiagnostic diagnostic)
                {
                    // Lower drains reference notices on unwind. Never re-enter a failed callback
                    // or interpret that callback's exception as a lowering error.
                    if (reporterFailed) return;
                    try { report(diagnostic); }
                    catch
                    {
                        reporterFailed = true;
                        throw;
                    }
                }
            }
            finally { Monitor.Exit(gate); }
        }

        Bir2Cir.Session EnsureLowering(List<BirLoweringDiagnostic> diagnostics, CancellationToken cancellation)
        {
            lowering ??= Bir2Cir.CreateSession(new BirLoweringOptions
            {
                CompileReferences = plan.CompileReferences,
                AssemblyName = plan.AssemblyName,
                TargetRuntime = BirTargetRuntime.FromFrameworkMoniker(plan.TargetFrameworkMoniker),
                Release = plan.Release,
                ReflectionRestricted = plan.ReflectionRestricted,
                Diagnostic = diagnostics.Add,
            }, cancellation);
            referenceDiagnostics = diagnostics;
            return lowering;
        }

        IReadOnlyList<(string OutputName, CirFileDeclaration Model)> Lower(
            IEnumerable<BirBuffer> inputs, EditLinks? links, Action<BackendDiagnostic> report,
            CancellationToken cancellation, Action<InlineBodyDependency>? reportInlineDependency)
        {
            // The snapshot can also discover reference diagnostics lazily. Store only their values;
            // replay notices for each module, without ever giving the snapshot a request callback.
            var diagnostics = referenceDiagnostics ?? new List<BirLoweringDiagnostic>();
            var reported = 0;
            IReadOnlyList<(string OutputName, CirFileDeclaration Model)> cir;
            try
            {
                var session = EnsureLowering(diagnostics, cancellation);
                ReportReferences();
                cancellation.ThrowIfCancellationRequested();
                cir = links == null ? session.Lower(inputs, Report)
                    : session.LowerWithOrigins(inputs, links.Lowered, Report, reportInlineDependency == null ? null : use =>
                    {
                        if (links.InlineDependency(use) is { } dependency) reportInlineDependency(dependency);
                    });

                void Report(BirLoweringDiagnostic diagnostic)
                {
                    ReportReferences();
                    report(ConvertDiagnostic(diagnostic));
                }
            }
            catch
            {
                try { ReportReferences(); }
                catch { /* Do not replace the exception already unwinding this request. */ }
                throw;
            }
            ReportReferences();
            return cir;

            void ReportReferences()
            {
                while (reported < diagnostics.Count) report(ConvertDiagnostic(diagnostics[reported++]));
            }
        }

        static BackendDiagnostic ConvertDiagnostic(BirLoweringDiagnostic d) =>
            new(d.Kind switch
            {
                BirLoweringDiagnosticKind.Warning => BackendDiagnosticKind.Warning,
                BirLoweringDiagnosticKind.Trace => BackendDiagnosticKind.Trace,
                _ => BackendDiagnosticKind.Information,
            }, d.Message, d.Code);

        /// <summary>Stop accepting requests, wait for any active request, then release the reference snapshot.</summary>
        public void Dispose()
        {
            if (Monitor.IsEntered(gate))
                throw new InvalidOperationException("Cannot dispose a backend session from its own request.");
            closed = true;
            lock (gate)
            {
                lowering?.Dispose();
                lowering = null;
                referenceDiagnostics = null;
            }
        }
    }

    static void Export((string OutputName, CirFileDeclaration Model)[] files, BackendModuleRequest request,
        CancellationToken cancellation)
    {
        var format = request.CirFormat switch
        {
            "json" => CirFileFormat.Json,
            "msgpack" => CirFileFormat.MessagePack,
            _ => throw new ArgumentException($"Unknown CIR export format '{request.CirFormat}'."),
        };
        var directory = Path.GetFullPath(request.CirExportDirectory
            ?? throw new ArgumentException("A CIR export directory is required when exporting CIR."));
        var manifest = request.CirOutputsManifest
            ?? throw new ArgumentException("A CIR outputs manifest is required when exporting CIR.");
        var paths = files.Select(file =>
        {
            var name = file.OutputName;
            if (name != Path.GetFileName(name) || !name.EndsWith(".cir.json", StringComparison.Ordinal))
                throw new InvalidDataException($"Invalid CIR export name '{name}'.");
            var path = Path.Combine(directory, format == CirFileFormat.Json ? name : name[..^".json".Length] + ".msgpack");
            // The receipt is line-delimited. It must never turn part of a path into a separate owned file.
            if (path.Contains('\r') || path.Contains('\n'))
                throw new InvalidDataException("CIR export paths cannot contain carriage returns or line feeds.");
            return path;
        }).ToArray();
        if (paths.Distinct(StringComparer.OrdinalIgnoreCase).Count() != paths.Length)
            throw new InvalidDataException("Multiple outputs have the same CIR export name.");
        foreach (var path in paths)
            if (File.Exists(path)) throw new IOException($"CIR export would overwrite untracked file '{path}'.");

        cancellation.ThrowIfCancellationRequested();
        // Own exact paths before writing. A cancellation after returning, but before any subsequent
        // MSBuild target runs, can then still clean every file on retry.
        AtomicFile.WriteAllText(manifest, string.Concat(paths.Select(path => path + "\n")));
        if (paths.Length > 0) Directory.CreateDirectory(directory);
        for (var i = 0; i < files.Length; i++)
        {
            cancellation.ThrowIfCancellationRequested();
            CirFileCodec.Write(paths[i], files[i].Model, format);
        }
        cancellation.ThrowIfCancellationRequested();
    }
}
