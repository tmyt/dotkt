using System.Reflection;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace DotKt.Build;

public abstract class BackendInvocationTask : Microsoft.Build.Utilities.Task
{
    [Required] public string BackendPath { get; set; } = "";
    [Required] public string Bir2CirPath { get; set; } = "";
    [Required] public string IlEmitPath { get; set; } = "";
    [Required] public string OutputDirectory { get; set; } = "";
    [Required] public string AssemblyName { get; set; } = "";
    [Required] public ITaskItem[] CompileReferences { get; set; } = [];
    public ITaskItem[] RuntimeReferences { get; set; } = [];
    public bool Release { get; set; }
    public bool ReflectionRestricted { get; set; }
    public string? TargetFrameworkMoniker { get; set; }
    public string? TargetPlatform { get; set; }
    public string? SupportedOsPlatform { get; set; }
    public string? TargetRid { get; set; }
    public string? RidGraphPath { get; set; }
    public string? AssemblyOptionsPath { get; set; }
    public string? ReferenceAssemblyPath { get; set; }
    public string? PortablePdbPath { get; set; }
    public string? JitDebugging { get; set; }
    public string? CirExportDirectory { get; set; }
    public string? CirFormat { get; set; }
    public string? CirOutputsManifest { get; set; }

    protected BackendPlan MakePlan() => new(Paths(CompileReferences), Paths(RuntimeReferences), AssemblyName, Release,
        ReflectionRestricted, Optional(TargetFrameworkMoniker), Optional(TargetPlatform),
        Optional(SupportedOsPlatform), Optional(TargetRid), Optional(RidGraphPath),
        Optional(AssemblyOptionsPath), Optional(JitDebugging) is { } jit ? bool.Parse(jit) : null);

    protected BackendModuleRequest MakeModule(ITaskItem[] birInputs) => new(Paths(birInputs), OutputDirectory,
        Optional(ReferenceAssemblyPath), Optional(PortablePdbPath), Optional(CirExportDirectory),
        Optional(CirFormat), Optional(CirOutputsManifest));

    protected static string? Optional(string? value) => string.IsNullOrEmpty(value) ? null : value;
    protected static string[] Paths(ITaskItem[] items) => items.Select(item => item.GetMetadata("FullPath")).ToArray();
}

public sealed class RunBackend : BackendInvocationTask, ICancelableTask
{
    public ITaskItem[] BirInputs { get; set; } = [];
    public string? EditOriginsPath { get; set; }

    readonly CancellationTokenSource cancellation = new();
    public void Cancel() => cancellation.Cancel();

    public override bool Execute()
    {
        try
        {
            var token = cancellation.Token;
            token.ThrowIfCancellationRequested();
            var request = new BackendRequest(MakePlan(), MakeModule(BirInputs))
                { EditOriginsPath = Optional(EditOriginsPath) };
            var context = BackendLoadContext.Create(Bir2CirPath, IlEmitPath);
            try
            {
                var backend = context.ReadAssembly(BackendPath).GetType("DotKt.Build.HostedBackend", throwOnError: true)!;
                var run = backend.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!
                    .CreateDelegate<Action<BackendRequest, Action<BackendDiagnostic>, CancellationToken>>();
                run(request, Report, token);
                token.ThrowIfCancellationRequested();
                return !Log.HasLoggedErrors;
            }
            finally { context.Unload(); }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            Log.LogError("DotKt backend: {0}", ex.Message);
            return false;
        }
    }

    void Report(BackendDiagnostic diagnostic)
    {
        switch (diagnostic.Kind)
        {
            case BackendDiagnosticKind.Error:
                Log.LogError(null, diagnostic.Code, null, diagnostic.File, diagnostic.Line, diagnostic.Column, 0, 0,
                    "{0}", diagnostic.Message);
                break;
            case BackendDiagnosticKind.Warning:
                Log.LogWarning(null, diagnostic.Code, null, diagnostic.File, diagnostic.Line, diagnostic.Column, 0, 0,
                    "{0}", diagnostic.Message);
                break;
            case BackendDiagnosticKind.Trace:
                Log.LogMessage(MessageImportance.Low, "{0}", diagnostic.Message);
                break;
            default:
                Log.LogMessage(MessageImportance.Normal, "{0}", diagnostic.Message);
                break;
        }
    }
}

// Only driver values, diagnostics and cancellation cross the load boundary; no IR or reflection objects.
public sealed record BackendRequest(BackendPlan Plan, BackendModuleRequest Module)
{
    public string? EditOriginsPath { get; init; }
}

/// <summary>The fixed references, assembly identity and build policy of an application backend session.</summary>
public sealed record BackendPlan(IReadOnlyList<string> CompileReferences, IReadOnlyList<string> RuntimeReferences,
    string AssemblyName, bool Release, bool ReflectionRestricted,
    string? TargetFrameworkMoniker, string? TargetPlatform, string? SupportedOsPlatform, string? TargetRid,
    string? RidGraphPath, string? AssemblyOptionsPath, bool? JitDebugging);

/// <summary>The exact BIR inputs and artifact destinations for a single module.</summary>
public sealed record BackendModuleRequest(IReadOnlyList<string> BirInputs, string OutputDirectory,
    string? ReferenceAssemblyPath, string? PortablePdbPath, string? CirExportDirectory, string? CirFormat,
    string? CirOutputsManifest);

public enum BackendDiagnosticKind { Information, Warning, Error, Trace }
public readonly record struct BackendDiagnostic(BackendDiagnosticKind Kind, string Message, string? Code = null,
    string? File = null, int Line = 0, int Column = 0);
