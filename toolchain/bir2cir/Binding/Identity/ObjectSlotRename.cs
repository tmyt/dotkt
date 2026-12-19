using System;
using System.Collections.Generic;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// OBJECT-SLOT RENAME (#73 M5): restore the System.Object BCL slot spellings that kotc stopped emitting. kotc is now
// .NET-agnostic about the three universal `kotlin.Any` methods — it emits the KOTLIN names (`toString`/`hashCode`/
// `equals`) plus pure-Kotlin FACTS: `objectOverride:true` on a method DECLARATION that overrides one of them, and
// `anySlot:true` on a CALL node (callInstance/callStatic/newBoundClrDelegate/newBoundDelegate) whose callee is such an
// override. bir2cir maps the Kotlin name -> the CLR Object slot: toString->ToString, hashCode->GetHashCode,
// equals->Equals. (ilemit's EmitObjMethod keys on the BCL spelling, so the objMethod/call `method` must carry it; the
// decl `name` carries it as the CLR method's own name. The overridden System.Object slot is never derived from that
// name: ClrMemberResolution binds the exact `clrOverrideRef` from the declaration's override edge to kotlin.Any.)
//
// Runs at representation entry: before source helper recognition in Program, and through MaterializedBirPayload for
// opaque inline/default BIR before that payload is rewritten or inserted. It is UNCONDITIONAL (ref + rt + app). The ref.dll's
// declarations (kotlin.Any itself, String.toString, every stdlib Any override) and the emitted-name-keyed member index
// must use one canonical BCL slot spelling in every build; skipping the ref build would make downstream binders index
// a different contract. Placing it first means every subsequent pass (FaithfulHintRecognition's collection-`ToString`
// recognition, EnumMemberBinding, MemberStrip's bound-stub match, NetInteropBinding, DeclarationRename, ilemit) sees
// that canonical physical spelling.
static partial class ObjectSlotRename
{
    static readonly Dictionary<string, string> Slot = new(StringComparer.Ordinal)
    {
        ["toString"] = "ToString",
        ["hashCode"] = "GetHashCode",
        ["equals"] = "Equals",
    };

    public static BirGraphValue Apply(BirGraphValue root)
    {
        Rename(root);
        return KotlinEqualityLowering.Apply(root, preserveSuperIntent: true);
    }

    static void Rename(BirGraphValue node)
    {
        if (node is IBirExecutablePayload) return;
        void Call(string kind, OptionalField<string> method, Action<OptionalField<string>> writeMethod,
            Action clearAnySlot, string owner = null, bool? virtualCall = null, bool superCall = false)
        {
            var renamed = RenameField(method);
            writeMethod(renamed);
            if (!RetainAnySlot(kind, renamed.OrDefault(),
                AnySlotRebind.IsVirtualToString(kind, renamed.OrDefault(), true, virtualCall, superCall), owner))
                clearAnySlot();
        }
        switch (node)
        {
            case BirCallInstance value when value.AnySlot.OrDefault():
                Call(value.Tag, value.Method, next => value.Method = next,
                    () => value.Target = value.Target.ConsumeObjectSlot(),
                    value.OwnerType.OrDefault() is TypeNode.Fqn owner && BirTypeLowering.UsesCompilerVocabulary(owner)
                        ? owner.Name : null,
                    value.Virtual.HasValue ? value.Virtual.Value : null, value.Super.OrDefault());
                break;
            case BirCallStatic value when value.AnySlot.OrDefault():
                Call(value.Tag, value.Method, next => value.Method = next,
                    () => value.Target = value.Target.ConsumeObjectSlot());
                break;
            case BirNewBoundDelegate value when value.AnySlot.OrDefault():
                Call(value.Tag, value.Method, next => value.Method = next,
                    () => value.AnySlot = default);
                break;
            case BirObjectMethod value:
                if (value.AnySlot.OrDefault())
                    Call(value.Tag, value.Method, next => value.Method = next, () => value.AnySlot = default);
                else value.Method = RenameField(value.Method);
                break;
            case BirFunctionDeclaration value when value.ObjectOverride.OrDefault():
                value.Name = RenameField(value.Name);
                break;
        }
        node.VisitChildren(Rename);
    }

    static bool RetainAnySlot(string kind, string method, bool virtualToString, string owner) =>
        method is "Equals" or "GetHashCode" || virtualToString
        || kind == "callInstance" && AliasHelperHoist.UsesNativeArrayObjectSlot(owner, true);

    // The fact (`anySlot`/`objectOverride`, or the objMethod node itself) selects a member of kotlin.Any.
    // kotlin.Any declares exactly these three members, so decoding the selected member's Kotlin name (or
    // its already canonical slot name) is an exact mapping. A fact-bearing node naming anything else is
    // broken linkage, never an ordinary member that passes through.
    internal static string SlotOf(string name) =>
        name != null && Slot.TryGetValue(name, out var slot) ? slot
        : name is "ToString" or "GetHashCode" or "Equals" ? name
        : throw new InvalidOperationException($"bir2cir: Any-slot fact names '{name ?? "<missing>"}', which is not a kotlin.Any member");

    static OptionalField<string> RenameField(OptionalField<string> value) =>
        OptionalField<string>.Of(SlotOf(value.OrDefault()));
}
