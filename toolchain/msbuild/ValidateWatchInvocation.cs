using Microsoft.Build.Framework;

namespace DotKt.Build;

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

    public override bool Execute()
    {
        if (BuildEngine is not IBuildEngine6 engine)
        {
            Log.LogError("DotKt watch requires an MSBuild host that can report global output properties.");
            return false;
        }
        foreach (var property in engine.GetGlobalProperties().Keys.Where(OutputProperties.Contains))
            Log.LogError("DotKt watch cannot isolate runtime files with the global output property '{0}'. Prepare the app project directly without this override.", property);
        return !Log.HasLoggedErrors;
    }
}
