#nullable enable
using DotKt.Cir;
using DotKt.Toolchain;

/// <summary>Physical inputs and outputs for emitting one CLR assembly from CIR.</summary>
public sealed record IlEmitOptions
{
    public required string OutputDirectory { get; init; }
    public required string AssemblyName { get; init; }
    public required IReadOnlyList<string> CompileReferences { get; init; }
    public IReadOnlyList<string> RuntimeReferences { get; init; } = [];
    public string? TargetRid { get; init; }
    public string? RidGraphPath { get; init; }
    public string? TargetFrameworkMoniker { get; init; }
    public string? TargetPlatform { get; init; }
    public string? SupportedOsPlatform { get; init; }
    public bool? JitDebugging { get; init; }
    /// <summary>The SDK assembly-options manifest. When present it owns output kind, determinism, assembly metadata and resources.</summary>
    public string? AssemblyOptionsPath { get; init; }
    public bool Library { get; init; }
    public bool Deterministic { get; init; }
    public string? ReferenceAssemblyPath { get; init; }
    public string? PortablePdbPath { get; init; }
    public bool Trace { get; init; }
    public Action<IlEmitDiagnostic>? Diagnostic { get; init; }
}

public enum IlEmitDiagnosticKind { Progress, Information, Warning, Trace }

public readonly record struct IlEmitDiagnostic(IlEmitDiagnosticKind Kind, string Message);

public static partial class IlEmit
{
    /// <summary>Emit the supplied CIR in order, including synthetic files, without encoding or reading CIR files.</summary>
    /// <remarks>
    /// This synchronous call borrows the list, graphs and option inputs without mutating or retaining them.
    /// Keep them stable until the call returns. Output names are diagnostic labels, not paths or keys.
    /// Calls may run concurrently if their output files are distinct and no call modifies another's inputs.
    /// Diagnostics are delivered synchronously to the optional callback; failures are thrown. File replacement
    /// is atomic per output, not across the set, so an earlier output can remain after a later failure.
    /// </remarks>
    public static void Emit(IReadOnlyList<(string OutputName, CirFileDeclaration Model)> files, IlEmitOptions options)
        => EmitCore(files, options, Emitter.BuildStdlibMode.App);

    static void EmitCore(IReadOnlyList<(string OutputName, CirFileDeclaration Model)> files, IlEmitOptions options,
        Emitter.BuildStdlibMode mode)
    {
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.CompileReferences);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.OutputDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.AssemblyName);
        foreach (var (name, model) in files)
            if (model is null) throw new ArgumentException($"CIR input '{name}' has no model.", nameof(files));

        var outDir = Path.GetFullPath(options.OutputDirectory);
        var implementationPath = Path.GetFullPath(Path.Combine(outDir, options.AssemblyName + ".dll"));
        var referenceAssemblyPath = FullPath(options.ReferenceAssemblyPath);
        var portablePdbPath = FullPath(options.PortablePdbPath);
        var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (string.Equals(referenceAssemblyPath, implementationPath, pathComparison))
            throw new InvalidOperationException("Reference assembly must have a distinct output path.");
        if (portablePdbPath != null && (string.Equals(portablePdbPath, implementationPath, pathComparison) ||
            string.Equals(portablePdbPath, referenceAssemblyPath, pathComparison)))
            throw new InvalidOperationException("Portable PDB must have a distinct output path.");

        var assemblyOptions = options.AssemblyOptionsPath == null ? null : SdkAssemblyOptions.Read(options.AssemblyOptionsPath);
        var versions = assemblyOptions?.Versions();
        var library = assemblyOptions == null ? options.Library
            : string.Equals(assemblyOptions.OutputType, "Library", StringComparison.OrdinalIgnoreCase);
        var deterministic = assemblyOptions?.Deterministic ?? options.Deterministic;
        var nativeResources = assemblyOptions?.NativeResource == null ? null : SdkNativeResources.Create(assemblyOptions);
        void ReportReference(ManagedReferenceCatalog.DiagnosticKind kind, string message) =>
            options.Diagnostic?.Invoke(new(kind == ManagedReferenceCatalog.DiagnosticKind.Warning
                ? IlEmitDiagnosticKind.Warning : IlEmitDiagnosticKind.Information, message));
        using var target = new TargetReferenceUniverse(options.CompileReferences, options.RuntimeReferences,
            options.TargetRid, options.RidGraphPath, ReportReference);
        new Emitter(outDir, options.AssemblyName, target, mode, options.TargetFrameworkMoniker, options.TargetPlatform,
            options.SupportedOsPlatform, nativeResources, versions, options.JitDebugging, portablePdbPath: portablePdbPath,
            deterministic: deterministic, managedResources: assemblyOptions?.ManagedResources,
            assemblyMetadata: assemblyOptions?.AssemblyMetadata, diagnostic: options.Diagnostic, trace: options.Trace)
            .EmitAssembly(files, library);

        // The reference view follows producer-authored TypeDef ownership and emits throwing bodies.
        if (referenceAssemblyPath != null)
            new Emitter(outDir, options.AssemblyName, target, mode, options.TargetFrameworkMoniker, options.TargetPlatform,
                options.SupportedOsPlatform, versions: versions, referenceAssemblyPath: referenceAssemblyPath,
                deterministic: deterministic, assemblyMetadata: assemblyOptions?.AssemblyMetadata,
                diagnostic: options.Diagnostic, trace: options.Trace)
                .EmitAssembly(files.Select(file => (file.OutputName, DeclarationEmission.ReferenceView(file.Model))).ToArray(), library);

        static string? FullPath(string? path) => path == null ? null : Path.GetFullPath(path);
    }
}
