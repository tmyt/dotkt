using DotKt.Build;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

internal static class CallbackCaches
{
    internal static async Task Check(CompilerSession compiler, string path)
    {
        string original = File.ReadAllText(path);
        string Source(string? suffix) => original + "\n" + $$"""
            @androidx.compose.runtime.Composable
            private fun keptContent(content: @androidx.compose.runtime.Composable () -> Unit) { content() }

            @androidx.compose.runtime.Composable
            private fun extraContent(content: @androidx.compose.runtime.Composable () -> Unit) { content() }

            @androidx.compose.runtime.Composable
            fun cachedCallbacks() {
                keptContent { println("kept") }
                {{(suffix == null ? "" : $"extraContent {{ println(\"{suffix}\") }}")}}
            }
            """ + "\n";

        long revision = 1;
        async Task<CompilationArtifacts> Compile(string? suffix)
        {
            File.WriteAllText(path, Source(suffix));
            var output = await compiler.CompileAsync(compiler.Capture(revision++));
            return output.Artifacts ?? throw new InvalidOperationException(string.Join('\n', output.Diagnostics));
        }

        try
        {
            using var baseline = await Compile(null);
            using var edits = new EditSession(baseline.AssemblyPath, baseline.Image);
            using var image = new PEReader(File.OpenRead(baseline.AssemblyPath));
            var metadata = image.GetMetadataReader();
            using var stream = File.OpenRead(baseline.AssemblyPath);
            var app = new AssemblyLoadContext(nameof(CallbackCaches), isCollectible: false).LoadFromStream(stream);
            var module = app.ManifestModule;
            int getter = baseline.Image.Definitions.Single(p => p.Key.Role == "cache-getter" &&
                p.Key.Document == path.Replace(Path.DirectorySeparatorChar, '/')).Value;
            var oldGetter = module.ResolveMethod(getter)!;
            var owner = metadata.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.EntityHandle(getter)).GetDeclaringType();
            int singleton = baseline.Image.SingletonFields.Single(token =>
                metadata.GetFieldDefinition((FieldDefinitionHandle)MetadataTokens.EntityHandle(token)).GetDeclaringType() == owner);
            object instance = module.ResolveField(singleton)!.GetValue(null)!;
            object cached = oldGetter.Invoke(instance, [])!;
            Require(cached != null, "The existing cache did not produce a delegate.");
            int liveMethods = metadata.MethodDefinitions.Count;
            var acknowledged = baseline.Image;
            var priorGetters = new List<MethodBase>();

            async Task<object?> Save(string? suffix)
            {
                using var output = await Compile(suffix);
                var match = acknowledged.Match(output.Image, out var reason) ?? throw new InvalidOperationException(reason);
                var prepared = edits.Prepare(output.AssemblyPath, output.Image);
                if (prepared is not PendingUpdate update) throw new InvalidOperationException(prepared.ToString());
                int newGetter = 0;
                using var delta = MetadataReaderProvider.FromMetadataImage(update.Metadata);
                var reader = delta.GetMetadataReader();
                if (suffix != null)
                {
                    var storage = match.GeneratedStorage.Single();
                    Require(match.ReboundUses.Any(use => use.Definition == storage.Key) &&
                        match.ReboundUses.Any(use => use.Body == storage.Key && use.Definition == storage.Value),
                        "The fresh cache is not linked through its creator, getter and field.");
                    Require(reader.TypeDefinitions.Count == 0 && reader.FieldDefinitions.Count == 1 &&
                        reader.PropertyDefinitions.Count == 1,
                        "Expected a fresh field/property on the existing owner.");
                    var addedMethods = match.AddedDefinitions.Where(t => MetadataTokens.EntityHandle(t).Kind ==
                        HandleKind.MethodDefinition).Order().ToArray();
                    newGetter = MetadataTokens.GetToken(MetadataTokens.MethodDefinitionHandle(
                        liveMethods + Array.IndexOf(addedMethods, storage.Key) + 1));
                }
                liveMethods = reader.GetEditAndContinueMapEntries().Where(h => h.Kind == HandleKind.MethodDefinition)
                    .Select(MetadataTokens.GetRowNumber).Append(liveMethods).Max();
                MetadataUpdater.ApplyUpdate(app, update.Metadata.AsSpan(), update.IL.AsSpan(), []);
                edits.Complete(update, applied: true);
                acknowledged = output.Image;
                Require(ReferenceEquals(cached, oldGetter.Invoke(instance, [])), "A live cache was reinitialized.");
                if (newGetter == 0) return null;
                var fresh = module.ResolveMethod(newGetter)!;
                Require(priorGetters.All(m => m.MetadataToken != newGetter), "A removed cache getter's live slot was reused.");
                priorGetters.Add(fresh);
                object value = fresh.Invoke(instance, [])!;
                Require(value != null && !ReferenceEquals(value, cached) && ReferenceEquals(value, fresh.Invoke(instance, [])),
                    "The fresh cache did not initialize and retain its own delegate.");
                return value;
            }

            var extra = await Save("extra");
            await Save(null);
            var readded = await Save("readded");
            Require(!ReferenceEquals(extra, readded) && ReferenceEquals(extra, priorGetters[0].Invoke(instance, [])),
                "Re-adding a cache replaced its old storage.");
        }
        finally { File.WriteAllText(path, original); }

        Console.WriteLine("Existing generated singleton: cache addition, retirement and re-addition: PASS");
    }

    static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
