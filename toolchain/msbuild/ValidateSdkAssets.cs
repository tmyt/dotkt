using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Microsoft.Build.Framework;

namespace DotKt.Build;

// Only validate the winners handed to the compiler. Do not select a second
// copy from NuGet's package cache, or change the dependency published by pack.
public sealed class ValidateSdkAssets : Microsoft.Build.Utilities.Task
{
    [Required] public string SdkVersion { get; set; } = "";
    [Required] public string TargetFramework { get; set; } = "";
    public bool UseStdlib { get; set; } = true;
    public string PrivateImage { get; set; } = "";
    public ITaskItem[] CompileReferences { get; set; } = [];
    public ITaskItem[] RuntimeReferences { get; set; } = [];

    public override bool Execute()
    {
        var version = typeof(ValidateSdkAssets).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
        if (!Matches(version, SdkVersion)) return Fail($"resolved DotKt.Toolchain {version}");
        if (!UseStdlib) return true;
        if (PrivateImage.Length == 0) return Fail("missing the SDK's private stdlib path");
        try
        {
            var privatePath = Path.GetFullPath(PrivateImage);
            var pair = ReadLinkPair(privatePath);
            return Check(CompileReferences, compile: true, privatePath, pair)
                && Check(RuntimeReferences, compile: false, privatePath, pair);
        }
        catch (Exception error) when (error is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            return Fail(error.Message);
        }
    }

    static bool Matches(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static StdlibImagePair ReadLinkPair(string privatePath)
    {
        var links = privatePath + ".links";
        using var reader = new BinaryReader(File.OpenRead(links));
        try { return StdlibImagePair.Read(reader); }
        catch (ArgumentException error)
        {
            throw new EndOfStreamException($"Incomplete stdlib link header at {links}", error);
        }
    }

    bool Check(ITaskItem[] winners, bool compile, string privatePath, StdlibImagePair pair)
    {
        var role = compile ? "compile" : "runtime";
        bool sawPrivate = false, sawRuntime = false;
        foreach (var winner in winners)
        {
            // RAR supplies FusionName for assembly references. Package copy
            // items can lack it, so include the SDK's copy-local asset too.
            var identity = winner.GetMetadata("FusionName").Split(',')[0];
            if (identity.Length == 0) identity = Path.GetFileNameWithoutExtension(winner.ItemSpec);
            if (!Matches(identity, "DotKt.Stdlib") && !Matches(identity, "DotKt.Private.Stdlib")) continue;

            var path = winner.GetMetadata("FullPath");
            using var pe = new PEReader(File.OpenRead(path));
            var metadata = pe.GetMetadataReader();
            var name = metadata.GetString(metadata.GetAssemblyDefinition().Name);
            var module = metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
            if (Matches(name, "DotKt.Private.Stdlib"))
            {
                if (!compile || module != pair.Reference) return Fail($"{role} selected {path}");
                var pathComparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (!string.Equals(path, privatePath, pathComparison) && ReadLinkPair(path) != pair)
                    return Fail($"{role} selected {path}, whose .links header differs from the SDK's private stdlib");
                sawPrivate = true;
            }
            else if (Matches(name, "DotKt.Stdlib"))
            {
                var package = Matches(winner.GetMetadata("NuGetPackageId"), "DotKt.Stdlib")
                    ? winner.GetMetadata("NuGetPackageVersion") : "";
                if (module != pair.Runtime || (package.Length != 0 && !Matches(package, SdkVersion)))
                    return Fail($"{role} selected {name}{(package.Length == 0 ? "" : " " + package)} at {path}");
                sawRuntime = true;
            }
            else return Fail($"{role} selected {name} at {path} instead of {identity}");
        }
        // A plugin can deliberately leave deployment to its host. Compile still needs both images.
        if (!compile) return true;
        if (!sawPrivate) return Fail("missing the private stdlib reference");
        return sawRuntime || Fail("missing DotKt.Stdlib in compile assets");
    }

    bool Fail(string detail)
    {
        Log.LogError(null, "DOTKTSDK004", null, BuildEngine.ProjectFileOfTaskNode, 0, 0, 0, 0,
            $"DotKt.Sdk {SdkVersion} ({TargetFramework}): {detail}. Align DotKt.Toolchain and DotKt.Stdlib with the SDK, remove conflicting references and restore.");
        return false;
    }
}
