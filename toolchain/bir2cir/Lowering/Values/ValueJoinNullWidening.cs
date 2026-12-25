using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A VALUE-POSITION JOIN THAT ONE BRANCH LEAVES NULL (#86 §3).
//
// `try { … } catch { null }` and `if (c) x else null` are the same shape: a value-position join the frontend resolved
// to a NON-nullable type while one branch's result is a literal `null`. A substituted generic or a spliced stdlib
// inline body (`takeIf`, `firstOrNull`) produces it — the `?` lives on the enclosing return, not on the join.
//
// The physical slot then cannot be that type: `null` into a `Nullable<V>` materializes as `HasValue=false`, but into
// a bare `int32` it is a reference stored over a value — the raw-Nullable/InvalidProgram miscompile class. So a VALUE
// join widens to `Nullable<V>`. A REFERENCE join does not: a reference holds null already.
//
// THE FACT IS THE FRONTEND'S AND THE DECISION IS THIS LAYER'S, and the split is not cosmetic — it is what makes the
// rule addressable at all. kotc stamps `joinNullBranch` on the declaration it MINTS for the join (the `try`'s temp,
// each `cond` of a `when` chain), which is a statement about that join and nothing else. An earlier version of this
// pass instead recognized the join by its emitted SHAPE — a `var` next to a `try` inside a `valueBlock` — and that
// shape is not unique to a join: an ordinary `var x: Int = 5` written before a `try` in an expression-position block
// matched it, and the widening retyped a USER local whose initializer was still an `int32` (an
// AccessViolationException at best, a swallow-and-null `try` silently answering `1` instead of the length at worst).
// Nothing recoverable was left in the BIR to tell the two apart: the temp's name is not stable (InlineSplice renames
// it), and the `try`'s own type is `Unit` in both. The producer knows; the consumer cannot.
//
// The value-ness question is this layer's for the same reason every other erasure decision is: it asks the
// struct-ness ORACLE, so a `value class` or a BCL struct join is covered by the rule that covers `Int`, where the
// former hardcoded primitive/unsigned list in kotc covered neither.
static class ValueJoinNullWidening
{
    public static void Apply(BirGraphValue root, ValueTypeOracle isValue)
    {
        if (root == null || root is IBirExecutablePayload) return;
        // The current producer marks exactly these three owning join records.
        // Consume only true; explicit false/null and absent facts stay distinct.
        switch (root)
        {
            case BirVariable value when value.JoinNullBranch.OrDefault():
                value.JoinNullBranch = default;
                if (value.Type.HasValue) value.Type = Widen(value.Type.Value, isValue);
                break;
            case BirConditional value when value.JoinNullBranch.OrDefault():
                value.JoinNullBranch = default;
                if (value.Type.HasValue) value.Type = Widen(value.Type.Value, isValue);
                break;
            case BirValueBlock value when value.JoinNullBranch.OrDefault():
                value.JoinNullBranch = default;
                if (value.Type.HasValue) value.Type = Widen(value.Type.Value, isValue);
                break;
        }
        root.VisitChildren(child => Apply(child, isValue));
    }

    // Obliviousness does not change the concrete CLR value representation.
    // The null branch widens the join, not the platform getter's own slot.
    // Unit/void and bottom joins never produce a slot that can hold null.
    static TypeNode Widen(TypeNode type, ValueTypeOracle isValue)
    {
        var concrete = type;
        while (concrete is TypeNode.Oblivious oblivious) concrete = oblivious.Of;
        return concrete is TypeNode.Fqn named && !IsVoidish(named) && isValue(named)
            ? new TypeNode.Nullable(named) : type;
    }

    static bool IsVoidish(TypeNode.Fqn type) =>
        SignatureValueTypes.IsVoid(type) || type.Name is "kotlin.Unit" or "kotlin.Nothing";
}
