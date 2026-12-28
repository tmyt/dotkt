using System;

// Kotlin property accessor identity is an explicit BIR fact.  This is the sole forward projection from that
// identity to the preferred CLR accessor spelling. No caller may parse
// the resulting method name to recover the property or accessor role.
static partial class KotlinPropertyAccessors
{

    internal static string PhysicalName(string sourceName, string kind) => kind switch
    {
        "get" => "get_" + sourceName,
        "set" => "set_" + sourceName,
        _ => throw new InvalidOperationException($"invalid Kotlin property accessor role '{kind}'"),
    };

    internal static bool HasIdentity(string sourceName, string kind)
    {
        if (sourceName == null && kind == null) return false;
        if (sourceName == null || kind is not ("get" or "set"))
            throw new InvalidOperationException("incomplete Kotlin property accessor identity");
        return true;
    }

    internal static bool IsCall(string preservedName, string preservedKind, string method, string prop,
        string sourceName, string kind) => preservedName == sourceName && preservedKind == kind
        || method == sourceName && prop == kind;

    internal static bool TryCallIdentity(string preservedName, string preservedKind, string method, string prop,
        out string sourceName, out string kind)
    {
        sourceName = preservedName;
        kind = preservedKind;
        if (sourceName != null || kind != null)
        {
            if (sourceName == null || kind is not ("get" or "set"))
                throw new InvalidOperationException("incomplete preserved Kotlin property call identity");
            return true;
        }
        sourceName = method;
        kind = prop;
        if (sourceName != null && kind is "get" or "set") return true;
        sourceName = null;
        kind = null;
        return false;
    }

}
