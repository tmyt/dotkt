using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CapturedGenericInvocation
{
    internal sealed record MethodBinding(ContainerBinding Container, BirFunctionDeclaration Method);

    internal sealed class ContainerBinding
    {
        internal readonly string Name, Kind;
        internal readonly int Position;
        internal BirGraphValue Source;
        internal OptionalField<BirFunctionDeclaration[]> SourceMethods;
        internal BirFunctionDeclaration[] SourceOccurrences;
        internal (string Name, bool Static)[] SourceHeaders;
        internal IBirTypeDeclaration Type;
        internal ContainerBinding(BirGraphValue node, int position, string name)
        {
            Source = node; Position = position; Name = name;
            Kind = node is IBirTypeDeclaration type ? type.Kind.OrDefault() : null;
            SourceMethods = CurrentMethods(node);
            SourceOccurrences = SourceMethods.OrEmpty().ToArray();
            SourceHeaders = SourceOccurrences.Select(method => (method.Name.OrDefault(), method.Static.OrDefault())).ToArray();
        }
    }

    internal sealed class RootBinding
    {
        internal readonly ContainerBinding File;
        internal readonly ContainerBinding[] Types;
        internal BirFileDeclaration Source;
        internal OptionalField<IBirTypeDeclaration[]> SourceTypes;
        internal IBirTypeDeclaration[] SourceOccurrences;
        internal RootBinding(BirFileDeclaration root)
        {
            Source = root; File = new(root, -1, root.FileClass.OrDefault());
            SourceTypes = root.Types; SourceOccurrences = root.Types.OrEmpty().ToArray();
            Types = SourceOccurrences.Select((type, index) => new ContainerBinding((BirGraphValue)type, index, type.Name.OrDefault())).ToArray();
        }
    }

    internal sealed class PendingDeclarations
    {
        internal RootBinding[] Roots;
        internal readonly Dictionary<string, ContainerBinding> Types = new(StringComparer.Ordinal);
        internal readonly bool FlattenMissingOwners;
        internal PendingDeclarations(RootBinding[] roots, bool flatten) { Roots = roots; FlattenMissingOwners = flatten; }
    }

    // Freeze membership, not source IDs: metadata consumes the IDs before
    // physical invocation, but the selected MethodDef occurrences continue.
    internal static PendingDeclarations PrepareLocalDeclarations(IReadOnlyList<BirFileDeclaration> roots, bool flattenMissingOwners)
    {
        var pending = new PendingDeclarations(roots.Select(root => new RootBinding(root)).ToArray(), flattenMissingOwners);
        foreach (var root in pending.Roots)
            foreach (var type in root.Types) pending.Types[type.Name] = type;
        return pending;
    }

    static OptionalField<BirFunctionDeclaration[]> CurrentMethods(BirGraphValue owner) => owner switch {
        BirFileDeclaration file => file.Methods,
        IBirTypeDeclaration type => type.Methods,
        _ => throw FrontierMismatch(),
    };

    static bool SameVector<T>(OptionalField<T[]> current, OptionalField<T[]> captured, T[] occurrences) where T : class
        => current.IsPresent == captured.IsPresent && current.IsNull == captured.IsNull
            && (!current.HasValue || ReferenceEquals(current.Value, captured.Value)
                && current.Value.SequenceEqual(occurrences, ReferenceEqualityComparer.Instance));

    // Native operations and declaration/base slots are now bound on these SAME
    // owning records. Validate the original complete vectors before releasing
    // any staged anchor; a metadata ID is not permission to replace a record.
    internal static PreparedInvocation BindPhysicalDeclarations(PendingDeclarations pending,
        IReadOnlyList<BirFileDeclaration> typedRoots, Func<TypeNode, TypeNode.Fqn> captureConstruction = null,
        ExternalGenericConstraintValidation.Prepared constraintValidation = null, Func<BirStaticFieldGet> unitValue = null)
    {
        if (pending.Roots == null || pending.Roots.Length != typedRoots.Count) throw FrontierMismatch();
        var declarations = new Dictionary<MethodDefinitionIdentity, MethodBinding>();
        var occurrences = new HashSet<BirGraphValue>(ReferenceEqualityComparer.Instance);
        for (var index = 0; index < pending.Roots.Length; index++)
        {
            var original = pending.Roots[index]; var root = typedRoots[index];
            if (!ReferenceEquals(original.Source, root) || !ReferenceEquals(original.File.Source, root)
                || root.FileClass.OrDefault() != original.File.Name
                || !SameVector(root.Types, original.SourceTypes, original.SourceOccurrences)) throw FrontierMismatch();
            Validate(original.File);
            foreach (var type in original.Types)
            {
                var actual = root.Types.Value[type.Position];
                if (!ReferenceEquals(type.Source, actual) || actual.Name.OrDefault() != type.Name
                    || actual.Kind.OrDefault() != type.Kind) throw FrontierMismatch();
                Validate(type);
            }
        }

        // No mutation above: a refused completion leaves the staging anchors intact.
        foreach (var original in pending.Roots)
        {
            foreach (var type in original.Types) type.Type = (IBirTypeDeclaration)type.Source;
            Release(original.File);
            foreach (var type in original.Types) Release(type);
            original.Source = null; original.SourceTypes = default; original.SourceOccurrences = null;
        }
        pending.Roots = null;
        return new PreparedInvocation(declarations, pending.Types, pending.FlattenMissingOwners,
            TypedPhysicalValueCoercion.ResultTypeOracle(typedRoots), captureConstruction, constraintValidation,
            new(() => SupertypeGraph.CollectSource(typedRoots)), unitValue);

        void Validate(ContainerBinding original)
        {
            if (!occurrences.Add(original.Source)
                || !SameVector(CurrentMethods(original.Source), original.SourceMethods, original.SourceOccurrences)) throw FrontierMismatch();
            for (var index = 0; index < original.SourceOccurrences.Length; index++)
            {
                var actual = original.SourceOccurrences[index];
                if (!occurrences.Add(actual) || actual.Name.OrDefault() != original.SourceHeaders[index].Name
                    || actual.Static.OrDefault() != original.SourceHeaders[index].Static) throw FrontierMismatch();
                if (actual.LocalMethodDefinition is { } selected && !declarations.TryAdd(selected, new(original, actual)))
                    throw FrontierMismatch();
            }
        }
        static void Release(ContainerBinding binding)
        {
            binding.Source = null; binding.SourceMethods = default;
            binding.SourceOccurrences = null; binding.SourceHeaders = null;
        }
    }

    static InvalidOperationException FrontierMismatch() => new("Captured declaration membership changed across its owning frontier");
}
