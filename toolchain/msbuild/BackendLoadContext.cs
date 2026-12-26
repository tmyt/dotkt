using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace DotKt.Build;

sealed class BackendLoadContext(string lowerPath, string emitPath, string irPath,
    AssemblyDependencyResolver lowerResolver, AssemblyDependencyResolver emitResolver)
    : AssemblyLoadContext("DotKt SDK backend", isCollectible: true)
{
    internal static BackendLoadContext Create(string lower, string emit)
    {
        var lowerPath = Path.GetFullPath(lower);
        var emitPath = Path.GetFullPath(emit);
        var irPath = IrPath(lowerPath);
        if (ModuleId(irPath) != ModuleId(IrPath(emitPath)))
            throw new InvalidDataException("The selected bir2cir and ilemit must ship the same DotKt.Ir.dll.");
        return new(lowerPath, emitPath, irPath, new(lowerPath), new(emitPath));
    }

    protected override Assembly? Load(AssemblyName name)
    {
        if (name.Name == typeof(RunBackend).Assembly.GetName().Name)
            return typeof(RunBackend).Assembly;
        var path = name.Name switch
        {
            "bir2cir" => lowerPath,
            "ilemit" => emitPath,
            "DotKt.Ir" => irPath,
            _ => lowerResolver.ResolveAssemblyToPath(name) ?? emitResolver.ResolveAssemblyToPath(name),
        };
        if (path != null) return ReadAssembly(path);
        // Only the shared runtime comes from outside the selected toolchain and task contract.
        if (!string.IsNullOrEmpty(name.CultureName) ||
            File.Exists(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), name.Name + ".dll"))) return null;
        throw new FileNotFoundException($"Dependency '{name}' is missing from the selected DotKt backend toolchain.");
    }

    internal Assembly ReadAssembly(string path)
    {
        // Read into the collectible context without pinning the output files against an in-repo rebuild.
        using var file = File.OpenRead(path);
        return LoadFromStream(file);
    }

    static string IrPath(string path) => Path.Combine(Path.GetDirectoryName(path)!, "DotKt.Ir.dll");
    static Guid ModuleId(string path)
    {
        using var file = File.OpenRead(path);
        using var image = new PEReader(file);
        var metadata = image.GetMetadataReader();
        return metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
    }
}
