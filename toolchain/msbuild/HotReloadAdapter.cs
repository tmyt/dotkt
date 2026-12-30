using Microsoft.Build.Framework;

namespace DotKt.Build;

/// <summary>A paired call around safely instrumentable Kotlin bodies, not a UI lifecycle policy.</summary>
public sealed record EditBoundaryContract(string ScopeAnnotation, string[] ExcludeAnnotations,
    string GroupReceiver, string GroupOwner, string BeginGroup, string EndGroup);

public sealed record OrderedEditContract(string Source, string RegionFunction, string ItemFunction);

/// <summary>One development hook and the optional compiler integration it owns.</summary>
public sealed record HotReloadAdapterPlan(string StartupHook, string? CompilerPlugin, bool DebuggerNotifications,
    EditBoundaryContract? Boundary, OrderedEditContract? OrderedEdits)
{
    internal IEnumerable<string> CompilerArguments()
    {
        if (Boundary is { } b)
            yield return "-Xdotkt-edit-boundary=" + string.Join(':',
                (string[])[b.ScopeAnnotation, b.GroupReceiver, b.GroupOwner, b.BeginGroup, b.EndGroup, .. b.ExcludeAnnotations]);
        if (OrderedEdits is { } ordered)
        {
            yield return $"-Xdotkt-ordered-edit-contract=1:{ordered.RegionFunction}:{ordered.ItemFunction}";
            yield return "-Xdotkt-ordered-edit-source=" + ordered.Source;
        }
    }
}

// Run after reference/plugin preparation, before either host commits to a watch launch.
// Declining an automatic launch must not fail an otherwise valid ordinary build.
public sealed class SelectHotReloadAdapter : Microsoft.Build.Utilities.Task
{
    public ITaskItem[] Adapters { get; set; } = [];
    public ITaskItem[] CompilerPlugins { get; set; } = [];
    public ITaskItem[] Sources { get; set; } = [];
    public bool HasSdkResponseArguments { get; set; }
    public bool ProjectWatch { get; set; }
    public bool AllowNoAdapter { get; set; }
    [Output] public string? UnsupportedReason { get; private set; }
    [Output] public ITaskItem? Selected { get; private set; }
    [Output] public string[] EditArguments { get; private set; } = [];

    public override bool Execute()
    {
        if (Adapters.Length == 0 && AllowNoAdapter) return true;
        if (Adapters.Length != 1)
            UnsupportedReason = $"Expected one Hot Reload adapter, found {Adapters.Length}: " +
                string.Join(", ", Adapters.Select(i => i.ItemSpec));
        else if (ProjectWatch)
            UnsupportedReason = "Project watch does not support Hot Reload adapters.";
        else if (Check(Adapters[0]) is { } reason)
            UnsupportedReason = reason;
        else
        {
            Selected = Adapters[0];
            EditArguments = Read(Selected).CompilerArguments().ToArray();
        }
        return true;
    }

    string? Check(ITaskItem item)
    {
        var reason = item.GetMetadata("UnsupportedReason");
        if (reason.Length != 0) return reason;
        var hook = item.GetMetadata("FullPath");
        if (!File.Exists(hook) || hook.Contains(Path.PathSeparator))
            return $"Hot Reload adapter requires a single available startup hook: {hook}";
        var plugins = WriteCompilerPluginArguments.PluginPaths(CompilerPlugins);
        var plugin = item.GetMetadata("CompilerPlugin");
        if (plugin.Length != 0 && !plugins.Contains(plugin, StringComparer.Ordinal))
            return $"Hot Reload adapter {hook} requires exactly one matching compiler plugin: {plugin}";
        if (item.GetMetadata("DebuggerNotifications") is { Length: > 0 } notifications && !bool.TryParse(notifications, out _))
            return $"Invalid DebuggerNotifications on Hot Reload adapter {hook}.";

        string[] group = ["ScopeAnnotation", "GroupReceiver", "GroupOwner", "BeginGroup", "EndGroup"];
        string[] ordered = ["OrderedEditSource", "RegionFunction", "ItemFunction"];
        bool Present(string key) => !string.IsNullOrWhiteSpace(item.GetMetadata(key));
        if (!group.Any(Present) && !Present("ExcludeAnnotations") && !ordered.Any(Present)) return null;
        if (plugin.Length == 0 || !group.All(Present))
            return $"An edit boundary requires CompilerPlugin and all of {string.Join(", ", group)}.";
        if (group.Append("ExcludeAnnotations").Any(key => item.GetMetadata(key).Contains(':')))
            return $"Invalid edit boundary declaration on Hot Reload adapter {hook}.";
        if (!ordered.Any(Present)) return null;
        if (!HasSdkResponseArguments || !ordered.All(Present) || plugins.Length != 1)
            return "Ordered edits require SDK-managed response arguments, a source, region and item functions, and only the adapter's compiler plugin.";
        if (ordered.Skip(1).Any(key => item.GetMetadata(key).Contains(':')))
            return $"Invalid ordered edit declaration on Hot Reload adapter {hook}.";
        var source = item.GetMetadata("OrderedEditSource");
        return Sources.Any(s => s.GetMetadata("FullPath") == source) ? null :
            $"The ordered edit contract source is not in the Kotlin source set: {source}";
    }

    internal static HotReloadAdapterPlan Read(ITaskItem adapter)
    {
        string Field(string key) => string.IsNullOrWhiteSpace(adapter.GetMetadata(key)) ? "" : adapter.GetMetadata(key);
        var boundary = Field("ScopeAnnotation").Length == 0 ? null : new EditBoundaryContract(
            Field("ScopeAnnotation"), Field("ExcludeAnnotations").Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries),
            Field("GroupReceiver"), Field("GroupOwner"), Field("BeginGroup"), Field("EndGroup"));
        var ordered = Field("OrderedEditSource").Length == 0 ? null :
            new OrderedEditContract(Field("OrderedEditSource"), Field("RegionFunction"), Field("ItemFunction"));
        return new(Field("FullPath"), Field("CompilerPlugin") is { Length: > 0 } plugin ? plugin : null,
            bool.TryParse(Field("DebuggerNotifications"), out var enabled) && enabled, boundary, ordered);
    }
}
