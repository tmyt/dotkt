using System.Linq;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;

// A BIR member call keeps the callee declaration's return type vocabulary. For `AtomicRef<Any>.value`, for example,
// that is `tv{scope:type,0}` plus the constructed owner `AtomicRef<Any>`. Once bir2cir has resolved the exact declaring
// owner, substitute the owner's actual arguments into the result. Leaving the callee-relative tv for ilemit makes it
// bind to the caller class's unrelated `!0` (or object fallback), producing invalid casts and signatures.
static partial class ConstructedMemberReturnSubstitution
{
    /// <summary>Close receiver-relative result slots in one newly synthesized executable graph.</summary>
    public static T ApplyMaterialized<T>(T root) where T : JsonNode
    {
        Walk(root);
        return root;
    }

    // Late inherited-owner binding closes results on the work item whose physical owner changes. Early source-owner
    // projection leaves this to the owning module pass after inner application arguments have their physical declaration order.
    internal static void ApplyCall(JsonObject obj)
    {
        var kind = Str(obj["k"]);
        var owner = kind switch {
            "callInstance" => obj["target"]?["ownerType"],
            "clrInstance" or "clrGenericInstance" or "clrPropGet" => obj["type"],
            _ => null,
        };
        if (TypeJson.Read(owner) is not TypeNode.Fqn { Args: { } args }) return;
        var changed = RewriteSlot(obj, "ret", args) | RewriteSlot(obj, "dynRet", args);
        if (changed) NodeType.DropStampIfStale(obj);
    }

    internal static void ApplyCall(BirCallInstance call)
        => ApplySourceCall(call);

    static void Walk(JsonNode node)
    {
        switch (node)
        {
            case JsonObject obj:
                ApplyCall(obj);
                foreach (var value in obj.Select(kv => kv.Value).ToList()) if (value != null) Walk(value);
                break;
            case JsonArray arr:
                foreach (var value in arr) if (value != null) Walk(value);
                break;
        }
    }

    // TRUE when the slot was actually rewritten — the caller owns the §2.7 `sty` consequence of that.
    static bool RewriteSlot(JsonObject obj, string key, TypeNode[] args)
    {
        if (TypeJson.Read(obj[key]) is not TypeNode type) return false;
        // kotc's `sty` is the frontend-resolved CALL-SITE result. When the result slot is exactly that shape, every
        // tv in it already belongs to the caller's frame; substituting it through the callee owner would apply the
        // construction twice (`Iterator<Entry<K,V>>.next()` -> `Entry<Entry<K,V>,V>`). A callee-relative result is
        // distinguishable at the slot boundary without inventing another tv scope: it differs from the exact stamp
        // (`AtomicRef<Any>.value`: ret=!0, sty=String), so only that form is substituted. A bir2cir producer that
        // authors an already-closed result must carry the same exact stamp; equality then keeps that call stable
        // across source admission and later construction-boundary normalization.
        if (!TryCloseResult(type, TypeJson.Read(obj["sty"]), args, out var closed)) return false;
        obj[key] = TypeJson.Write(closed);
        return true;
    }

    static bool TryCloseResult(TypeNode type, TypeNode stamp, TypeNode[] args, out TypeNode closed)
    {
        closed = type;
        if (type.Equals(stamp) || args.Length == 0 || type is TypeNode.Fqn { Args: null } || !HasOwnerArgument(type, args))
            return false;
        closed = TypedExecutableFrames.SubstituteType(type, [], 0, args, typeScope: true);
        return true;
    }

    static bool HasOwnerArgument(TypeNode type, TypeNode[] args)
    {
        var fromOwner = false;
        BirGraphNameFields.VisitTypeNodes(type, node => {
            if (node is TypeNode.Tv { Scope: "type" } tv && (uint)tv.I < (uint)args.Length && args[tv.I] != null)
                fromOwner = true;
        });
        return fromOwner;
    }

    static string Str(JsonNode n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}
