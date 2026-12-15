using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Realign a generic subtype cast from the already-constructed source interface/base. If `D<X> : I<X>` and an
// expression has static type `I<object>`, a frontend cast target `D<T>` must become `D<object>` after an ABI erasure of
// I; otherwise CLR reification turns the Kotlin-erased cast into an InvalidCastException. The hierarchy equation is
// solved structurally, with ambiguity/incomplete mappings skipped.
static partial class GenericDowncastRealignment
{
    public sealed class Def
    {
        public int Arity;
        public TypeNode.Fqn Base;
        public TypeNode.Fqn[] Interfaces = Array.Empty<TypeNode.Fqn>();
    }

    public static Dictionary<string, Def> Collect(IEnumerable<BirFileDeclaration> roots)
    {
        var result = new Dictionary<string, Def>(StringComparer.Ordinal);
        foreach (var file in roots)
            foreach (var type in file.Types.OrEmpty())
                if (type.Name.HasValue)
                    result[type.Name.Value] = new Def {
                        // This consumer has always used the own declaration vector,
                        // not the captured+own physical frame used by SupertypeGraph.
                        Arity = type.TypeParams.OrEmpty().Length,
                        Base = BirGraphValue.CopyType(type.Base.OrDefault()) as TypeNode.Fqn,
                        Interfaces = type.Interfaces.OrEmpty().OfType<TypeNode.Fqn>()
                            .Select(value => (TypeNode.Fqn)BirGraphValue.CopyType(value)).ToArray(),
                    };
        return result;
    }

    static TypeNode.Fqn Realign(TypeNode.Fqn target, TypeNode.Fqn source, IReadOnlyDictionary<string, Def> defs,
        ReferenceMetadataIndex refs = null)
    {
        if (!defs.TryGetLocalOwner(target, out var def) || def.Arity == 0
            || target.Args == null || target.Args.Length != def.Arity || source.Args == null) return null;
        var symbolic = target with { Args = Enumerable.Range(0, def.Arity).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray() };
        var super = FindSuper(symbolic, source, defs, refs);
        if (super?.Args == null || super.Args.Length != source.Args.Length) return null;
        var solved = new TypeNode[def.Arity];
        for (var i = 0; i < super.Args.Length; i++)
            if (!Unify(super.Args[i], source.Args[i], solved, refs)) return null;
        if (solved.Any(x => x == null)) return null;
        var changed = false;
        for (var i = 0; i < solved.Length; i++) if (target.Args[i] != solved[i]) changed = true;
        return changed ? target with { Args = solved } : null;
    }

    static TypeNode.Fqn FindSuper(TypeNode.Fqn start, TypeNode.Fqn target, IReadOnlyDictionary<string, Def> defs,
        ReferenceMetadataIndex refs)
    {
        var queue = new Queue<TypeNode.Fqn>(); queue.Enqueue(start);
        var seen = new HashSet<TypeNode.Fqn>();
        TypeNode.Fqn match = null;
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            if (!seen.Add(current)) continue;
            if (SameDefinition(current, target, refs))
            {
                if (match != null && !SameConstruction(match, current, refs)) return null;
                match = current;
                continue;
            }
            if (!defs.TryGetLocalOwner(current, out var def)) continue;
            var args = def.Arity == 0 ? Array.Empty<TypeNode>() : current.Args;
            if (args == null || args.Length != def.Arity) continue;
            if (def.Base != null) queue.Enqueue((TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(def.Base, args));
            foreach (var iface in def.Interfaces) queue.Enqueue((TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(iface, args));
        }
        return match;
    }

    static bool SameDefinition(TypeNode.Fqn left, TypeNode.Fqn right, ReferenceMetadataIndex refs) =>
        left.ProducerRelative == right.ProducerRelative &&
        (SupertypeGraph.SameDeclaration(left, right, refs)
            || left.DeclarationAssembly != null && right.DeclarationAssembly != null
                && refs?.SameNominalTypeDefinition(left, right) == true);

    // A diamond may spell the same selected declaration differently. Compare the
    // entire construction, not just the head or its unqualified spelling.
    static bool SameConstruction(TypeNode left, TypeNode right, ReferenceMetadataIndex refs)
    {
        if (left == right) return true;
        bool Same(TypeNode a, TypeNode b) => SameConstruction(a, b, refs);
        bool SameItems(TypeNode[] a, TypeNode[] b) => a == null || b == null ? a == b
            : a.Length == b.Length && a.Zip(b, Same).All(equal => equal);
        return (left, right) switch {
            (TypeNode.Fqn a, TypeNode.Fqn b) => SameDefinition(a, b, refs) && SameItems(a.Args, b.Args),
            (TypeNode.Nullable a, TypeNode.Nullable b) => Same(a.Of, b.Of),
            (TypeNode.Oblivious a, TypeNode.Oblivious b) => Same(a.Of, b.Of),
            (TypeNode.Projection a, TypeNode.Projection b) => a.Variance == b.Variance && Same(a.Of, b.Of),
            (TypeNode.Array a, TypeNode.Array b) => (a with { Elem = b.Elem }) == b && Same(a.Elem, b.Elem),
            (TypeNode.ByRef a, TypeNode.ByRef b) => Same(a.Of, b.Of),
            (TypeNode.Ptr a, TypeNode.Ptr b) => Same(a.Of, b.Of),
            (TypeNode.Fn a, TypeNode.Fn b) => (a with { Ret = b.Ret, Params = b.Params, Recv = b.Recv, Ctx = b.Ctx }) == b
                && Same(a.Ret, b.Ret) && SameItems(a.Params, b.Params) && Same(a.Recv, b.Recv) && SameItems(a.Ctx, b.Ctx),
            _ => false,
        };
    }

    static bool Unify(TypeNode pattern, TypeNode actual, TypeNode[] solved, ReferenceMetadataIndex refs)
    {
        if (pattern is TypeNode.Tv { Scope: "type" } tv && tv.I >= 0 && tv.I < solved.Length)
        {
            if (solved[tv.I] == null) { solved[tv.I] = actual; return true; }
            return SameConstruction(solved[tv.I], actual, refs);
        }
        if (pattern is TypeNode.Fqn pf && actual is TypeNode.Fqn af && SameDefinition(pf, af, refs))
        {
            if (pf.Args == null || af.Args == null) return pf.Args == null && af.Args == null;
            return pf.Args.Length == af.Args.Length && pf.Args.Zip(af.Args, (p, a) => Unify(p, a, solved, refs)).All(x => x);
        }
        if (pattern is TypeNode.Nullable pn && actual is TypeNode.Nullable an) return Unify(pn.Of, an.Of, solved, refs);
        return pattern == actual;
    }


}
