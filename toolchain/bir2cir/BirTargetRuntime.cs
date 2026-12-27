#nullable enable
using System.Runtime.Versioning;

/// <summary>The framework family and minimum runtime version declared by the compilation driver.</summary>
public sealed record BirTargetRuntime(string FrameworkIdentifier, Version RuntimeFloor)
{
    /// <summary>Translate a driver's framework moniker before entering lowering. No moniker means no known floor.</summary>
    public static BirTargetRuntime? FromFrameworkMoniker(string? moniker)
    {
        if (string.IsNullOrWhiteSpace(moniker)) return null;
        var framework = new FrameworkName(moniker);
        return new(framework.Identifier, framework.Version);
    }
}
