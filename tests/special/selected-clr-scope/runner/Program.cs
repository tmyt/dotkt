using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;

using (var pe = new PEReader(File.OpenRead(args[0])))
{
    var metadata = pe.GetMetadataReader();
    var expected = new HashSet<string>(["Node", "Slot`1", "IValue", "CallablesKt", "Factory", "Callback", "Mode", "Authored`2", "Payload", "SuspendReceiver", "ForeignSuspendReceiver"]);
    foreach (var handle in metadata.TypeReferences)
    {
        var type = metadata.GetTypeReference(handle);
        if (metadata.GetString(type.Namespace) != "ScopeCase")
            continue;
        var name = metadata.GetString(type.Name);
        var assembly = name switch
        {
            "CallablesKt" or "Authored`2" or "Authored$star" or "Payload" or "SuspendReceiver" => "ScopeLibrary",
            "ForeignSuspendReceiver" => "ScopeShadow",
            _ => "ScopePublic",
        };
        if (type.ResolutionScope.Kind != HandleKind.AssemblyReference ||
            metadata.GetString(metadata.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope).Name) != assembly)
            throw new InvalidOperationException($"Wrong assembly scope for {name}");
        expected.Remove(name);
    }
    if (expected.Count != 0)
        throw new InvalidOperationException($"Missing TypeRefs: {string.Join(", ", expected)}");
}

var loader = AssemblyLoadContext.Default;
foreach (var dependency in args.Skip(1))
    loader.LoadFromAssemblyPath(dependency);
var main = loader.LoadFromAssemblyPath(args[0]).EntryPoint!;
main.Invoke(null, main.GetParameters().Length == 0 ? null : [Array.Empty<string>()]);
