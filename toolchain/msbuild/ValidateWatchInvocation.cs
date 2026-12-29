using Microsoft.Build.Framework;

namespace DotKt.Build;

// dotnet run does not forward even high-importance MSBuild messages from
// ComputeRunArguments. This is a launch notice, not a build warning.
public sealed class ReportWatchDisabled : Microsoft.Build.Utilities.Task
{
    [Required] public string Reason { get; set; } = "";

    public override bool Execute()
    {
        Console.Error.WriteLine($"DotKt Hot Reload disabled: {Reason}");
        return true;
    }
}

public sealed class ValidateWatchInvocation : Microsoft.Build.Utilities.Task
{
    // Immutable global properties also flow to ProjectReferences. Waiting
    // until the app's copies to reject them could already redirect a dependency.
    static readonly HashSet<string> OutputProperties = new(StringComparer.OrdinalIgnoreCase)
    {
        "OutDir", "OutputPath", "BaseOutputPath", "TargetDir", "TargetPath", "ArtifactsPath",
        "IntermediateOutputPath", "BaseIntermediateOutputPath", "ProjectDepsFilePath",
        "ProjectRuntimeConfigFilePath", "ProjectRuntimeConfigDevFilePath", "_GenerateRuntimeConfigurationPropertyInputsCache",
    };

    public string CompilerOptions { get; set; } = "";
    [Output] public string? UnsupportedReason { get; private set; }
    [Output] public bool HasGlobalRunOverrides { get; private set; }

    // Automatic launches keep the project's command when a plan cannot
    // represent its build. An explicit IDE request reports the same reason.
    public override bool Execute()
    {
        if (BuildEngine is not IBuildEngine6 engine)
        {
            UnsupportedReason = "DotKt watch requires an MSBuild host that can report global output properties.";
            return true;
        }
        var globals = engine.GetGlobalProperties();
        HasGlobalRunOverrides = globals.ContainsKey("RunCommand") || globals.ContainsKey("RunArguments");
        if (globals.Keys.FirstOrDefault(OutputProperties.Contains) is { } property)
            UnsupportedReason = $"DotKt watch cannot isolate runtime files with the global output property '{property}'. Prepare the app project directly without this override.";
        else
        {
            try { CompilerOptionWords.ForPlan(CompilerOptions); }
            catch (InvalidDataException error) { UnsupportedReason = error.Message; }
        }
        return true;
    }
}
