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

    static SdkAssemblyOptions.ManagedResource ResolveResource(ITaskItem item)
    {
        if (item.GetMetadata("WithCulture").Equals("true", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"DotKt: culture-specific EmbeddedResource '{item.ItemSpec}' is not supported (WithCulture=true).");

        var output = item.GetMetadata("OutputResource");
        var name = item.GetMetadata("LogicalName");
        if (name.Length == 0)
        {
            name = item.GetMetadata("ManifestResourceName");
            if (name.Length == 0)
                throw new InvalidDataException($"DotKt: no resolved manifest resource name for '{item.ItemSpec}'.");
            // CoreResGen uses the SDK's resolved name as the stem of the compiled resource.
            if (output.Length != 0) name += ".resources";
        }
        return new(name, output.Length == 0 ? item.GetMetadata("FullPath") : Path.GetFullPath(output),
            !item.GetMetadata("Access").Equals("private", StringComparison.OrdinalIgnoreCase));
    }

    public override bool Execute()
    {
        try
        {
            var resources = EmbeddedResources.Select(ResolveResource).OrderBy(r => r.Name, StringComparer.Ordinal).ToArray();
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
