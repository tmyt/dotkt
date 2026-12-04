#nullable enable
using System.Reflection;

namespace DotKt.Toolchain;

internal static class ExactReferenceTypeName
{
    internal static Type? Find(Assembly assembly, string name)
    {
        if (name.Length == 0 || !char.IsWhiteSpace(name[0]) && !char.IsWhiteSpace(name[^1]))
            return assembly.GetType(name, throwOnError: false, ignoreCase: false);

        // The reflection display-name parser can trim whitespace. Read the TypeDef names
        // directly instead of letting an unrelated definition with the trimmed name match.
        var local = Loadable(assembly.GetTypes).SingleOrDefault(type => MetadataName(type) == name);
        if (local != null) return local;

        // Forwarding applies to the root TypeDef. Walk its exact nested definitions rather than
        // parsing the full display name again or limiting the search to public nested types.
        var separator = name.IndexOf('+');
        var root = separator < 0 ? name : name[..separator];
        var forwarded = Loadable(assembly.GetForwardedTypes)
            .SingleOrDefault(type => !type.IsNested && MetadataName(type) == root);
        while (forwarded != null && separator >= 0)
        {
            var start = separator + 1;
            separator = name.IndexOf('+', start);
            forwarded = forwarded.GetNestedType(name[start..(separator < 0 ? name.Length : separator)],
                BindingFlags.Public | BindingFlags.NonPublic);
        }
        return forwarded;
    }

    internal static string MetadataName(Type type)
    {
        if (type.DeclaringType != null) return MetadataName(type.DeclaringType) + "+" + type.Name;
        return string.IsNullOrEmpty(type.Namespace) ? type.Name : type.Namespace + "." + type.Name;
    }

    static IEnumerable<Type> Loadable(Func<Type[]> read)
    {
        try { return read(); }
        catch (ReflectionTypeLoadException ex) { return ex.Types.OfType<Type>(); }
    }
}
