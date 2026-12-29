using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Build.Framework;

namespace DotKt.Build;

public sealed record PlanFile(string Sha256, string? LinkTarget);

/// <summary>SDK-selected slots for one watched library and its complete projection universe.</summary>
public sealed record WatchProject(string LibraryPlan, string CompileSlot, string RuntimeSlot,
    string Projector, string[] ProjectionInputs, string[] ProjectedKlibs, string[] Classpath);

/// <summary>Resolved, file-backed inputs and output policy for one SDK inner build.</summary>
/// <remarks>Source paths are the complete ordered module; their contents can change between requests.
/// The backend module contains the SDK's destination template, never an existing BIR inventory.</remarks>
public sealed record CompilationPlan(string ProjectPath, string WorkingDirectory, string TargetFramework, string Configuration,
    string CompilerPath, string BirFormat, IReadOnlyList<string> Sources, IReadOnlyList<string> CommonSources,
    IReadOnlyList<string> CompilerPlugins, IReadOnlyList<string> FrontendArguments,
    IReadOnlyDictionary<string, string> CompilerEnvironment, string BackendPath, string Bir2CirPath, string IlEmitPath,
    BackendPlan Backend, BackendModuleRequest Module, IReadOnlyList<string> PlanInputs,
    IReadOnlyDictionary<string, PlanFile> InputFiles)
{
    /// <summary>Files whose saves trigger a new build. Every build still consumes all Sources.</summary>
    public required IReadOnlyList<string> WatchSources { get; init; }
    public string? DevelopmentStartupHook { get; init; }
    /// <summary>The selected SDK-built hook and its sole compiler plugin support debugger-delivered updates.</summary>
    public bool DevelopmentStartupHookSupportsDebuggerNotifications { get; init; }
    public bool GroupedEdits { get; init; }
    public WatchProject? WatchProject { get; init; }
    /// <summary>The SDK recognizes the main response arguments and custom compiler scalar options.</summary>
    public bool HasSdkCompilerArguments { get; init; }
    /// <summary>SDK-owned admission for deterministic, closed whole-output replay.
    /// The host must separately attest to project and custom-input completeness.</summary>
    public bool SupportsIdenticalOutputReuse { get; init; }

    // The SDK launch result and an already-open service session must agree.
    internal string? DebuggerEditUnsupportedReason =>
        TargetFramework != "net10.0" || Configuration != "Debug" || Backend.JitDebugging != true ||
        Module.PortablePdbPath == null ? "Debugger edits require an unoptimized .NET 10 Debug plan with Portable PDBs." :
        WatchProject != null ? "Debugger edits require a single module." :
        (CompilerPlugins.Count != 0 || DevelopmentStartupHook != null) && !DevelopmentStartupHookSupportsDebuggerNotifications
            ? "Debugger edits require an SDK-supported notification adapter for compiler plugins and startup hooks." :
        !HasSdkCompilerArguments ? "Debugger edits require SDK-managed compiler arguments." : null;

    // Bind the plan at SDK evaluation, not when a later host first opens it.
    // Directory inputs include their membership (e.g. unpacked KLIBs).
    internal static IEnumerable<string> Files(IEnumerable<string> paths) =>
        paths.SelectMany(path => Directory.Exists(path)
            ? Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories) : [path])
            .Distinct(StringComparer.Ordinal);

    static PlanFile Identity(string path)
    {
        using var input = File.OpenRead(path);
        return new(Convert.ToHexString(SHA256.HashData(input)), File.ResolveLinkTarget(path, true)?.FullName);
    }

    internal static Dictionary<string, PlanFile> Snapshot(string[] paths) =>
        Files(paths).ToDictionary(file => file, Identity, StringComparer.Ordinal);

    public bool InputsMatch(CancellationToken cancellation)
    {
        int count = 0;
        foreach (var file in Files(PlanInputs))
        {
            cancellation.ThrowIfCancellationRequested();
            if (!InputFiles.TryGetValue(file, out var expected) || !File.Exists(file) || Identity(file) != expected)
                return false;
            count++;
        }
        return count == InputFiles.Count;
    }
}

public sealed class WriteCompilationPlan : BackendInvocationTask
{
    [Required] public string PlanPath { get; set; } = "";
    [Required] public string ProjectPath { get; set; } = "";
    [Required] public string TargetFramework { get; set; } = "";
    [Required] public string Configuration { get; set; } = "";
    [Required] public string CompilerPath { get; set; } = "";
    [Required] public string CompilerResponseFile { get; set; } = "";
    [Required] public string BirFormat { get; set; } = "";
    public string? CompilerFingerprint { get; set; }
    public string? FriendResponseFile { get; set; }
    public string? PluginResponseFile { get; set; }
    public string? DevelopmentStartupHook { get; set; }
    public ITaskItem[] DebuggerNotificationAdapters { get; set; } = [];
    public bool GroupedEdits { get; set; }
    public bool WatchProducer { get; set; }
    public ITaskItem[] WatchDependency { get; set; } = [];
    public string Projector { get; set; } = "";
    public ITaskItem[] ProjectionInputs { get; set; } = [];
    public ITaskItem[] FrontendClasspath { get; set; } = [];
    public string? EditBoundary { get; set; }
    public string? OrderedEditSource { get; set; }
    public string? OrderedEditContract { get; set; }
    public string CompilerOptions { get; set; } = "";
    public bool HasSdkResponseArguments { get; set; }
    public string KlibZipCacheLimit { get; set; } = "";
    public ITaskItem[] Sources { get; set; } = [];
    public ITaskItem[] WatchSources { get; set; } = [];
    [Output] public string? DebuggerEditUnsupportedReason { get; private set; }
    public ITaskItem[] CommonSources { get; set; } = [];
    public ITaskItem[] CompilerPlugins { get; set; } = [];
    public ITaskItem[] DeclaredCompilerPlugins { get; set; } = [];
    public ITaskItem[] EnvironmentOverrides { get; set; } = [];
    public ITaskItem[] PlanInputs { get; set; } = [];
    public ITaskItem[] GraphInputs { get; set; } = [];

    public override bool Execute()
    {
        try
        {
            var directory = Path.GetDirectoryName(ProjectPath)!;
            var backend = MakePlan();
            var sources = Paths(Sources);
            var plugins = Paths(CompilerPlugins);
            var common = Paths(CommonSources);
            var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
            var sourceSet = sources.ToHashSet(comparer);
            var args = new List<string>();
            var inputs = new List<string>(Paths(PlanInputs));
            var startupHook = string.IsNullOrEmpty(DevelopmentStartupHook)
                ? null : Path.GetFullPath(DevelopmentStartupHook, directory);
            inputs.AddRange(backend.CompileReferences);
            inputs.AddRange(backend.RuntimeReferences);
            inputs.AddRange(plugins);
            if (startupHook is not null) inputs.Add(startupHook);
            inputs.AddRange([ProjectPath, CompilerPath, BackendPath, Bir2CirPath, IlEmitPath, GetType().Assembly.Location]);
            AddInput(CompilerFingerprint);
            AddInput(backend.AssemblyOptionsPath);
            foreach (var graphInput in Paths(GraphInputs))
            {
                // Standard MSBuild graph/up-to-date properties can name unused candidates, and
                // Kotlin source contents deliberately don't invalidate the fixed compiler plan.
                if (!sourceSet.Contains(graphInput) && File.Exists(graphInput)) inputs.Add(graphInput);
            }
            WatchProject? watch = null;
            if (WatchDependency.SingleOrDefault() is { } library)
            {
                var runtime = library.GetMetadata("FullPath");
                var reference = library.GetMetadata("CompileSlot");
                var classpath = Paths(FrontendClasspath);
                var projections = Paths(FrontendClasspath.Where(i => i.GetMetadata("Kind") == "Reference").ToArray());
                if (!backend.CompileReferences.Contains(reference, comparer) || !backend.RuntimeReferences.Contains(runtime, comparer) ||
                    !FrontendClasspath.Any(i => comparer.Equals(i.GetMetadata("SourceAssembly"), reference)) ||
                    classpath.Any(p => p.Contains(Path.PathSeparator)))
                    throw new InvalidDataException("Project watch requires the selected compile, projection and copy-local slots of the same library.");
                watch = new(library.GetMetadata("PlanPath"), reference, runtime, Projector, Paths(ProjectionInputs), projections, classpath);
                args.Add("-classpath");
                args.Add(string.Join(Path.PathSeparator, classpath));
                AddInput(watch.LibraryPlan);
            }
            AddResponse("@", CompilerResponseFile);
            AddResponse("-Xdotkt-plugin-arguments=", PluginResponseFile);
            AddResponse("-Xdotkt-friend-paths=", FriendResponseFile);
            if (GroupedEdits && startupHook != null && !string.IsNullOrEmpty(EditBoundary))
                args.Add("-Xdotkt-edit-boundary=" + EditBoundary);
            if (!string.IsNullOrEmpty(OrderedEditSource) || !string.IsNullOrEmpty(OrderedEditContract))
            {
                if (!GroupedEdits || startupHook is null || string.IsNullOrEmpty(OrderedEditSource) ||
                    string.IsNullOrEmpty(OrderedEditContract))
                    throw new InvalidOperationException("An ordered edit contract requires a selected grouped development adapter.");
                var orderedEditSource = Path.GetFullPath(OrderedEditSource, directory);
                if (!sourceSet.Contains(orderedEditSource))
                    throw new InvalidOperationException("The ordered edit contract source is not in the Kotlin source set.");
                args.Add("-Xdotkt-ordered-edit-contract=" + OrderedEditContract);
                AddResponse("-Xdotkt-ordered-edit-source=", orderedEditSource);
            }
            var customArguments = CompilerOptionWords.ForPlan(CompilerOptions);
            args.AddRange(customArguments);

            var environment = GetCompilerEnvironment();
            var javaInputs = JavaRuntimeInputs(environment, directory).ToArray();
            inputs.AddRange(javaInputs);
            var paths = inputs.Distinct(StringComparer.Ordinal).ToArray();
            var hasSdkArguments = HasSdkResponseArguments
                && plugins.SequenceEqual(Paths(DeclaredCompilerPlugins), StringComparer.Ordinal)
                && int.TryParse(KlibZipCacheLimit, NumberStyles.None, CultureInfo.InvariantCulture, out _)
                && CompilerOptionWords.HasOnlyClosedInputs(customArguments);
            if ((WatchProducer || watch != null) && !hasSdkArguments)
                throw new InvalidDataException("Project watch requires SDK-owned compiler arguments in both projects.");
            var plan = new CompilationPlan(ProjectPath, directory, TargetFramework, Configuration, CompilerPath,
                BirFormat, sources, common, plugins, args, environment, BackendPath, Bir2CirPath, IlEmitPath,
                backend, MakeModule([]), paths, CompilationPlan.Snapshot(paths))
            {
                WatchSources = Paths(WatchSources),
                DevelopmentStartupHook = startupHook,
                DevelopmentStartupHookSupportsDebuggerNotifications = startupHook is not null &&
                    !startupHook.Contains(Path.PathSeparator) && plugins.Length == 1 &&
                    DebuggerNotificationAdapters is [var adapter] &&
                    startupHook == adapter.GetMetadata("FullPath") && plugins[0] == adapter.GetMetadata("CompilerPlugin"),
                GroupedEdits = GroupedEdits,
                WatchProject = watch,
                HasSdkCompilerArguments = hasSdkArguments,
                SupportsIdenticalOutputReuse = hasSdkArguments && plugins.Length == 0 && string.IsNullOrEmpty(PluginResponseFile)
                    && !string.IsNullOrEmpty(CompilerFingerprint)
                    && javaInputs.Any(file => Path.GetFileName(file) == "modules")
                    && environment.All(pair => pair.Key is "PATH" or "JAVA_HOME" || pair.Value.Length == 0)
                    && backend.AssemblyOptionsPath is { } assemblyOptions
                    && SdkAssemblyOptions.Read(assemblyOptions).Deterministic,
            };

            DebuggerEditUnsupportedReason = plan.DebuggerEditUnsupportedReason;
            var temp = Path.Combine(Path.GetDirectoryName(PlanPath)!, $".dotkt-plan-{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(plan));
                File.Move(temp, PlanPath);
            }
            finally { File.Delete(temp); }
            return true;

            void AddInput(string? path)
            {
                if (!string.IsNullOrEmpty(path)) inputs.Add(Path.GetFullPath(path, directory));
            }

            void AddResponse(string option, string? path)
            {
                if (string.IsNullOrEmpty(path)) return;
                var fullPath = Path.GetFullPath(path, directory);
                args.Add(option + fullPath);
                inputs.Add(fullPath);
            }
        }
        catch (Exception ex)
        {
            Log.LogErrorFromException(ex, showStackTrace: false);
            return false;
        }
    }

    private Dictionary<string, string> GetCompilerEnvironment()
    {
        var environment = new Dictionary<string, string>(OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var key in new[] { "PATH", "JAVA_HOME", "JAVA_OPTS", "KOTC_OPTS", "JAVA_TOOL_OPTIONS", "JDK_JAVA_OPTIONS", "_JAVA_OPTIONS" })
            environment[key] = Environment.GetEnvironmentVariable(key) ?? "";
        // These are the same ordered overrides the CLI gives MSBuild Exec, with the last one winning.
        foreach (var item in EnvironmentOverrides)
        {
            var separator = item.ItemSpec.IndexOf('=');
            if (separator <= 0)
                throw new InvalidDataException($"Invalid kotc environment assignment: '{item.ItemSpec}'.");
            environment[item.ItemSpec[..separator]] = item.ItemSpec[(separator + 1)..];
        }
        return environment;
    }

    private static IEnumerable<string> JavaRuntimeInputs(Dictionary<string, string> environment, string directory)
    {
        var windows = OperatingSystem.IsWindows();
        var launcher = windows ? "java.exe" : "java";
        var javaHome = environment["JAVA_HOME"];
        string? java;
        if (javaHome.Length != 0)
        {
            var home = Path.GetFullPath(windows ? javaHome.Replace("\"", "") : javaHome, directory);
            var aix = Path.Combine(home, "jre", "sh", launcher);
            java = !windows && File.Exists(aix) ? aix : Path.Combine(home, "bin", launcher);
        }
        else
        {
            java = environment["PATH"].Split(Path.PathSeparator)
                .Select(path => Path.GetFullPath(Path.Combine(windows ? path.Trim('"') : path, launcher), directory))
                .FirstOrDefault(File.Exists);
        }
        if (java is null || !File.Exists(java)) yield break; // Let the selected launcher report a missing JVM.
        yield return java;
        var executable = File.ResolveLinkTarget(java, returnFinalTarget: true)?.FullName ?? java;
        var runtime = Path.GetDirectoryName(Path.GetDirectoryName(executable))!;
        foreach (var path in new[] { "release", "lib/modules", "lib/server/libjvm.so", "lib/server/libjvm.dylib", "bin/server/jvm.dll" })
        {
            var input = Path.Combine(runtime, path);
            if (File.Exists(input)) yield return input;
        }
    }
}
