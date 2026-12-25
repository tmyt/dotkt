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
// Only a selected declaration can participate. The hierarchy supplies its
// constructed owner, not another candidate of the same name or signature.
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

    // The receiver can close a declaration frame, not replace a selected
    // application (which can be a valid variant view of the receiver).
    internal static bool NeedsOwnerFrame(TypeNode.Fqn owner) =>
        owner.Args == null || FBoundStarProjectionErasure.ContainsOwnerTv(owner);

    // Reference hierarchy edges can use the index's semantic spelling while the selected declaration names
    // an exact CLR TypeDef. Match only through the recorded arity-aware identity map, never by stripping names
    // or borrowing argument types. Keep the selected owner spelling and the hierarchy's constructed arguments.
    static TypeNode.Fqn ProjectUseOwner<T>(TypeNode.Fqn owner, TypeNode.Fqn receiver, bool bareThis, bool super,
        TypeNode.Fqn enclosing, IReadOnlyDictionary<string, T> types, ReferenceMetadataIndex refs, bool sourceFrames) where T : TypeShape
    {
        var start = receiver ?? (bareThis || super ? enclosing : null);
        // An inherited CLR slot may already prescribe the physical spelling
        // of a source argument. Prove equivalence before generic erasure;
        // after erasure even an object argument is a fixed selection.
        var nativeFrame = sourceFrames && owner.Assembly != null;
        if (start == null || !nativeFrame && !NeedsOwnerFrame(owner)
            || SameOwnerDeclaration(start, owner, types, refs) && !(owner.Args == null && start.Args != null)) return null;
        var candidates = ConstructedOwners(start, owner, types, refs, sourceFrames);
        candidates.RemoveAll(candidate => !FitsSelectedFrame(owner, candidate, nativeFrame ? refs : null));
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
            Type Definition(TypeNode.Fqn owner) => owner.DeclarationAssembly != null
                ? refs.FindSelectedType(owner) : refs.DefinitionOf(owner);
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

    // The hierarchy supplies an application of the selected TypeDef. It can
    // fill owner variables, but cannot change a fixed part of the application
    // or give two occurrences of the same variable different arguments.
    internal static bool FitsSelectedFrame(TypeNode.Fqn selected, TypeNode.Fqn reached, ReferenceMetadataIndex references = null)
    {
        if (selected.Args == null) return true;
        var slots = new Dictionary<int, TypeNode>();
        bool MatchAll(TypeNode[] pattern, TypeNode[] actual) =>
            pattern == null || actual == null ? pattern == actual
                : pattern.Length == actual.Length && pattern.Zip(actual, Match).All(ok => ok);
        bool Match(TypeNode pattern, TypeNode actual) => (pattern, actual) switch
        {
            (TypeNode.Tv { Scope: "type" } slot, not null) =>
                slots.TryAdd(slot.I, actual) || slots[slot.I] == actual,
            (TypeNode.Nullable p, TypeNode.Fqn { Args: [var value] } a) when references != null
                && references.DenotesCoreType(a, "System.Nullable`1") => Match(p.Of, value),
            (TypeNode.Fqn { Args: null } p, TypeNode.Fqn { Args: null } a) when references != null && p != a
                && references.DefinitionOf(p) is { } source && references.DefinitionOf(a) is { } physical =>
                    ClrDeclarationMatching.AliasResolve(references, source) == physical,
            (TypeNode.Fqn p, TypeNode.Fqn a) => (p with { Args = a.Args }) == a && MatchAll(p.Args, a.Args),
            (TypeNode.Array p, TypeNode.Array a) => p.Rank == a.Rank && p.SzArray == a.SzArray && Match(p.Elem, a.Elem),
            (TypeNode.Nullable p, TypeNode.Nullable a) => Match(p.Of, a.Of),
            (TypeNode.Oblivious p, TypeNode.Oblivious a) => Match(p.Of, a.Of),
            (TypeNode.Projection p, TypeNode.Projection a) => p.Variance == a.Variance && Match(p.Of, a.Of),
            (TypeNode.ByRef p, TypeNode.ByRef a) => Match(p.Of, a.Of),
            (TypeNode.Ptr p, TypeNode.Ptr a) => Match(p.Of, a.Of),
            (TypeNode.Mod p, TypeNode.Mod a) => p.Req == a.Req && Match(p.M, a.M) && Match(p.Of, a.Of),
            (TypeNode.Fn p, TypeNode.Fn a) => p.Suspend == a.Suspend && p.Clr == a.Clr
                && Match(p.Recv, a.Recv) && MatchAll(p.Ctx, a.Ctx) && Match(p.Ret, a.Ret) && MatchAll(p.Params, a.Params),
            (TypeNode.FnPtr p, TypeNode.FnPtr a) => (p with { Ret = a.Ret, Params = a.Params }) == a
                && Match(p.Ret, a.Ret) && MatchAll(p.Params, a.Params),
            _ => pattern == actual,
        };
        return MatchAll(selected.Args, reached.Args);
    }

    static TypeNode SubstOwnerTvs(TypeNode type, TypeNode[] args) => type switch
    {
        TypeNode.Tv { Scope: "type" } tv when tv.I >= 0 && tv.I < args.Length => args[tv.I],
        TypeNode.Fqn f when f.Args is not null => f with { Args = f.Args.Select(a => SubstOwnerTvs(a, args)).ToArray() },
        TypeNode.Nullable n => SubstOwnerTvs(n.Of, args) switch {
            TypeNode.Nullable nullable => nullable,
            // A captured argument denotes the projection that introduced it,
            // not a concrete type to which the occurrence can add nullability.
            TypeNode.Star star => star,
            TypeNode.Projection projected => projected,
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
