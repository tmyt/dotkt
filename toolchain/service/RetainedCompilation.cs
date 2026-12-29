using System.Collections.Immutable;

namespace DotKt.Build;

// Keep one private copy of the published outputs, never a caller's writable
// lease, BIR, compiler objects, or an absolute-path output receipt.
internal sealed record RetainedCompilation(string Directory, SourceRevision Revision, EditImage Image,
    ImmutableArray<CompilationDiagnostic> Diagnostics, ImmutableArray<string> Outputs)
{
    internal static ImmutableArray<string> Inventory(string root, string assemblyName, BackendModuleRequest module)
    {
        var outputs = ImmutableArray.CreateBuilder<string>();
        Add(Path.Combine(module.OutputDirectory, assemblyName + ".dll"));
        Add(module.ReferenceAssemblyPath);
        Add(module.PortablePdbPath);
        if (module.CirExportDirectory is { } cir && System.IO.Directory.Exists(cir))
            foreach (var output in System.IO.Directory.EnumerateFiles(cir).Order(StringComparer.Ordinal))
                Add(output);
        return outputs.ToImmutable();

        void Add(string? path)
        {
            if (path == null) return;
            var relative = Path.GetRelativePath(root, path);
            if (Path.IsPathRooted(relative) || relative == ".." ||
                relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                throw new IOException("Compilation outputs are not contained by the request directory.");
            outputs.Add(relative);
        }
    }

    internal static void Copy(string source, string destination, ImmutableArray<string> outputs,
        CancellationToken cancellation)
    {
        foreach (var output in outputs)
        {
            cancellation.ThrowIfCancellationRequested();
            var target = Path.Combine(destination, output);
            System.IO.Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(Path.Combine(source, output), target);
        }
    }
}
