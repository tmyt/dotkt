using System;
using System.Linq;
using System.Reflection;

namespace DotKt.Toolchain;

// The same physical access test is used when binding the operation and
// when decoding its exact MemberRef against the emitter's target set.
internal static class ClrFriendAccess
{
    internal static bool GrantsInternals(Assembly producer, string output, Func<string, Type> coreType)
    {
        var marker = coreType("System.Runtime.CompilerServices.InternalsVisibleToAttribute");
        return marker != null && producer.GetCustomAttributesData().Any(attribute =>
            attribute.AttributeType == marker && attribute.ConstructorArguments is [{ Value: string identity }]
            && MatchesOutput(identity, output));
    }

    static bool MatchesOutput(string identity, string output)
    {
        // DotKt emits unsigned assemblies; a key-qualified grant never matches.
        var name = new AssemblyName(identity);
        return string.Equals(name.Name, output, StringComparison.OrdinalIgnoreCase)
            && name.GetPublicKeyToken() is not { Length: > 0 }
            && name.Version == null && name.CultureName == null;
    }
}
