using System;
using System.Text.Json.Nodes;

// Kotlin property accessor identity is an explicit BIR fact.  This is the sole forward projection from that
// identity to the preferred CLR accessor spelling. No caller may parse
// the resulting method name to recover the property or accessor role.
static partial class KotlinPropertyAccessors
{

    // A declaration synthesized solely to carry a CLR MethodImpl is not a Kotlin declaration candidate. MethodImpl
    // descriptors may also live directly on a source accessor when only its physical name differs from an external
    // property slot, so descriptor presence alone cannot distinguish the two roles.
    internal const string PhysicalSlotBridgeKey = "physicalSlotBridge";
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

    // A MethodImpl bridge is a resolved CLR implementation detail, not another Kotlin declaration that a frontend-
    // selected property call may bind to.  It deliberately carries the source identity for MethodSemantics and
    // round-trip metadata, so every source-declaration index must exclude it by this explicit physical-role fact.
    internal static bool IsPhysicalSlotBridge(JsonObject declaration) =>
        IsPhysicalSlotBridge(declaration[PhysicalSlotBridgeKey] is JsonValue value
        && value.TryGetValue<bool>(out var physicalSlotBridge)
        && physicalSlotBridge);

    internal static bool IsPhysicalSlotBridge(bool physicalSlotBridge) => physicalSlotBridge;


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
