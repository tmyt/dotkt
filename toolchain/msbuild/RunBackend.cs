using System.Reflection;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

namespace DotKt.Build;

public sealed class RunBackend : Microsoft.Build.Utilities.Task, ICancelableTask
{
    [Required] public string BackendPath { get; set; } = "";
    [Required] public string Bir2CirPath { get; set; } = "";
    [Required] public string IlEmitPath { get; set; } = "";
    [Required] public string OutputDirectory { get; set; } = "";
    [Required] public string AssemblyName { get; set; } = "";
    [Required] public ITaskItem[] CompileReferences { get; set; } = [];
    public ITaskItem[] RuntimeReferences { get; set; } = [];
    public ITaskItem[] BirInputs { get; set; } = [];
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
    [Output] public ITaskItem[] CirFiles { get; private set; } = [];

    readonly CancellationTokenSource cancellation = new();
    public void Cancel() => cancellation.Cancel();

    public override bool Execute()
    {
        try
        {
            var token = cancellation.Token;
            token.ThrowIfCancellationRequested();
            var request = new BackendRequest(Paths(BirInputs), Paths(CompileReferences), Paths(RuntimeReferences),
                OutputDirectory, AssemblyName, Release, ReflectionRestricted, Optional(TargetFrameworkMoniker),
                Optional(TargetPlatform), Optional(SupportedOsPlatform), Optional(TargetRid), Optional(RidGraphPath),
                Optional(AssemblyOptionsPath), Optional(ReferenceAssemblyPath), Optional(PortablePdbPath),
                Optional(JitDebugging) is { } jit ? bool.Parse(jit) : null,
                Optional(CirExportDirectory), Optional(CirFormat), Optional(CirOutputsManifest));
            var context = BackendLoadContext.Create(Bir2CirPath, IlEmitPath);
            try
            {
                var backend = context.ReadAssembly(BackendPath).GetType("DotKt.Build.HostedBackend", throwOnError: true)!;
                var run = backend.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)!
                    .CreateDelegate<Func<BackendRequest, Action<BackendDiagnostic>, CancellationToken, string[]>>();
                var files = run(request, Report, token);
                token.ThrowIfCancellationRequested();
                CirFiles = files.Select(file => (ITaskItem)new TaskItem(file)).ToArray();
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
            default:
                Log.LogMessage(MessageImportance.Normal, "{0}", diagnostic.Message);
                break;
        }
    }

    static string? Optional(string? value) => string.IsNullOrEmpty(value) ? null : value;
    static string[] Paths(ITaskItem[] items) => items.Select(item => item.GetMetadata("FullPath")).ToArray();
}

// Only driver values, diagnostics and cancellation cross the load boundary; no IR or reflection objects.
public sealed record BackendRequest(string[] BirInputs, string[] CompileReferences, string[] RuntimeReferences,
    string OutputDirectory, string AssemblyName, bool Release, bool ReflectionRestricted,
    string? TargetFrameworkMoniker, string? TargetPlatform, string? SupportedOsPlatform, string? TargetRid,
    string? RidGraphPath, string? AssemblyOptionsPath, string? ReferenceAssemblyPath, string? PortablePdbPath,
    bool? JitDebugging, string? CirExportDirectory, string? CirFormat, string? CirOutputsManifest);

public enum BackendDiagnosticKind { Information, Warning, Error }
public readonly record struct BackendDiagnostic(BackendDiagnosticKind Kind, string Message, string? Code = null,
    string? File = null, int Line = 0, int Column = 0);
