using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Cir;

// STAR-PROJECTION BOUND LOWERING (#2): a `T<*>` on a SELF-REF-BOUNDED generic `interface Key<E : Element>` is lowered by
// kotc to `Key<kotlin.Any>` (its `at == null -> OBJ` star-projection rule discards the bound), which then becomes
// `Key<System.Object>` at BirTypeLowering. But `System.Object` does NOT satisfy `E : Element`, so the reified generic
// instantiation is illegal on the CLR:
//   - a stdlib `get_key(): Key<*>` methodimpl signature no longer matches its interface declaration ("Signature of the
//     body and declaration in a method implementation do not match"), surfacing when an app subclasses
//     AbstractCoroutineContextElement and the loader realizes the type;
//   - an app `override val key: CoroutineContext.Key<*>` emits `Key<object>` directly ("GenericArguments[0] System.Object
//     violates the constraint of type E").
// Both are ONE root: the star projection dropped the bound. This layer reads the type-param CONSTRAINT metadata (bir2cir's
// lane — precedent: BirTypeLowering's `Comparable<*>` -> IComparable, MapVarianceRealign's typeParams[].constraints) and
// substitutes the BOUND: `Key<*>` -> `Key<Element>`. `Key<kotlin.Any>` is not valid Kotlin (Any violates `E : Element`),
// so an objectish arg on a bounded param UNAMBIGUOUSLY came from a star projection — the rewrite is safe. A genuine
// `List<Any>` is untouched (List's param is unconstrained -> no bound).
//
// Bound rows belong to the selected referenced TypeDef or the current local
// declaration. This runs before BirTypeLowering, so the reference, runtime
// and application views of `Key<E>` agree.
//
// F-BOUND TERMINATION: for a self-referential bound (`Enum<E : Enum<E>>`) there is no valid closed generic to substitute
// to, and expanding the bound would only push the same `object` violation one level deeper. So a bound that REFERENCES a
// type var (`Enum<E>` — ContainsTypeVar) is NOT substituted: the objectish arg is left exactly as kotc produced it
// (`Enum<*>` stays `Enum<object>`, finite). The referenced-owner path also skips
// generic-parameter-dependent bounds. Only a CONCRETE bound (`Element`, which does not reference `E`) is substituted, so
// `Key<*>` -> `Key<Element>`. (Enum is separately collapsed to the non-generic `System.Enum` by BirTypeLowering, so its
// residual `Enum<object>` never reaches a real reified instantiation.)
static partial class StarProjectionBoundLowering
{
    internal static void FunctionSelfTest()
    {
        using var references = ReferenceMetadataIndex.Build(Array.Empty<string>());
        var bounds = SelectBounds(new Dictionary<string, TypeNode[]>(), references);
        FunctionRewriteTests.Check("star bound rewrite", type => Subst(type, bounds, references));
        FunctionRewriteTests.Check("star bound substitution", type => CloseEarlierOwnerTypeVars(type,
            Array.Empty<TypeNode>(), 0));
    }

    // Repoint an objectish arg of a bounded generic to its type-param BOUND, recursively through nested generics /
    // nullable / array / byref / fn. NON-recursive on the bound itself (F-bound termination).
    static TypeNode Subst(TypeNode t, Func<TypeNode.Fqn, int, TypeNode> boundFor, ReferenceMetadataIndex refs)
    {
        switch (t)
        {
            case TypeNode.Fqn { Args: { } args } f:
            {
                var newArgs = args.Select(a => Subst(a, boundFor, refs)).ToArray();
                for (var i = 0; i < newArgs.Length; i++)
                    if (FBoundStarProjectionErasure.IsReferenceRoot(newArgs[i], refs) && boundFor(f, i) is TypeNode bound)
                    {
                        // A dependent bound may refer to an EARLIER owner parameter (`<B : Element, E : B>`).
                        // By this point that earlier star has already been closed to its own bound, so substitute it
                        // into the dependent bound: `<Any,Any>` -> `<Element,Element>`. Self/forward references remain
                        // type variables and are rejected by ContainsTypeVar, preserving F-bound termination.
                        var closedBound = CloseEarlierOwnerTypeVars(bound, newArgs, i);
                        if (!ContainsTypeVar(closedBound)) newArgs[i] = closedBound;
                    }
                return f with { Args = newArgs };
            }
            case TypeNode.Nullable n: return new TypeNode.Nullable(Subst(n.Of, boundFor, refs));
            case TypeNode.Oblivious o: return new TypeNode.Oblivious(Subst(o.Of, boundFor, refs));
            case TypeNode.Array a: return new TypeNode.Array(Subst(a.Elem, boundFor, refs));
            case TypeNode.ByRef b: return new TypeNode.ByRef(Subst(b.Of, boundFor, refs));
            case TypeNode.Fn fn: return new TypeNode.Fn(fn.Suspend, Subst(fn.Ret, boundFor, refs),
                fn.Params.Select(p => Subst(p, boundFor, refs)).ToArray(),
                fn.Recv == null ? null : Subst(fn.Recv, boundFor, refs), fn.Clr,
                fn.Ctx?.Select(context => Subst(context, boundFor, refs)).ToArray());
            default: return t;
        }
    }

    static Func<TypeNode.Fqn, int, TypeNode> SelectBounds(IReadOnlyDictionary<string, TypeNode[]> localBounds,
        ReferenceMetadataIndex refs)
    {
        var referenced = new Dictionary<Type, TypeNode[]>();
        return (owner, index) => {
            if (owner.DeclarationAssembly == null && localBounds.TryGetValue(owner.Name, out var local))
                return index < local.Length ? local[index] : null;
            // This phase restores the selected declaration's bound, not evidence
            // about another representation in its shipped implementation.
            if (refs.ResolveRefType(owner) is not { IsGenericTypeDefinition: true } definition) return null;
            if (!referenced.TryGetValue(definition, out var rows))
                referenced[definition] = rows = refs.SelectedPhysicalOwnerTypeParameters(definition)
                    .Select(row => row.Constraints.OrEmpty().FirstOrDefault(constraint =>
                        !ContainsTypeVar(constraint) && !FBoundStarProjectionErasure.IsReferenceRoot(constraint, refs, physicalTypes: true)))
                    .ToArray();
            return rows.Length == owner.Args.Length ? rows[index] : null;
        };
    }

    // True when a bound REFERENCES a type var (`E : Enum<E>` -> the `Enum<E>` bound contains a `tv`). Such an F-bound has
    // no valid closed generic to substitute to, so BoundFor's result is skipped (the objectish arg is left unchanged) —
    // this is the F-bound termination guard. A concrete bound (`Element`) contains no tv and IS substituted.
    static bool ContainsTypeVar(TypeNode t) => t switch
    {
        TypeNode.Tv => true,
        TypeNode.Fqn { Args: { } args } => args.Any(ContainsTypeVar),
        TypeNode.Nullable n => ContainsTypeVar(n.Of),
        TypeNode.Oblivious o => ContainsTypeVar(o.Of),
        TypeNode.Array a => ContainsTypeVar(a.Elem),
        TypeNode.ByRef b => ContainsTypeVar(b.Of),
        TypeNode.Fn fn => ContainsTypeVar(fn.Ret) || fn.Params.Any(ContainsTypeVar) || (fn.Recv != null && ContainsTypeVar(fn.Recv)),
        _ => false,
    };

    // Substitute only owner type vars whose index is earlier than the parameter currently being closed. Those args
    // have already passed through this left-to-right loop and are constraint-compatible. A self-reference (`i`) or
    // forward reference (`> i`) intentionally survives, so ContainsTypeVar rejects the uncloseable bound.
    static TypeNode CloseEarlierOwnerTypeVars(TypeNode t, TypeNode[] args, int current) => t switch
    {
        TypeNode.Tv { Scope: "type", I: var i } when i >= 0 && i < current && i < args.Length => args[i],
        TypeNode.Fqn { Args: { } nested } f => f with {
            Args = nested.Select(a => CloseEarlierOwnerTypeVars(a, args, current)).ToArray() },
        TypeNode.Nullable n => new TypeNode.Nullable(CloseEarlierOwnerTypeVars(n.Of, args, current)),
        TypeNode.Oblivious o => new TypeNode.Oblivious(CloseEarlierOwnerTypeVars(o.Of, args, current)),
        TypeNode.Array a => new TypeNode.Array(CloseEarlierOwnerTypeVars(a.Elem, args, current)),
        TypeNode.ByRef b => new TypeNode.ByRef(CloseEarlierOwnerTypeVars(b.Of, args, current)),
        TypeNode.Fn fn => new TypeNode.Fn(fn.Suspend, CloseEarlierOwnerTypeVars(fn.Ret, args, current),
            fn.Params.Select(p => CloseEarlierOwnerTypeVars(p, args, current)).ToArray(),
            fn.Recv == null ? null : CloseEarlierOwnerTypeVars(fn.Recv, args, current), fn.Clr,
            fn.Ctx?.Select(context => CloseEarlierOwnerTypeVars(context, args, current)).ToArray()),
        _ => t,
    };

}
