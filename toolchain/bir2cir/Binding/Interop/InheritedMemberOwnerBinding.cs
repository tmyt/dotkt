using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;

// Bind an inherited instance member to its CONSTRUCTED declaring owner.
//
// BIR deliberately records the Kotlin receiver owner.  For example, a call through
// `Derived<T>` to `Base<T>.m()` remains ownerType=Derived<T>; that is the faithful
// Kotlin-IR projection and must not be polluted with a CLR MemberRef decision in kotc.
// A CLR MemberRef, however, cannot name the open `Base<>.m` when the call is made on
// `Base<T>`: doing so produces "containing type is not fully instantiated" at JIT time.
//
// Discovering the base declaration while emitting and reconstructing its generic
// instantiation makes emission semantic and loses
// the substitution on generic-method calls.  This pass performs the general hierarchy
// substitution in bir2cir and rewrites ownerType to the exact constructed declaration
// (`Base<T>`).  ilemit subsequently links that owner one-to-one.
//
// Resolution is intentionally conservative:
//   * a kotc `overrides` fact wins when it names one unambiguous reachable declaration;
//   * otherwise an exact name/generic-arity/parameter-signature match is required at the
//     nearest hierarchy depth;
//   * ambiguity or incomplete type information leaves the node untouched (never guesses
//     an overload).
// No library/member FQNs are special-cased.
static partial class InheritedMemberOwnerBinding
{
    class TypeShape
    {
        public string Name;
        public string Kind;
        public int TypeParamCount;
        public TypeNode.Fqn Base;
        public TypeNode.Fqn[] Interfaces = Array.Empty<TypeNode.Fqn>();
    }

    readonly record struct Reachable(TypeNode.Fqn Type, int Depth);

    // Reference hierarchy edges can use the index's semantic spelling while the selected declaration names
    // an exact CLR TypeDef. Match only through the recorded arity-aware identity map, never by stripping names
    // or borrowing argument types. Keep the selected owner spelling and the hierarchy's constructed arguments.
    static TypeNode.Fqn ProjectUseOwner<T>(TypeNode.Fqn owner, TypeNode.Fqn receiver, bool bareThis, bool super,
        TypeNode.Fqn enclosing, IReadOnlyDictionary<string, T> types, ReferenceMetadataIndex refs, bool sourceFrames) where T : TypeShape
    {
        var start = receiver ?? (bareThis || super ? enclosing : null);
        if (start == null || SameOwnerDeclaration(start, owner, types, refs)
            && !(owner.Args == null && start.Args != null)) return null;
        var candidates = ConstructedOwners(start, owner, types, refs, sourceFrames);
        return candidates.Count == 1 ? candidates[0] : null;
    }

    static List<TypeNode.Fqn> ConstructedOwners<T>(TypeNode.Fqn start, TypeNode.Fqn selectedOwner,
        IReadOnlyDictionary<string, T> types, ReferenceMetadataIndex refs, bool sourceFrames = false) where T : TypeShape =>
        ReachableTypes(start, types, refs, sourceFrames)
            .Where(candidate => SameOwnerDeclaration(candidate.Type, selectedOwner, types, refs))
            .Select(candidate => selectedOwner.DeclarationAssembly != null
                ? selectedOwner with { Args = candidate.Type.Args, Classifier = selectedOwner.Classifier ?? candidate.Type.Classifier }
                : candidate.Type with {
                    Name = candidate.Type.DeclarationAssembly == null ? selectedOwner.Name : candidate.Type.Name,
                    Classifier = selectedOwner.Classifier ?? candidate.Type.Classifier,
                })
            // All candidates already denote the selected TypeDef. A facade and its target may
            // have different spelling but do not introduce two applications of that TypeDef.
            .GroupBy(candidate => selectedOwner with { Args = candidate.Args })
            .Select(group => group.First())
            .ToList();

    static bool SameOwnerDeclaration<T>(TypeNode.Fqn candidate, TypeNode.Fqn selected,
        IReadOnlyDictionary<string, T> types, ReferenceMetadataIndex refs) where T : TypeShape
    {
        var candidateLocal = candidate.DeclarationAssembly == null && types.ContainsKey(candidate.Name);
        var selectedLocal = selected.DeclarationAssembly == null && types.ContainsKey(selected.Name);
        if (candidateLocal || selectedLocal) return candidateLocal && selectedLocal && candidate.Name == selected.Name;
        if (candidate.DeclarationAssembly != null || selected.DeclarationAssembly != null)
        {
            if (candidate.Name == selected.Name && string.Equals(candidate.DeclarationAssembly,
                    selected.DeclarationAssembly, StringComparison.OrdinalIgnoreCase)) return true;
            // Resolve each side independently: a reference that is ambiguous without a scope cannot borrow
            // one from a namesake. A forwarder is still equal when it reaches the same TypeDef.
            Type Definition(TypeNode.Fqn owner) => owner.DeclarationAssembly is { } scope
                ? refs.ResolveRefTypeIn(owner.Name, scope) : refs.CallerDefinition(owner);
            return Definition(candidate) is { } definition && Definition(selected) == definition;
        }
        return candidate.Name == selected.Name
            || refs.TryExactPhysicalTypeName(candidate.Name, candidate.Args?.Length ?? 0, out var physicalOwner)
                && physicalOwner == selected.Name;
    }

    static IEnumerable<Reachable> ReachableTypes<T>(TypeNode.Fqn start, IReadOnlyDictionary<string, T> types,
        ReferenceMetadataIndex refs, bool sourceFrames = false) where T : TypeShape
    {
        var queue = new Queue<Reachable>();
        var seen = new HashSet<TypeNode.Fqn>();
        queue.Enqueue(new Reachable(start, 0));
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!seen.Add(current.Type)) continue;
            yield return current;
            TypeNode.Fqn baseType;
            TypeNode.Fqn[] interfaces;
            int typeParamCount;
            if (current.Type.DeclarationAssembly == null && types.TryGetValue(current.Type.Name, out var def))
            {
                typeParamCount = def.TypeParamCount;
                baseType = def.Base;
                interfaces = def.Interfaces;
            }
            else if (sourceFrames && refs.TryReferenceSourceTypeShape(current.Type, out typeParamCount, out baseType,
                         out interfaces)) { }
            else if (!sourceFrames && refs.TryReferenceTypeShape(current.Type, out typeParamCount, out _, out baseType,
                         out interfaces)) { }
            else continue;
            var args = EffectiveArgs(current.Type, typeParamCount);
            if (args == null) continue;
            if (baseType is not null)
                queue.Enqueue(new Reachable((TypeNode.Fqn)SubstOwnerTvs(baseType, args), current.Depth + 1));
            foreach (var iface in interfaces)
                queue.Enqueue(new Reachable((TypeNode.Fqn)SubstOwnerTvs(iface, args), current.Depth + 1));
        }
    }

    // The constructed base-CLASS chain only, including start. Each edge is expressed in its parent's type-parameter
    // frame, so close it through the current construction before continuing (`Middle<T> : Base<List<T>>`).
    static IEnumerable<TypeNode.Fqn> BaseClassChain<T>(TypeNode.Fqn start,
        IReadOnlyDictionary<string, T> types, ReferenceMetadataIndex refs) where T : TypeShape
    {
        var current = start;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (current != null && seen.Add(SupertypeGraph.TypeKey(current)))
        {
            yield return current;
            TypeNode.Fqn baseType;
            int typeParamCount;
            if (current.DeclarationAssembly == null && types.TryGetValue(current.Name, out var def))
            {
                typeParamCount = def.TypeParamCount;
                baseType = def.Base;
            }
            else if (refs.TryReferenceTypeShape(current, out typeParamCount, out _, out baseType, out _)) { }
            else yield break;
            if (baseType == null) yield break;
            var args = EffectiveArgs(current, typeParamCount);
            if (args == null) yield break;
            current = (TypeNode.Fqn)SubstOwnerTvs(baseType, args);
        }
    }

    static bool IsInterface<T>(TypeNode.Fqn owner, IReadOnlyDictionary<string, T> types, ReferenceMetadataIndex refs) where T : TypeShape
    {
        if (owner.DeclarationAssembly == null && types.TryGetValue(owner.Name, out var local))
            return local.Kind == "interface";
        return refs.TryReferenceTypeShape(owner, out _, out var kind, out _, out _) && kind == "interface";
    }

    static TypeNode[] EffectiveArgs(TypeNode.Fqn type, int count)
    {
        if (count == 0) return Array.Empty<TypeNode>();
        return type.Args is { } args && args.Length == count ? args : null;
    }

    static bool IsNestedObjectErasureOf(TypeNode candidate, TypeNode source)
    {
        if (candidate == null || source == null || candidate.Equals(source)) return candidate != null;
        return (candidate, source) switch
        {
            (TypeNode.Fqn { Args: { } ca } cf, TypeNode.Fqn { Args: { } sa } sf)
                when (cf with { Args = null }) == (sf with { Args = null }) && ca.Length == sa.Length
                => ca.Zip(sa, IsObjectErasureOf).All(x => x),
            (TypeNode.Array c, TypeNode.Array s) when c.Rank == s.Rank && c.SzArray == s.SzArray => IsObjectErasureOf(c.Elem, s.Elem),
            (TypeNode.Nullable c, TypeNode.Nullable s) => IsObjectErasureOf(c.Of, s.Of),
            (TypeNode.Oblivious c, TypeNode.Oblivious s) => IsObjectErasureOf(c.Of, s.Of),
            (TypeNode.ByRef c, TypeNode.ByRef s) => IsObjectErasureOf(c.Of, s.Of),
            (TypeNode.Fn c, TypeNode.Fn s)
                when c.Params.Length == s.Params.Length && c.Suspend == s.Suspend
                     && (c.Recv == null) == (s.Recv == null)
                => IsObjectErasureOf(c.Ret, s.Ret)
                   && c.Params.Zip(s.Params, IsObjectErasureOf).All(x => x)
                   && (c.Recv == null || IsObjectErasureOf(c.Recv, s.Recv)),
            _ => false,
        };
    }

    static bool IsObjectErasureOf(TypeNode candidate, TypeNode source)
    {
        if (candidate.Equals(source)) return true;
        if (candidate is TypeNode.Fqn { Name: "object", Args: null }) return true;
        return IsNestedObjectErasureOf(candidate, source);
    }

    static TypeNode SubstOwnerTvs(TypeNode type, TypeNode[] args) => type switch
    {
        TypeNode.Tv { Scope: "type" } tv when tv.I >= 0 && tv.I < args.Length => args[tv.I],
        TypeNode.Fqn f when f.Args is not null => f with { Args = f.Args.Select(a => SubstOwnerTvs(a, args)).ToArray() },
        TypeNode.Nullable n => SubstOwnerTvs(n.Of, args) switch {
            TypeNode.Nullable nullable => nullable,
            var inner => new TypeNode.Nullable(inner),
        },
        TypeNode.Projection p => p with { Of = SubstOwnerTvs(p.Of, args) },
        TypeNode.Oblivious o => o with { Of = SubstOwnerTvs(o.Of, args) },
        TypeNode.Array a => a with { Elem = SubstOwnerTvs(a.Elem, args) },
        TypeNode.ByRef b => b with { Of = SubstOwnerTvs(b.Of, args) },
        TypeNode.Ptr p => p with { Of = SubstOwnerTvs(p.Of, args) },
        TypeNode.Mod m => m with { M = SubstOwnerTvs(m.M, args), Of = SubstOwnerTvs(m.Of, args) },
        TypeNode.FnPtr p => p with { Ret = SubstOwnerTvs(p.Ret, args), Params = p.Params.Select(a => SubstOwnerTvs(a, args)).ToArray() },
        TypeNode.Fn fn => fn with { Ret = SubstOwnerTvs(fn.Ret, args),
            Params = fn.Params.Select(p => SubstOwnerTvs(p, args)).ToArray(),
            Recv = fn.Recv == null ? null : SubstOwnerTvs(fn.Recv, args),
            Ctx = fn.Ctx?.Select(p => SubstOwnerTvs(p, args)).ToArray() },
        _ => type,
    };

    // A physical member reference is already an authoritative selected owner/application. The
    // two projection passes must not replace it with a merely assignable receiver construction.
    static bool HasSelectedPhysicalOwner(BirGraphValue node) => node switch {
        BirCallInstance call => call.ClrOwnerResolved.OrDefault() || call.MemberRef.HasValue,
        BirNewBoundDelegate call => call.ClrOwnerResolved.OrDefault() || call.MemberRef.HasValue,
        BirNativeInstance call => call.ClrOwnerResolved.OrDefault() || call.MemberRef.HasValue,
        BirBoundClrDelegate call => call.ClrOwnerResolved.OrDefault() || call.MemberRef.HasValue,
        BirPropertyGet call => call.ClrOwnerResolved.OrDefault() || call.MemberRef.HasValue,
        BirPropertySet call => call.ClrOwnerResolved.OrDefault() || call.MemberRef.HasValue,
        BirEventAdd call => call.ClrOwnerResolved.OrDefault() || call.MemberRef.HasValue,
        BirEventRemove call => call.ClrOwnerResolved.OrDefault() || call.MemberRef.HasValue,
        _ => false,
    };

}
