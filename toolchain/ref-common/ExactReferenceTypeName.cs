#nullable enable
using System.Reflection;
using ReflectionTypeName = System.Reflection.Metadata.TypeName;

namespace DotKt.Toolchain;

internal static class ExactReferenceTypeName
{
    internal static Type? Find(Assembly assembly, string name)
    {
        if (name.Length == 0 || (!char.IsWhiteSpace(name[0]) && !char.IsWhiteSpace(name[^1]))
            || (ReflectionTypeName.TryParse(name, out var display) && (!display.IsSimple || display.AssemblyName != null)))
            return assembly.GetType(name, throwOnError: false, ignoreCase: false);

        // The reflection display-name parser can trim whitespace. Read the TypeDef names
        // directly instead of letting an unrelated definition with the trimmed name match.
        var local = Loadable(assembly.GetTypes).SingleOrDefault(type => MetadataName(type) == name);
        if (local != null) return local;

        // Walk the actual forwarded roots and their nested rows. Splitting the requested
        // name on '+' would confuse an escaped identifier character with a nesting boundary.
        return Loadable(assembly.GetForwardedTypes).Where(type => !type.IsNested)
            .Select(type => FindInHierarchy(type, name)).OfType<Type>().SingleOrDefault();
    }

    static Type? FindInHierarchy(Type type, string name)
    {
        var physical = MetadataName(type);
        if (name == physical) return type;
        if (!name.StartsWith(physical + "+", StringComparison.Ordinal)) return null;
        return type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)
            .Select(nested => FindInHierarchy(nested, name)).OfType<Type>().SingleOrDefault();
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
