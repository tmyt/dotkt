using System.Reflection;

// This state belongs to the module using the snapshot, never to the shared
// metadata snapshot: two outputs can have different CLR friend permissions.
sealed partial class ReferenceMetadataIndex
{
    internal string OutputAssemblyName { get; set; }
    readonly Dictionary<Assembly, bool> _friends = new();

    internal bool ConstructorAccessible(ConstructorInfo ctor) =>
        ctor.IsPublic || ctor.IsAssembly && GrantsInternals(ctor.Module.Assembly);

    // The Kotlin frontend already selected the declaration. CLR friendship
    // is an additional permission of the exact assembly, not a source import.
    internal bool GrantsInternals(Assembly producer)
    {
        if (string.IsNullOrEmpty(OutputAssemblyName)) return false;
        if (_friends.TryGetValue(producer, out var granted)) return granted;
        var marker = CoreType("System.Runtime.CompilerServices.InternalsVisibleToAttribute");
        return _friends[producer] = marker != null && producer.GetCustomAttributesData().Any(attribute =>
            attribute.AttributeType == marker && attribute.ConstructorArguments is [{ Value: string identity }]
            && MatchesOutput(identity));
    }

    bool MatchesOutput(string identity)
    {
        // DotKt currently emits unsigned assemblies. A public-key-qualified
        // grant is never satisfied by just the simple name.
        var name = new AssemblyName(identity);
        return string.Equals(name.Name, OutputAssemblyName, StringComparison.OrdinalIgnoreCase)
            && name.GetPublicKeyToken() is not { Length: > 0 }
            && name.Version == null && name.CultureName == null;
    }
}
