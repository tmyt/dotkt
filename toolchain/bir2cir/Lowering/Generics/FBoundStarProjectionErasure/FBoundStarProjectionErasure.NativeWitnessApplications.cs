using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    static bool SameNativeWitnessDeclaration(TypeNode.Fqn a, TypeNode.Fqn b, ReferenceMetadataIndex refs, Func<TypeNode.Fqn, bool> local)
    {
        bool IsLocal(TypeNode.Fqn t) => t.DeclarationAssembly == null && local(t);
        if (IsLocal(a) || IsLocal(b)) return IsLocal(a) && IsLocal(b) && a.Name == b.Name;
        return refs.SameNativeDeclaration(a, b);
    }

    // One native use can couple occurrences of a source variable while a
    // different argument or interface still uses its independent witness.
    sealed class NativeWitnessApplication
    {
        const string Facet = "witness-facet";
        readonly TypeNode.Fqn provisional;
        readonly List<TypeNode.Tv> variables = [];
        readonly HashSet<int> primary = [];

        internal NativeWitnessApplication(TypeNode.Fqn application, ReferenceMetadataIndex refs,
            Func<TypeNode.Fqn, BirTypeParameter[]> formals, Func<TypeNode, bool> isClass,
            Func<TypeNode.Tv, bool> canSplit,
            Func<TypeNode.Fqn, IEnumerable<TypeNode.Fqn>> ancestors, Func<TypeNode.Fqn, TypeNode.Fqn, bool> sameDeclaration,
            Func<int, TypeNode[], bool> usesPrimary = null)
        {
            provisional = (TypeNode.Fqn)CapturedGenericInvocation.Map(application, tv => {
                if (tv.Scope != "type" || !canSplit(tv)) return tv;
                variables.Add(tv);
                return new TypeNode.Tv(Facet, variables.Count - 1);
            }, (head, i) => StripSourceNullability(head.Args[i]) is TypeNode.Tv { Scope: "type" }
                && formals(head) is { } rows && rows.Length == head.Args.Length
                && RequiresClassWitness(rows, head.Args, i, isClass));
            if (variables.Count == 0) return;

            var required = new List<List<(int Left, int Right)[]>>();
            VisitApplications(provisional, formals, (head, index, row) => {
                if (usesPrimary != null && StripSourceNullability(head.Args[index]) is TypeNode.Tv { Scope: Facet } occurrence
                    && usesPrimary(Original(occurrence).I, ClosedBounds(head, row))) primary.Add(occurrence.I);
                if (StripSourceNullability(head.Args[index]) is not TypeNode.Fqn { Args.Length: > 0 } actual) return;
                foreach (var constraint in row.Constraints.OrEmpty())
                {
                    if (StripSourceNullability(SupertypeGraph.SubstOwnerTvs(constraint, head.Args)) is not TypeNode.Fqn { Args.Length: > 0 } expected
                        || !refs.IsInvariantForeignConstruction(expected)) continue;
                    var paths = new List<(int Left, int Right)[]>();
                    foreach (var ancestor in ancestors(actual))
                    {
                        var equations = new List<(int, int)>();
                        if (!Match(ancestor, expected, equations)) continue;
                        paths.Add(equations.ToArray());
                        if (equations.Count == 0) break;
                    }
                    if (paths.Count != 0) required.Add(paths);
                }
            });

            // Preserve all equalities along the chosen paths. A relation
            // between two facets also follows either facet if it is joined
            // to the primary by a different bound.
            var relations = required.Select(paths => paths.MinBy(path =>
                path.Count(pair => pair.Left < 0 || pair.Right < 0))).SelectMany(path => path).ToArray();
            bool changed;
            do
            {
                changed = false;
                foreach (var (left, right) in relations)
                {
                    if (left >= 0 && (right < 0 || primary.Contains(right))) changed |= primary.Add(left);
                    if (right >= 0 && (left < 0 || primary.Contains(left))) changed |= primary.Add(right);
                }
            } while (changed);

            bool Match(TypeNode left, TypeNode right, List<(int, int)> equations)
            {
                left = StripSourceNullability(left);
                right = StripSourceNullability(right);
                if (left == right) return true;
                if (left is TypeNode.Tv l && right is TypeNode.Tv r && Original(l) == Original(r))
                {
                    equations.Add((l.Scope == Facet ? l.I : -1, r.Scope == Facet ? r.I : -1));
                    return true;
                }
                return left is TypeNode.Fqn a && right is TypeNode.Fqn b && sameDeclaration(a, b)
                    && (a.Args?.Length ?? 0) == (b.Args?.Length ?? 0)
                    && (a.Args ?? []).Zip(b.Args ?? []).All(pair => Match(pair.First, pair.Second, equations));
            }
        }

        TypeNode.Tv Original(TypeNode.Tv variable) => variable.Scope == Facet ? variables[variable.I] : variable;

        internal TypeNode Project(Func<TypeNode.Tv, TypeNode> facet) => CapturedGenericInvocation.Map(provisional, tv =>
            tv.Scope != Facet ? tv : primary.Contains(tv.I) ? Original(tv) : facet(Original(tv)));

        internal void VisitUses(Func<TypeNode.Fqn, BirTypeParameter[]> formals, Action<TypeNode.Fqn, int, bool, TypeNode[]> visit)
        {
            VisitApplications(provisional, formals, (head, index, row) => {
                if (StripSourceNullability(head.Args[index]) is not TypeNode.Tv tv || tv.Scope is not ("type" or Facet)) return;
                visit(head, Original(tv).I, tv.Scope == "type" || primary.Contains(tv.I), ClosedBounds(head, row));
            });
        }

        TypeNode[] ClosedBounds(TypeNode.Fqn head, BirTypeParameter row)
        {
            var bounds = row.Constraints.OrEmpty();
            if (bounds.Length == 0) return bounds;
            var args = head.Args.Select(arg => CapturedGenericInvocation.Map(arg, value => Original(value))).ToArray();
            return bounds.Select(bound => SupertypeGraph.SubstOwnerTvs(bound, args)).ToArray();
        }

        static void VisitApplications(TypeNode.Fqn root, Func<TypeNode.Fqn, BirTypeParameter[]> formals,
            Action<TypeNode.Fqn, int, BirTypeParameter> visit) => BirGraphNameFields.VisitTypeNodes(root, node => {
                if (node is not TypeNode.Fqn { Args.Length: > 0 } head || formals(head) is not { } rows
                    || rows.Length != head.Args.Length) return;
                for (int i = 0; i < rows.Length; i++) visit(head, i, rows[i]);
            });
    }
}
