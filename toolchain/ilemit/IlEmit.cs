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
    /// <summary>Optional synchronous report of the implementation module MVID and its CIR declaration-to-token relations.</summary>
    /// <remarks>
    /// Invoked once after the implementation PE is written, even if later reference emission fails.
    /// The relations use the original input objects: materialized <see cref="CirFileDeclaration"/> facades,
    /// <see cref="CirTypeDeclaration"/>, <see cref="CirMethod"/>, <see cref="CirConstructor"/>,
    /// <see cref="CirField"/>, and <see cref="CirEnumEntry"/>. Compare declarations by reference identity.
    /// Several input files can share a facade token, and an object reused in multiple declarations may have
    /// several tokens. No order is guaranteed. Emitter-only rows and property/event rows are not reported.
    /// The host may keep the reported relations; emission does not retain them after this call.
    /// </remarks>
    public Action<Guid, IReadOnlyList<(object Declaration, int MetadataToken)>>? ImplementationDefinitions { get; init; }

    /// <summary>Reports the implemented method, CIR constant and instruction offset for actual loads.</summary>
    public Action<object, object, int>? ImplementationConstant { get; init; }

    /// <summary>Reports actual IL member operands linked to definitions in this implementation.</summary>
    public Action<IReadOnlyList<IlEmitDefinitionUse>>? ImplementationUses { get; init; }

    // The host owns the debug records. Supply the exact physical rows before
    // computing the shared deterministic PE/PDB identity, never for the ref view.
    internal Func<IReadOnlyList<(object Declaration, int MetadataToken)>,
        IReadOnlyList<(int Parent, Guid Kind, byte[] Value)>>? ImplementationDebugInformation { get; init; }
    internal IReadOnlyDictionary<string, byte[]>? ImplementationSourceChecksums { get; init; }
    internal Action<Guid>? ImplementationModuleId { get; init; }
}

/// <summary>A same-module definition used by an emitted IL instruction. A zero body token
/// indicates an emitter-owned site without a tracked body.</summary>
public readonly record struct IlEmitDefinitionUse(int Body, int Definition, short OpCode, int Offset);

/// <summary>A source-dependent emission diagnostic. A corrected module may be submitted again.</summary>
public sealed class IlEmitCompilationException(string message) : InvalidOperationException(message);

public enum IlEmitDiagnosticKind { Progress, Information, Warning, Trace }

public readonly record struct IlEmitDiagnostic(IlEmitDiagnosticKind Kind, string Message);

public static partial class IlEmit
{
    // Match the CLI's RuntimeFrameworkVersion: exact persisted function-pointer signatures need the patched encoder.
    static readonly Version MinimumHostRuntimeVersion = new(10, 0, 12);

    /// <summary>Emit the supplied CIR, including synthetic files, without encoding or reading CIR files.</summary>
    /// <remarks>
    /// This synchronous call borrows the list, graphs and option inputs without mutating or retaining them.
    /// Keep them stable until the call returns. A shared file class is coalesced at its first occurrence,
    /// appending declarations in input order; empty file classes stay independent.
    /// Output names are diagnostic labels, not paths or keys. The host runtime must be .NET 10.0.12 or later.
    /// Calls may run concurrently if their output files are distinct and no call modifies another's inputs.
    /// Diagnostics are delivered synchronously to the optional callback; failures are thrown. File replacement
    /// is atomic per output, not across the set, so an earlier output can remain after a later failure.
    /// </remarks>
    public static void Emit(IReadOnlyList<(string OutputName, CirFileDeclaration Model)> files, IlEmitOptions options)
    {
        if (Environment.Version < MinimumHostRuntimeVersion)
            throw new PlatformNotSupportedException(
                $"Hosted ilemit requires .NET {MinimumHostRuntimeVersion} or later; the host is running .NET {Environment.Version}.");
        EmitCore(files, options, Emitter.BuildStdlibMode.App);
    }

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
        var friendAssemblies = assemblyOptions?.InternalsVisibleToAssemblies();
        var library = assemblyOptions == null ? options.Library
            : string.Equals(assemblyOptions.OutputType, "Library", StringComparison.OrdinalIgnoreCase);
        var deterministic = assemblyOptions?.Deterministic ?? options.Deterministic;
        var nativeResources = assemblyOptions?.NativeResource == null ? null : SdkNativeResources.Create(assemblyOptions);
        // Keep exceptional catalog notices (unreadable copy-local files and incompatible
        // RID fallbacks) visible at the SDK's existing message severity.
        void ReportReference(ManagedReferenceCatalog.DiagnosticKind kind, string message) =>
            options.Diagnostic?.Invoke(new(kind == ManagedReferenceCatalog.DiagnosticKind.Warning
                ? IlEmitDiagnosticKind.Information : IlEmitDiagnosticKind.Trace, message));
        using var target = new TargetReferenceUniverse(options.CompileReferences, options.RuntimeReferences,
            options.TargetRid, options.RidGraphPath, ReportReference);
        new Emitter(outDir, options.AssemblyName, target, mode, options.TargetFrameworkMoniker, options.TargetPlatform,
            options.SupportedOsPlatform, nativeResources, versions, options.JitDebugging, portablePdbPath: portablePdbPath,
            deterministic: deterministic, managedResources: assemblyOptions?.ManagedResources,
            assemblyMetadata: assemblyOptions?.AssemblyMetadata, diagnostic: options.Diagnostic, trace: options.Trace,
            friendAssemblies: friendAssemblies)
            .EmitAssembly(files, library, options.ImplementationDefinitions, options.ImplementationConstant,
                options.ImplementationUses, options);

        // The reference view follows producer-authored TypeDef ownership and emits throwing bodies.
        if (referenceAssemblyPath != null)
            new Emitter(outDir, options.AssemblyName, target, mode, options.TargetFrameworkMoniker, options.TargetPlatform,
                options.SupportedOsPlatform, versions: versions, referenceAssemblyPath: referenceAssemblyPath,
                deterministic: deterministic, assemblyMetadata: assemblyOptions?.AssemblyMetadata,
                diagnostic: options.Diagnostic, trace: options.Trace, friendAssemblies: friendAssemblies)
                .EmitAssembly(files.Select(file => (file.OutputName, DeclarationEmission.ReferenceView(file.Model))).ToArray(), library);

        static string? FullPath(string? path) => path == null ? null : Path.GetFullPath(path);
    }
}
