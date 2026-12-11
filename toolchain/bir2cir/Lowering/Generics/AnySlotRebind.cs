using System.Collections.Generic;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// INHERITED kotlin.Any universal-method rebind for REFERENCE types (issue #96) — the reference-type sibling of
// EnumMemberBinding (which closes the same gap for value-type enums).
//
// A user reference `class`/`interface` receiver that does NOT declare its own `toString`/`hashCode`/`equals` INHERITS
// them from `kotlin.Any` (== System.Object). kotc emits a plain `callInstance ownerType=<UserType> method=hashCode
// anySlot:true` (the fake override is a member of the receiver's static type, so that type IS the owner), and
// ObjectSlotRename renames it to the BCL slot (`hashCode`->GetHashCode / `toString`->ToString / `equals`->Equals). But
// <UserType> declares no such slot and its `base` is the IMPLICIT kotlin.Any (the field is absent — and an interface
// never has a base), so the call names a member no MethodDef provides: the owner neither declares the slot nor
// inherits it from an external base. The `(x as Any).hashCode()` form works only because kotc keeps the kotlin.Any
// owner and MemberCallSubstitution substitutes it to System.Object; a bare user-type receiver never reaches that
// substitution.
//
// Rebind such a CALL to an `objMethod` (a box-free `callvirt instance object::Slot`, i.e. virtual dispatch to the
// receiver's runtime type) — the exact shape EmitObjMethod services and always-correct Kotlin semantics for a
// reference receiver. Bound-delegate nodes are produced later and do not pass through this source owner.
// Only kotc's `anySlot` fact (the frontend's override ancestry to kotlin.Any) classifies a call, and only the
// `objectOverride` fact makes a declaration the type's slot; a member merely spelled `GetHashCode`/`ToString`/`Equals`
// is an ordinary member and keeps its own selected declaration.
//
// The local path fires only where the owner is a locally-declared reference type whose own declarations AND base chain
// (a local base that declares the override, or ANY external/.NET base, which provides the inherited slot) provide no
// such slot. A type declaring its own override (`Box.toString`) keeps its direct call/reference; a `super.M()` remains
// nonvirtual; a retained Kotlin Any-slot fact also lets an inherited fake declaration bind to its actual Object root.
// An interface receiver always rebinds (an interface never has a base): `callvirt object::Slot` is virtual dispatch to
// the runtime type, exactly what the Kotlin call means. An imported existential carrier likewise does not own the
// Object virtual slot: use the carried Any fact and the reference ABI, not the carrier's name or members.
static partial class AnySlotRebind
{
    internal static bool HasObjectSlotArity(string slot, int argumentCount)
        => argumentCount == (slot == "Equals" ? 1 : 0);

    public readonly struct TypeInfo
    {
        public TypeInfo(HashSet<string> declaredSlots, string baseName) { DeclaredSlots = declaredSlots; BaseName = baseName; }
        public HashSet<string> DeclaredSlots { get; }   // the universal slots this type DECLARES (BCL-spelled)
        public string BaseName { get; }                 // the base's bare FQN name; null == the implicit kotlin.Any
    }

    // A type declares an Object slot only through the explicit Kotlin override fact. A same-spelled
    // ordinary member (`fun ToString()`, `fun GetHashCode()`) is not that slot and must not shadow it.
    // Enums belong to EnumMemberBinding, not this reference table.
    public static Dictionary<string, TypeInfo> CollectLocalTypes(IEnumerable<BirFileDeclaration> roots)
    {
        var result = new Dictionary<string, TypeInfo>(System.StringComparer.Ordinal);
        foreach (var file in roots)
            foreach (var type in file.Types.OrEmpty())
            {
                if (type.Kind.OrDefault() is not ("class" or "interface") || !type.Name.HasValue) continue;
                var slots = new HashSet<string>(System.StringComparer.Ordinal);
                foreach (var method in type.Methods.OrEmpty())
                    if (method.ObjectOverride.OrDefault()) slots.Add(ObjectSlotRename.SlotOf(method.Name.OrDefault()));
                result[type.Name.Value] = new TypeInfo(slots, (type.Base.OrDefault() as TypeNode.Fqn)?.Name);
            }
        return result;
    }

    // Unbound method-reference lifts carry the selected Any slot without a virtual flag.
    internal static bool IsVirtualToString(BirCallInstance call) =>
        IsVirtualToString(call.Tag, call.Method.OrDefault(), call.AnySlot.OrDefault(),
            call.Virtual.HasValue ? call.Virtual.Value : null, call.Super.OrDefault());

    internal static bool IsVirtualToString(string kind, string method, bool anySlot, bool? virtualCall, bool superCall) =>
        kind == "callInstance" && method == "ToString" && anySlot && virtualCall != false && !superCall;

    // A local type RESOLVES the slot (leave the call alone) iff it or a local ancestor declares the override, or its
    // chain reaches an EXTERNAL base (a non-local `base`, incl. a `.NET` base) that provides the inherited slot. A chain
    // terminating at the implicit kotlin.Any (`base` absent -> null, ALWAYS for an interface) with no declaration does
    // NOT resolve -> rebind to the Object slot. (A super-interface abstract redeclaration is not walked: the rebind is
    // dispatch-equivalent — both callvirt the runtime type's slot.)
    static bool ResolvesSlot(Dictionary<string, TypeInfo> types, string typeName, string slot)
    {
        var seen = new HashSet<string>(System.StringComparer.Ordinal);
        var cur = typeName;
        while (cur != null && seen.Add(cur))
        {
            if (!types.TryGetValue(cur, out var info)) return true;    // external/BCL base -> it provides the slot
            if (info.DeclaredSlots.Contains(slot)) return true;
            cur = info.BaseName;
        }
        return false;                                                  // terminated at kotlin.Any (or a cycle) -> unresolved
    }

}
