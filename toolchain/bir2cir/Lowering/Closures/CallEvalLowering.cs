using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;

// CALL-EVALUATION PLAN LOWERING (BIR `callEval`/`bindRef`/`delegationBindings` -> today's vocabulary).
//
// kotc emits an ORDERED PLAN at every call site whose values can acquire a second reader (docs/bir-cir-spec.md §2.7):
// the receiver, the supplied arguments and the filled defaults, in Kotlin evaluation order, each a BINDING; every
// reader — the call's own slot or a spliced default — is a `bindRef`, a pure READ.
//
// TypedCallEvalLowering consumes plans when their readers are final (normally after inline/default
// expansion, before relocating the arguments for an alias base adapter). The shared materialisation policy
// also serves passes that AUTHOR a plan and lower it on the spot (spec §2.7): the
// suspend lowering's stage-0 operand plan, and MemberCallSubstitution's mapping of a constructor parameter the CLR has
// no slot for. The rules below are the whole answer in every case:
//
//   * a binding with exactly ONE reader is INLINED back into that reader — it was never anything but the expression
//     in its own slot, so the emitted CIR is what it would have been without a plan;
//   * a binding with SEVERAL readers becomes a `var`, so the value is evaluated once and every reader loads it;
//   * a binding NOTHING reads is evaluated as a `var` anyway, because Kotlin evaluates every value the call supplies —
//     unless evaluating it is unobservable (ValueStability.IsDroppable), in which case it is dropped
//     (docs/dotkt-semantics.md §7a);
//   * ORDER is never traded: if any binding becomes a `var`, every earlier non-stable binding becomes one too, or its
//     evaluation would slide behind it. That rule is what the three failed attempts in PR #270 each gave up one of.
//
// It decides NOTHING about storage. A `var` here is a request for a scoped local; whether the coroutine state machine
// can keep it as a MoveNext local or must promote it to an instance field — and whether the CLR admits the type at
// all — is SuspendColdLowering's single decision, ~300 passes later, from liveness. Splitting those two questions is
// the point of the redesign: this pass cannot be pushed into "declining to bind" by a storage answer it never sees.
//
// The plan's own vocabulary must not survive its owner. TypedCallEvalLowering and the remaining plan producers
// enforce their post-conditions; scripts/verify-schema.py enforces the same split structurally.
static partial class CallEvalLowering
{
    // A compiler value binding (including a spliced lambda parameter) is initialized once; unlike a user variable
    // it cannot subsequently acquire a wider value.
    internal const string ValueTemporaryKey = "_callEvalTemporary";

    // Decide which bindings become temporaries without inspecting the physical storage they will use.

    internal static bool[] DecideMaterialisation(string[] ids, string[] kinds, bool[] stable, bool[] drop,
        IReadOnlyDictionary<string, int> reads, Dictionary<string, int> pos, HashSet<string> deferred,
        Func<int, bool> locationHasPinWork, bool[] force = null)
    {
        var n = ids.Length;
        var asVar = new bool[n];
        for (var i = 0; i < n; i++)
            asVar[i] = !drop[i] && kinds[i] != "address" && (reads[ids[i]] == 0
                || !stable[i] && (force != null ? force[i] : reads[ids[i]] != 1 || deferred.Contains(ids[i])));
        // ORDER, rule 1 — INVERSION. Skipped under `force` (see above). An inlined binding is evaluated at its reader's position, and a plan's order is
        // NOT the node's: an omitted default occupies a slot the callee declared, while Kotlin evaluates it after every
        // value the call SUPPLIES, whatever slot that value sits in. So `f(a: Int = d(), y: Int)` called `f(y = p())`
        // plans [y, a] but emits args [a, y]. Where a later binding reads an EARLIER position, the earlier binding must
        // be materialised — moving it ahead of the call, which is ahead of everything.
        if (force == null)
            for (var i = 0; i < n; i++)
            {
                if (stable[i] || drop[i] || asVar[i] || kinds[i] == "address") continue;
                for (var k = i + 1; k < n; k++)
                    if (!stable[k] && !drop[k] && ReadPos(pos, ids[k]) < ReadPos(pos, ids[i])) { asVar[i] = true; break; }
            }
        // ORDER, rule 2 — PREFIX, over PRE-CALL WORK rather than over materialisation. Skipped under `force`, which
        // already encodes it. THE invariant, in one place:
        //
        //     the emitted pre-call statement sequence is ordered by plan position, and a binding that emits ANY
        //     pre-call statement forces every earlier non-stable binding to emit one too.
        //
        // A binding that emits a pre-call statement is evaluated ahead of the call; a binding that is inlined is
        // evaluated at its slot, i.e. during it. So an earlier value left inline would slide behind a later one. This
        // is stated over pre-call WORK, not over `asVar`, because an ADDRESS binding also emits pre-call statements —
        // the pins for the values its location is computed from — and treating those as free was how an address pin
        // came to overtake an earlier inline binding. A STABLE value is exempt by definition: re-reading it cannot
        // observe a different value. An address needs no forcing of its own: its impure operands are already pinned at
        // its position, and what is left in the slot is a pure location expression.
        if (force == null)
        {
            var work = new bool[n];
            for (var i = 0; i < n; i++)
                work[i] = asVar[i] || (kinds[i] == "address" && !drop[i]
                    && locationHasPinWork(i));
            var last = Array.FindLastIndex(work, x => x);
            for (var i = 0; i < last; i++)
                if (!stable[i] && !drop[i] && kinds[i] != "address") asVar[i] = true;
        }

        return asVar;
    }

    static int _planCounter;

    // IDs are private to evaluation plans; materialised locals instead own binding handles.
    internal static string FreshBindingId() => "cir$b" + System.Threading.Interlocked.Increment(ref _planCounter);

    /// Q5 of the four value questions (roster in bir-common/ValueStability.cs) — is this node an LVALUE FORMER, a
    /// shape that DESIGNATES storage without evaluating anything itself? Those are the locations whose operands can
    /// be pinned while the location stays in the slot. Anything else producing an address is a call whose invocation
    /// IS the evaluation, and has to move whole.
    ///
    /// This asks about STORAGE, not about side effects, so its answer is unrelated to the other four questions and
    /// must not be reconciled with them: `arrayGet` is here because `byref(a[i])` names an element slot, even though
    /// the same kind is impure for the suspend lowering's Q3 and not droppable for Q2.
    internal static bool IsLvalueFormer(JsonNode node)
    {
        if (node is not JsonObject o) return false;
        return IsLvalueFormer(Str(o["k"]), Str(o["member"]));
    }

    internal static bool IsLvalueFormer(BirGraphValue node) => IsLvalueFormer(
        (node as BirGraphNode)?.Tag, node switch {
            BirFieldGet field => field.Member.OrDefault(),
            BirPropertyGet property => property.Member.OrDefault(),
            _ => null,
        });

    static bool IsLvalueFormer(string kind, string member) => kind switch
        {
            "local" or "this" or "staticField" or "arrayGet" or "stackGet" or "byrefLoad" => true,
            // A resolved accessor call and a Nullable<T>.Value read are rvalues. A CLR field projected through
            // property syntax remains storage only when resolution has said so explicitly.
            "field" => member != "accessor",
            "clrPropGet" => member == "field",
            _ => false,
        };

    // Does this node's emitter consume `recv` as an ADDRESS rather than as a value? Shared by the suspend operand
    // planner and the physical operand normalizer. A copied native value receiver would make a member write mutate
    // the copy instead of its source location; a generic receiver additionally needs the physical normalizer's exact
    // runtime type-kind split so reference instantiations snapshot their receiver VALUE before later local writes.
    internal static bool ReceiverNeedsAddress(JsonObject o, ValueTypeOracle isValue)
    {
        var k = Str(o["k"]);
        var owner = k switch
        {
            "setField" or "setFieldExpr" => TypeJson.Read(o["ownerType"]),
            "clrPropSet" or "clrInstance" or "clrGenericInstance" => TypeJson.Read(o["type"]),
            _ => null,
        };
        return ReceiverNeedsAddress(k, o["recv"] is JsonObject recv ? NodeType.Stamp(recv) : null,
            owner, isValue);
    }

    internal static bool ReceiverNeedsAddress(BirGraphValue node, ValueTypeOracle isValue)
    {
        IBirExpression receiver = node switch {
            BirObjectMethod value => value.Recv.OrDefault(),
            BirCallInstance value => value.Recv.OrDefault(),
            BirFieldGet value => value.Recv.OrDefault(),
            BirFieldSetExpression value => value.Recv.OrDefault(),
            BirLateinitGet value => value.Recv.OrDefault(),
            BirLateinitIsInitialized value => value.Recv.OrDefault(),
            BirClrEventForwarder value => value.Recv.OrDefault(),
            BirEventGet value => value.Recv.OrDefault(),
            BirEventRaise value => value.Recv.OrDefault(),
            BirNewBoundDelegate value => value.Recv.OrDefault(),
            BirSetField value => value.Recv.OrDefault(),
            BirConstrainedCall value => value.Recv.OrDefault(),
            BirGenericInstance value => value.Recv.OrDefault(),
            BirEventAdd value => value.Recv.OrDefault(),
            BirEventRemove value => value.Recv.OrDefault(),
            BirNativeInstance value => value.Recv.OrDefault(),
            BirNativeStatic value => value.Recv.OrDefault(),
            BirPropertyGet value => value.Recv.OrDefault(),
            BirPropertySet value => value.Recv.OrDefault(),
            BirDelegateInvoke value => value.Recv.OrDefault(),
            BirBoundClrDelegate value => value.Recv.OrDefault(),
            _ => null,
        };
        var owner = node switch {
            BirSetField value => value.OwnerType.OrDefault(),
            BirFieldSetExpression value => value.OwnerType.OrDefault(),
            BirPropertySet value => value.Type.OrDefault(),
            BirNativeInstance value => value.Type.OrDefault(),
            BirGenericInstance value => value.Type.OrDefault(),
            _ => null,
        };
        return ReceiverNeedsAddress((node as BirGraphNode)?.Tag,
            (receiver as BirGraphValue)?.ResultTypeStamp, owner, isValue);
    }

    static bool ReceiverNeedsAddress(string kind, TypeNode receiverStamp, TypeNode owner,
        ValueTypeOracle isValue) => kind == "constrainedCall" || IsTypeVariable(receiverStamp)
        || owner is TypeNode.Fqn named && isValue(named);

    static bool IsTypeVariable(TypeNode type) => type switch {
        TypeNode.Tv => true,
        TypeNode.Oblivious value => IsTypeVariable(value.Of),
        TypeNode.Nullable value => IsTypeVariable(value.Of),
        _ => false,
    };

    /// May this OPERAND of an addressable location stay where it is, or must its value be pinned into a local?
    ///
    /// NOT Q2, though it once shared Q2's implementation and reads like it. Q2 asks whether an evaluation may be
    /// SKIPPED; nothing is skipped here — every operand of a location is evaluated, the only question is whether it
    /// is evaluated in the slot or one statement earlier, out of a local. What decides that is the OPERAND ROLE, not
    /// the child's node kind in isolation. A field receiver belongs to the storage path only when the field's owner is
    /// a value type: pinning that receiver would take the address of a copied struct. The array, index, stack-buffer
    /// bounds and every reference-type field receiver are VALUES used to compute the location and may be pinned. Thus
    /// the same `arrayGet` stays when it is the receiver of `array[i].field`, but is pinned whole when it is an index
    /// value in `array[indexes[i]]`. A literal/local/binding read has no work to pin in either role.
    ///
    /// Deliberately says nothing about side effects. A `field` link can throw and a `staticField` link can run a type
    /// initializer; both stay when they are the actual storage link, and then happen at the location's own position,
    /// which is where Kotlin puts them.
    internal static bool StaysWithoutPin(string kind) => kind switch
    {
        "const" or "this" or "local" or "bindRef" or "default" or "classRef" or "enumValue" => true,
        _ => false,
    };

    static bool IsValueOwner(TypeNode owner, ValueTypeOracle isValue) => owner switch
    {
        TypeNode.Fqn f => isValue(f),
        TypeNode.Nullable => true,
        TypeNode.Oblivious o => o.Of is TypeNode.Fqn f && isValue(f) || o.Of is TypeNode.Nullable,
        _ => false,
    };

    internal static bool IsStoragePathOperand(string kind, bool isReceiver, bool isLvalueFormer,
        TypeNode owner, ValueTypeOracle isValue) => isReceiver && isLvalueFormer
        && IsValueOwner(owner, isValue) && kind is "field" or "clrPropGet";

    static int ReadPos(Dictionary<string, int> pos, string id) => pos.TryGetValue(id, out var p) ? p : int.MaxValue;

    // A type mentioning a positional type VARIABLE: it names a slot in the DECLARING generic's frame, so it cannot be
    // written into a local of this body without re-resolving it there.
    internal static bool IsOpen(TypeNode t) => t switch
    {
        TypeNode.Tv => true,
        TypeNode.ByRef b => IsOpen(b.Of),
        TypeNode.Projection p => IsOpen(p.Of),
        TypeNode.Ptr p => IsOpen(p.Of),
        TypeNode.Mod m => IsOpen(m.M) || IsOpen(m.Of),
        TypeNode.Array a => IsOpen(a.Elem),
        TypeNode.Nullable nl => IsOpen(nl.Of),
        TypeNode.Oblivious ob => IsOpen(ob.Of),
        TypeNode.Fqn f => f.Args != null && f.Args.Any(IsOpen),
        TypeNode.Fn fn => fn.DelegateParams.Any(IsOpen) || IsOpen(fn.Ret)
            || fn.Ctx?.Any(IsOpen) == true,
        _ => false,
    };

    /// The node kinds whose OPERANDS are evaluated once, in order, unconditionally, at the moment the node itself is
    /// evaluated — the "eager spine" a binding may be inlined onto. A call's own argument and receiver slots are here,
    /// as are the coercions kotc wraps a slot in (`argExpr`'s nullable unwrap / boxed-`Any` cast) and the ordinary
    /// operator shapes a materialised default is built from. Everything NOT listed defers: a `valueBlock` runs its
    /// statements first, a `cond` takes one branch, a loop repeats its body, a closure runs at some later time, and a
    /// value read there is not a value evaluated at the call. Listing the eager kinds rather than the lazy ones is
    /// deliberate — an unfamiliar kind then costs one local, not a reordered evaluation.
    ///
    /// `binOp` is eager in BOTH operands here: the short-circuit forms do not exist at this phase — kotc lowers
    /// `&amp;&amp;`/`||` to a `cond`, and the `binOp` spelling of them is minted by PrimitiveOperatorLowering, which runs
    /// after this pass.
    ///
    /// Only kinds that can reach a plan are listed — what kotc emits, plus what the passes that author their own plans
    /// build them over. The .NET property accesses (`clrPropGet`/`clrPropSet`) are NOT kotc vocabulary, so `Apply` never sees them; later authors can,
    /// since `Materialise` is reachable from MemberCallSubstitution and from the suspend lowering. The exact-intrinsic
    /// count adapter authors an ordinary CLR call containing an eager `binOp`, both listed below. Other unlisted kinds
    /// take the CONSERVATIVE direction — the value is materialised into a local instead of being inlined — so a new
    /// one costs a local, never a reordered evaluation, which is why the list is eager rather than lazy.
    static readonly HashSet<string> EagerKinds = new(StringComparer.Ordinal)
    {
        "callStatic", "callInstance", "callInline", "objMethod", "delegateInvoke", "new", "newClr",
        "newArray", "newArraySized", "newArrayInit",
        "field", "setField", "staticField", "setStaticField", "arrayGet", "arraySet", "arrayLen",
        "binOp", "unaryOp", "conv", "cast", "samConvert", "isInst", "isInstRef", "objEq", "concat", "enumBits",
        "nullableWrap", "nullableValue", "nullableHasValue", "safeCastValue",
        "byrefOf", "byrefLoad", "stackGet", "enumName", "enumOrdinal", "lateinitGet", "exprStmt",
    };

    internal static bool IsEagerKind(string kind) => EagerKinds.Contains(kind);

    static string Str(JsonNode n) => (n as JsonValue)?.TryGetValue<string>(out var s) == true ? s : null;
}
