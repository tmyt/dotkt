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

    internal static TypeNode.Fqn SelectRelatedNativeApplication(TypeNode.Fqn application, ReferenceMetadataIndex refs,
        IReadOnlyDictionary<string, SupertypeGraph.Def> hierarchy, Func<TypeNode.Tv, TypeNode.Tv> facet,
        Action<TypeNode.Tv, TypeNode[]> requirePrimary = null)
    {
        if (application is not { Assembly: not null, Args.Length: > 0 }
            || refs.ResolveForeignProjectionType(application) is not { IsGenericTypeDefinition: true }) return null;
        BirTypeParameter[] Formals(TypeNode.Fqn head) => head.DeclarationAssembly != null &&
            refs.ResolveForeignProjectionType(head) is { IsGenericTypeDefinition: true } definition
            ? definition.GetGenericArguments().Select(refs.SelectedNativeTypeParameter).ToArray() : null;
        var plan = new NativeWitnessApplication(application, refs, Formals,
            type => StripSourceNullability(type) is TypeNode.Fqn bound
                && !IsReferenceRoot(bound, refs, physicalTypes: true) && refs.IsClassType(bound),
            tv => facet(tv) != null,
            head => SupertypeGraph.ReachableFromClass(head, hierarchy, refs).Select(edge => edge.spec),
            (a, b) => SameNativeWitnessDeclaration(a, b, refs, head => hierarchy.ContainsKey(head.Name)));
        if (!plan.HasRelations) return null;
        if (requirePrimary != null)
            plan.VisitUses(Formals, (_, original, primary, bounds) => {
                if (primary) requirePrimary(original, bounds);
            });
        return (TypeNode.Fqn)plan.Project(tv => facet(tv));
    }

    // A directly transported dependent native construction can provide
    // evidence for its own CLR constraint without restricting other uses of
    // the same Kotlin binders. Read the relation from the selected TypeDef.
    internal static BirTypeParameter[] SelectedDependentNativeFormals(TypeNode.Fqn application, ReferenceMetadataIndex refs,
        bool requireDistinct = true)
    {
        if (application.DeclarationAssembly == null ||
            refs.ResolveForeignProjectionType(application) is not { IsGenericTypeDefinition: true } definition) return null;
        var rows = definition.GetGenericArguments().Select(refs.SelectedNativeTypeParameter).ToArray();
        // This group transports sibling witnesses, not additional nominal,
        // special or nested CLR constraints.
        if (rows.Any(row => row.SpecialConstraints.OrEmpty().Length != 0 ||
            row.Constraints.OrEmpty().Any(bound => bound is not TypeNode.Tv { Scope: "type" }))) return null;
        if (requireDistinct ? RelatedNativeBinders(application, rows).Count == 0 :
            !rows.Any(row => row.Constraints.OrEmpty().Length != 0)) return null;
        return rows;
    }

    internal static HashSet<int> RelatedNativeBinders(TypeNode.Fqn application, BirTypeParameter[] rows)
    {
        var result = new HashSet<int>();
        for (var i = 0; i < rows.Length; i++)
        {
            if (application.Args[i] is not TypeNode.Tv { Scope: "method" } lower) continue;
            foreach (var bound in rows[i].Constraints.OrEmpty().OfType<TypeNode.Tv>())
                if (application.Args[bound.I] is TypeNode.Tv { Scope: "method" } upper && lower.I != upper.I)
                { result.Add(lower.I); result.Add(upper.I); }
        }
        return result;
    }

    // One native use can couple occurrences of a source variable while a
    // different argument or interface still uses its independent witness.
    sealed class NativeWitnessApplication
    {
        const string Facet = "witness-facet";
        readonly TypeNode.Fqn provisional;
        readonly List<TypeNode.Tv> variables = [];
        readonly HashSet<int> primary = [];
        internal bool HasRelations { get; }

        internal NativeWitnessApplication(TypeNode.Fqn application, ReferenceMetadataIndex refs,
            Func<TypeNode.Fqn, BirTypeParameter[]> formals, Func<TypeNode, bool> isClass,
            Func<TypeNode.Tv, bool> canSplit,
            Func<TypeNode.Fqn, IEnumerable<TypeNode.Fqn>> ancestors, Func<TypeNode.Fqn, TypeNode.Fqn, bool> sameDeclaration)
        {
            provisional = (TypeNode.Fqn)CapturedGenericInvocation.Map(application, tv => {
                if (!canSplit(tv)) return tv;
                variables.Add(tv);
                return new TypeNode.Tv(Facet, variables.Count - 1);
            }, (head, i) => StripSourceNullability(head.Args[i]) is TypeNode.Tv
                && formals(head) is { } rows && rows.Length == head.Args.Length
                && RequiresClassWitness(rows, head.Args, i, isClass));
            if (variables.Count == 0) return;

            var required = new List<List<(int Left, int Right)[]>>();
            VisitApplications(provisional, formals, (head, index, row) => {
                var argument = StripSourceNullability(head.Args[index]);
                foreach (var constraint in row.Constraints.OrEmpty())
                {
                    var bound = StripSourceNullability(SupertypeGraph.SubstOwnerTvs(constraint, head.Args));
                    // A dependent CLR formal can ask two occurrences of the same
                    // Kotlin parameter for a subtype relation. Independently borrowed
                    // witnesses have no such guarantee; use the same witness.
                    if (argument is TypeNode.Tv lower && bound is TypeNode.Tv upper)
                    {
                        var dependent = new List<(int, int)>();
                        if (Match(argument, bound, dependent) && dependent.Count != 0)
                            required.Add([dependent.ToArray()]);
                        else if (Original(lower) != Original(upper))
                        {
                            // B : A is declared on the ordinary arguments. Independently
                            // projected carriers need not have that subtype relation.
                            if (lower.Scope == Facet) required.Add([[(lower.I, -1)]]);
                            if (upper.Scope == Facet) required.Add([[(upper.I, -1)]]);
                        }
                        continue;
                    }
                    if (argument is not TypeNode.Fqn { Args.Length: > 0 } actual
                        || bound is not TypeNode.Fqn { Args.Length: > 0 } expected) continue;
                    var paths = new List<(int Left, int Right)[]>();
                    foreach (var ancestor in ancestors(actual))
                    {
                        if (!sameDeclaration(ancestor, expected) || !refs.CanCompareInvariantArguments(expected, ancestor)) continue;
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
            HasRelations = relations.Length != 0;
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
                if (left is TypeNode.Array x && right is TypeNode.Array y)
                    return x.Rank == y.Rank && x.SzArray == y.SzArray && Match(x.Elem, y.Elem, equations);
                return left is TypeNode.Fqn a && right is TypeNode.Fqn b && sameDeclaration(a, b)
                    && (a.Args?.Length ?? 0) == (b.Args?.Length ?? 0)
                    && (a.Args ?? []).Zip(b.Args ?? []).All(pair => Match(pair.First, pair.Second, equations));
            }
        }

        TypeNode.Tv Original(TypeNode.Tv variable) => variable.Scope == Facet ? variables[variable.I] : variable;

        internal TypeNode Project(Func<TypeNode.Tv, TypeNode> facet) => CapturedGenericInvocation.Map(provisional, tv =>
            tv.Scope != Facet ? tv : primary.Contains(tv.I) ? Original(tv) : facet(Original(tv)));

        internal void VisitUses(Func<TypeNode.Fqn, BirTypeParameter[]> formals, Action<TypeNode.Fqn, TypeNode.Tv, bool, TypeNode[]> visit)
        {
            VisitApplications(provisional, formals, (head, index, row) => {
                if (StripSourceNullability(head.Args[index]) is not TypeNode.Tv tv || tv.Scope is not ("type" or "method" or Facet)) return;
                visit(head, Original(tv), tv.Scope != Facet || primary.Contains(tv.I), ClosedBounds(head, row));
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
