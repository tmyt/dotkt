using System.Security.Cryptography;
using System.Text.Json;

namespace DotKt.Build;

// This session consumes SDK decisions, not project files. Changes to the graph
// or to source inclusion invalidate the plan at the SDK/host boundary.
internal sealed class PlanInputs
{
    readonly string path, hash;
    internal CompilationPlan Plan { get; }

    internal PlanInputs(string path)
    {
        this.path = Path.GetFullPath(path);
        var bytes = File.ReadAllBytes(this.path);
        Plan = JsonSerializer.Deserialize<CompilationPlan>(bytes, JsonSerializerOptions.Web)
            ?? throw new InvalidDataException("Missing DotKt compilation plan.");
        hash = Convert.ToHexString(SHA256.HashData(bytes));
        if (!IsCurrent(default)) throw new IOException("The SDK plan has changed; evaluate the project again.");
        CheckTool(Plan.BackendPath, typeof(HostedBackend));
        CheckTool(Plan.Bir2CirPath, typeof(Bir2Cir));
        CheckTool(Plan.IlEmitPath, typeof(IlEmit));
    }

    static void CheckTool(string path, Type loaded)
    {
        if (Hash(path) != Hash(loaded.Assembly.Location))
            throw new InvalidOperationException("Open the compilation session with the SDK-selected toolchain.");
    }

    static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    // MetadataLoadContext holds open images until the session is retired. Hold
    // our own immutable copies, never lock the outputs of a project being edited.
    // Preserve directory membership (including the target framework family),
    // reference order, and the SDK's explicit stdlib sidecar.
    internal BackendPlan PinReferences(DirectoryInfo root)
    {
        var directories = new Dictionary<string, string>(StringComparer.Ordinal);
        var copies = new Dictionary<string, string>(StringComparer.Ordinal);
        string Pin(string path)
        {
            if (copies.TryGetValue(path, out var saved)) return saved;
            var parent = Path.GetDirectoryName(path)!;
            if (!directories.TryGetValue(parent, out var directory))
            {
                // The reference catalog consumes path components as well as
                // assembly identities (notably the NuGet runtime asset layout).
                // Preserve the logical path without duplicating its selection rule.
                var relative = Path.GetRelativePath(Path.GetPathRoot(parent)!, parent);
                directories[parent] = directory = root.CreateSubdirectory(
                    Path.Combine(directories.Count.ToString(), relative)).FullName;
            }
            string copy = Path.Combine(directory, Path.GetFileName(path));
            using (var input = File.OpenRead(path))
            using (var output = File.Create(copy))
                input.CopyTo(output);
            if (Plan.InputFiles[path].Sha256 != Hash(copy))
                throw new IOException($"Reference changed while opening the compilation session: {path}");
            copies.Add(path, copy);
            if (Plan.InputFiles.ContainsKey(path + ".links")) Pin(path + ".links");
            return copy;
        }
        return Plan.Backend with
        {
            CompileReferences = Plan.Backend.CompileReferences.Select(Pin).ToArray(),
            RuntimeReferences = Plan.Backend.RuntimeReferences.Select(Pin).ToArray(),
        };
    }

    internal bool IsCurrent(CancellationToken cancellation) =>
        File.Exists(path) && Hash(path) == hash && Plan.InputsMatch(cancellation);
}
