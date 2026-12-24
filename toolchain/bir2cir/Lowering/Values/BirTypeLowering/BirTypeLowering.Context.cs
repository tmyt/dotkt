using DotKt.Bir;

static partial class BirTypeLowering
{
    internal readonly record struct SelectedKotlinRepresentation(string MetadataName, ClrAliasBinding AliasBinding,
        NullableRepresentationFrame Frame)
    {
        internal string Alias => AliasBinding?.Name;
    }

    // The immutable invocation header refers to the existing authoritative maps.
    // Neither the scalar engine nor the actual/shadow projections install ambient
    // state or recollect a semantic catalog from the graph being rewritten.
    internal sealed class PhysicalTypeContext
    {
        static readonly IReadOnlyDictionary<string, string> EmptyNames = new Dictionary<string, string>(StringComparer.Ordinal);
        static readonly IReadOnlySet<string> EmptyLocals = new HashSet<string>(StringComparer.Ordinal);
        static readonly IReadOnlyDictionary<string, IReadOnlyList<TypeNode.Fqn>> EmptyMarkers =
            new Dictionary<string, IReadOnlyList<TypeNode.Fqn>>(StringComparer.Ordinal);

        internal bool RefBuild { get; }
        internal ReferenceMetadataIndex References { get; }
        internal IReadOnlyDictionary<string, string> Aliases { get; }
        internal ValueTypeOracle IsValue { get; }
        readonly IReadOnlyDictionary<string, string> physicalNames;
        internal IReadOnlyDictionary<string, string> PhysicalNames => physicalNames ?? References?.Vocabulary.PhysicalTypeNames ?? EmptyNames;
        internal IReadOnlySet<string> LocalNames { get; }
        internal IReadOnlyDictionary<string, NullableRepresentationFrame> NullableFrames { get; }
        bool SourceApplications { get; init; }
        internal IReadOnlyDictionary<string, IReadOnlyList<TypeNode.Fqn>> InterfaceMarkers { get; }
        internal string File { get; }

        internal PhysicalTypeContext(ReferenceMetadataIndex references, bool refBuild = false,
            IReadOnlyDictionary<string, string> aliases = null,
            ValueTypeOracle isValue = null, IReadOnlyDictionary<string, string> physicalNames = null,
            IReadOnlySet<string> localTypes = null,
            IReadOnlyDictionary<string, NullableRepresentationFrame> nullableFrames = null,
            IReadOnlyDictionary<string, IReadOnlyList<TypeNode.Fqn>> interfaceMarkers = null, string file = null,
            bool includeFrames = true)
        {
            RefBuild = refBuild;
            References = references;
            Aliases = aliases ?? references?.Vocabulary.Aliases ?? EmptyNames;
            IsValue = isValue ?? (references == null ? _ => false : references.IsValueType);
            this.physicalNames = physicalNames;
            LocalNames = localTypes ?? EmptyLocals;
            NullableFrames = nullableFrames ?? (includeFrames ? references?.Vocabulary.NullableFrames : null);
            InterfaceMarkers = interfaceMarkers ?? EmptyMarkers;
            File = string.IsNullOrEmpty(file) ? "<unknown>" : file;
        }

        // Source applications precede companion insertion. Neither vocabulary
        // aliases nor selected imports have companion arguments at any depth.
        internal static PhysicalTypeContext ForSourceApplications(ReferenceMetadataIndex references) =>
            new(references, includeFrames: false) { SourceApplications = true };

        internal SelectedKotlinRepresentation SelectedKotlinType(TypeNode.Fqn owner)
        {
            var selected = (References ?? throw new InvalidOperationException(
                $"The selected Kotlin classifier '{owner.Name}' requires a reference catalog")).SelectedKotlinType(owner);
            return SourceApplications ? selected with { Frame = null } : selected;
        }

        internal string Alias(TypeNode.Fqn owner) => owner switch {
            { Assembly: not null } => null,
            { KotlinAssembly: not null } => SelectedKotlinType(owner).Alias,
            _ when References != null && References.TryGetLocalTypeAlias(owner, out var alias, out _) => alias,
            _ => Aliases.GetOwnerOrDefault(owner),
        };
    }

    internal enum PhysicalSlotRole { Value, Return, Owner, Delegate, GenericArgument }

    internal static string PrimitiveArrayElement(TypeNode.Fqn owner) =>
        UsesCompilerVocabulary(owner) && PrimArrayElem.TryGetValue(owner.Name, out var element) ? element : null;

    internal static bool UsesCompilerVocabulary(TypeNode.Fqn type) => type.Assembly == null
        && (type.KotlinAssembly == null || DotKt.Toolchain.ManagedReferenceCatalog.PhysicalAssemblyName(type.KotlinAssembly)
            == DotKt.Toolchain.ManagedReferenceCatalog.StdlibAssemblyName(metadataBuild: false));

    internal static bool IsKotlinUnitToken(TypeNode type) =>
        type is TypeNode.Fqn { Name: "kotlin.Unit", Args: null } unit && UsesCompilerVocabulary(unit);

    internal static TypeNode LowerSlot(TypeNode type, PhysicalTypeContext context, PhysicalSlotRole role,
        bool force = false)
    {
        ArgumentNullException.ThrowIfNull(context);
        // These are positional entry rules into one recursion, not alternate
        // alias/head/native/delegate implementations. Value-returning ret slots
        // explicitly choose Value instead of acquiring Kotlin's Unit convention.
        if (role == PhysicalSlotRole.Return && IsKotlinUnitToken(type))
            return VoidType;
        if (role == PhysicalSlotRole.Owner && type is TypeNode.Fqn { Args: null } owner
            && UsesCompilerVocabulary(owner) && PrimArrayElem.ContainsKey(owner.Name)) return owner;
        if (role == PhysicalSlotRole.Delegate && type is TypeNode.Fn function)
            return LowerFnDelegate(function, context, force);
        return LowerType(type, context, force, typeArg: role == PhysicalSlotRole.GenericArgument);
    }
}
