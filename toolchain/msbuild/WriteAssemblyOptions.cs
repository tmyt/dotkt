using System.Text;
using System.Text.Json;
using Microsoft.Build.Framework;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace DotKt.Build;

// Transport SDK-selected physical facts, not source fragments or Kotlin semantics. In particular, passing an
// ITaskItem[] preserves empty strings and punctuation without reinterpreting them as MSBuild item separators.
public sealed class WriteAssemblyOptions : Microsoft.Build.Utilities.Task
{
    [Required] public string OutputFile { get; set; } = "";
    [Required] public string OutputFileName { get; set; } = "";
    [Required] public string OutputType { get; set; } = "";
    public bool Deterministic { get; set; }
    public bool JitDebugging { get; set; }
    public string ReferenceAssembly { get; set; } = "";
    public string PortablePdb { get; set; } = "";
    public bool NoWin32Manifest { get; set; }
    public string Win32Manifest { get; set; } = "";
    public string Win32Resource { get; set; } = "";
    public string ApplicationIcon { get; set; } = "";
    public ITaskItem[] Attributes { get; set; } = [];
    public ITaskItem[] EmbeddedResources { get; set; } = [];
    [Output] public string[] ResourceInputs { get; private set; } = [];

    static SdkAssemblyOptions.ManagedResource? ResolveResource(ITaskItem item)
    {
        if (item.GetMetadata("WithCulture").Equals("true", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"DotKt: culture-specific EmbeddedResource '{item.ItemSpec}' is not supported (WithCulture=true).");

        // Match the SDK's compile inputs: only Resx items use generated payloads. A disabled
        // generator can supply a precompiled resource, but never embed the source XML instead.
        var resx = item.GetMetadata("Type").Equals("Resx", StringComparison.OrdinalIgnoreCase);
        var path = resx ? item.GetMetadata("OutputResource") : item.GetMetadata("FullPath");
        var precompiled = resx && item.GetMetadata("GenerateResource").Equals("false", StringComparison.OrdinalIgnoreCase);
        if (resx && path.Length == 0)
        {
            if (precompiled) return null;
            throw new InvalidDataException($"DotKt: EmbeddedResource '{item.ItemSpec}' has no compiled OutputResource.");
        }

        var name = item.GetMetadata("LogicalName");
        if (name.Length == 0)
        {
            name = item.GetMetadata("ManifestResourceName");
            if (name.Length == 0)
                throw new InvalidDataException($"DotKt: no resolved manifest resource name for '{item.ItemSpec}'.");
            // CoreResGen uses the SDK's resolved name as the stem of the compiled resource.
            if (resx && !precompiled) name += ".resources";
        }
        if (name == DotKt.Bir.CompilerResources.KotlinMetadata)
            throw new InvalidDataException($"DotKt: managed resource name '{name}' is reserved by the compiler.");
        var access = item.GetMetadata("Access");
        var isPublic = access.Length == 0 || access.Equals("public", StringComparison.OrdinalIgnoreCase);
        if (!isPublic && !access.Equals("private", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"DotKt: EmbeddedResource '{item.ItemSpec}' Access must be public or private.");
        return new(name, Path.GetFullPath(path), isPublic);
    }

    public override bool Execute()
    {
        try
        {
            var resources = EmbeddedResources.Select(ResolveResource).OfType<SdkAssemblyOptions.ManagedResource>()
                .OrderBy(r => r.Name, StringComparer.Ordinal).ToArray();
            for (int i = 1; i < resources.Length; i++)
                if (resources[i].Name == resources[i - 1].Name)
                    throw new InvalidDataException($"DotKt: duplicate manifest resource name '{resources[i].Name}'.");
            ResourceInputs = resources.Select(r => r.Path).ToArray();
            var json = JsonSerializer.Serialize(new
            {
                outputFileName = OutputFileName, outputType = OutputType, deterministic = Deterministic, jitDebugging = JitDebugging,
                referenceAssembly = ReferenceAssembly, portablePdb = PortablePdb,
                noWin32Manifest = NoWin32Manifest,
                // Track the generators actually loaded by this MSBuild host, not a potentially absent compiler path.
                resourceGenerator = new { core = typeof(Compilation).Module.ModuleVersionId,
                    language = typeof(CSharpCompilation).Module.ModuleVersionId },
                win32Manifest = Win32Manifest, win32Resource = Win32Resource, applicationIcon = ApplicationIcon,
                managedResources = resources,
                attributes = Attributes.Select(a => new
                {
                    type = a.ItemSpec, value = a.GetMetadata("_Parameter1"),
                    isLiteral = a.GetMetadata("_Parameter1_IsLiteral"), typeName = a.GetMetadata("_Parameter1_TypeName")
                })
            });
            if (!File.Exists(OutputFile) || File.ReadAllText(OutputFile) != json)
                File.WriteAllText(OutputFile, json, new UTF8Encoding(false));
            return true;
        }
        catch (Exception ex)
        {
            Log.LogErrorFromException(ex, showStackTrace: false);
            return false;
        }
    }
}
