using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using DotKt.Toolchain;

sealed partial class ClrGenericScalarFacades
{
    static TypeNode WithoutNominalNullability(TypeNode type) => type switch {
        TypeNode.Nullable nullable => WithoutNominalNullability(nullable.Of),
        TypeNode.Oblivious oblivious => WithoutNominalNullability(oblivious.Of),
        _ => type,
    };

    static bool NominalInput(TypeNode type) => WithoutNominalNullability(type) is
        TypeNode.Fqn { Assembly: null, ProducerRelative: not true, Args.Length: > 0 };

    static OptionalField<int[]> NominalInputFlags(TypeNode source, BirTypeLowering.PhysicalTypeContext context) =>
        NullableFlags.ComputeValues(source, context.IsValue, NullableFlags.Convention.ClrSignature) is { } flags
            ? OptionalField<int[]>.Of(flags) : default;

    // The source slot selects the nominal definition; the current physical
    // graph proves its relationship to this exact Kotlin carrier slot.
    internal static TypeNode Nominal(TypeNode source, TypeNode physical,
        FBoundStarProjectionErasure.CarrierProjectionContext carriers,
        FBoundStarProjectionErasure.CurrentPhysicalTypeView current,
        BirTypeLowering.PhysicalTypeContext lowering)
    {
        if (!NominalInput(source) || WithoutNominalNullability(source) is not TypeNode.Fqn application
            || WithoutNominalNullability(SignatureValueTypes.Of(physical)) is not TypeNode.Fqn carrier
            || carriers.IsBindingAlias(application)
            || !carriers.IsCarrierOf(application, carrier)) return null;

        var refs = carriers.References;
        var arguments = application.Args;
        IReadOnlyList<BirTypeParameter> sourceParameters, physicalParameters;
        NullableRepresentationFrame layout;
        Type imported = null;
        IBirTypeDeclaration localHead = null;
        if (application.KotlinAssembly != null)
        {
            var selected = refs.DescribeSelectedType(application);
            if (!selected.KotlinAbi || selected.ClrAlias != null || !TopLevelGenericReference(selected.Definition)
                || refs.SelectedValueRepresentation(application) != null
                || refs.TypeKeyOf(selected.Definition) is not { } sourceKey
                || refs.TypeParameterRows(sourceKey) is not { } sourceRows) return null;
            sourceParameters = sourceRows;
            layout = refs.NullableFrameOf(sourceKey);
            // The source TypeDef supplies the Kotlin frame and variance. Its
            // linked executable TypeDef alone owns the CLR constraints.
            imported = refs.PhysicalTypeForProof(application);
            if (!TopLevelGenericReference(imported)) return null;
            physicalParameters = refs.SelectedPhysicalOwnerTypeParameters(imported);
        }
        else
        {
            if (LocalPublicDefinition(application) is not { } declarations
                || declarations.Source.Kind.OrDefault() is not ("class" or "interface")
                || declarations.Source.SemanticOwner.HasValue || declarations.Source.NestedIn.HasValue
                || declarations.Physical.SemanticOwner.HasValue || declarations.Physical.NestedIn.HasValue
                || NullableRepresentationViews.TypeFacts((BirGraphValue)declarations.Source)?.Variances.Values.Any(IsVariant) == true)
                return null;
            localHead = declarations.Physical;
            sourceParameters = TypeParameterFrame.Declarations(declarations.Source).ToArray();
            physicalParameters = TypeParameterFrame.Declarations(localHead).ToArray();
            layout = carriers.ClassApplicationLayout(application);
        }
        if (sourceParameters.Count != arguments.Length || physicalParameters.Count != arguments.Length
            || layout != null && (layout.SourceArity != arguments.Length || layout.RequiresMetadata)
            || sourceParameters.Any(parameter => IsVariant(parameter.Variance.OrDefault()))
            || physicalParameters.Any(parameter => IsVariant(parameter.Variance.OrDefault())
                || parameter.SpecialConstraints.OrEmpty().Length != 0)
            || arguments.Any(argument => argument is not TypeNode.Fqn { Args: null, ProducerRelative: not true })) return null;

        // This slice has no companion arguments to materialize. Keep its
        // declared head and lower its ordinary argument coordinates normally.
        if (BirTypeLowering.LowerPhysicalType(carriers.Rewrite(application, preserveConstructedHead: true),
                lowering, typeArg: false) is not TypeNode.Fqn { Args: { } physicalArguments } exact
            || !(imported != null ? exact.DeclarationAssembly != null && refs.PhysicalTypeForProof(exact) == imported
                : IsSelectedLocal(exact, localHead))
            || physicalArguments.Length != arguments.Length
            || !arguments.Zip(physicalArguments, OrdinaryArgument).All(valid => valid)
            || !physicalParameters.Select((parameter, i) => parameter.Constraints.OrEmpty().All(bound =>
                SatisfiesBound(physicalArguments[i], bound, physicalArguments))).All(valid => valid)
            || !FBoundStarProjectionErasure.IsClrAssignable(exact, carrier, current.Definitions, carriers.References,
                physicalTypes: true)) return null;
        return exact;

        static bool IsVariant(string variance) => variance is "in" or "out";

        static bool TopLevelGenericReference(Type type) =>
            type is { IsVisible: true, IsNested: false, IsValueType: false, IsGenericTypeDefinition: true }
            && (type.IsClass || type.IsInterface);

        (IBirTypeDeclaration Source, IBirTypeDeclaration Physical)? LocalPublicDefinition(TypeNode.Fqn type)
        {
            if (type.DeclarationAssembly != null || type.ProducerRelative == true || carriers.IsBindingAlias(type)
                || !carriers.Preparation.Bindings.SourceDefinitions.TryGetValue(type.Name, out var sourceBinding)
                || !current.Bindings.TryGetValue(type.Name, out var physicalBinding)
                || !ReferenceEquals(sourceBinding, physicalBinding)
                || sourceBinding.Source is not IBirTypeDeclaration authored
                || authored.Generated.OrDefault()
                || !current.Definitions.TryGetValue(type.Name, out var selected)
                || !PublicLocal(authored, selected)
                || selected.Kind.OrDefault() != authored.Kind.OrDefault()
                || authored is BirClassDefinition { Underlying.HasValue: true }
                || selected is BirClassDefinition { Underlying.HasValue: true }) return null;
            return (authored, selected);
        }

        static bool PublicLocal(IBirTypeDeclaration source, IBirTypeDeclaration physical) =>
            (source.RoundtripTypeFacts?.Visibility ?? source.Vis.OrDefault("public")) == "public"
            && physical.Vis.OrDefault("public") == "public";

        bool IsSelectedLocal(TypeNode.Fqn type, IBirTypeDeclaration selected) =>
            type is { DeclarationAssembly: null, ProducerRelative: not true }
            && current.Definitions.TryGetValue(type.Name, out var definition) && ReferenceEquals(definition, selected);

        bool VisibleLocalOwners(IBirTypeDeclaration definition)
        {
            // The placement pass has selected the physical declaring-type edges.
            // A dotted spelling is neither a nesting edge nor a visibility proof.
            if (!definition.NestedIn.HasValue) return !definition.SemanticOwner.HasValue;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (definition.NestedIn.OrDefault() is string owner)
            {
                if (!seen.Add(owner) || !current.Definitions.TryGetValue(owner, out var enclosing)
                    || !current.Bindings.TryGetValue(owner, out var binding)
                    || binding.Source is not IBirTypeDeclaration authored || !PublicLocal(authored, enclosing)) return false;
                definition = enclosing;
            }
            return !definition.SemanticOwner.HasValue;
        }

        static bool VisibleClosedArgument(Type definition) =>
            definition is { IsVisible: true, ContainsGenericParameters: false, IsByRefLike: false };

        bool PublicImportedArgument(Type definition)
        {
            if (!VisibleClosedArgument(definition)) return false;
            var selected = refs.DescribeTypeDef(definition);
            if (selected.ClrAlias != null || selected.KotlinAbi
                && ReferenceMetadataReader.TypeFacts(definition)?.HasFlag(KotlinTypeFlags.Value) == true) return false;
            for (var owner = definition; owner != null; owner = owner.DeclaringType)
                if (refs.DescribeTypeDef(owner).KotlinAbi && ReferenceMetadataReader.TypeFacts(owner)?.Visibility is string visibility
                    && visibility != "public") return false;
            return true;
        }

        bool SatisfiesBound(TypeNode argument, TypeNode bound, TypeNode[] ownerArguments)
        {
            // The physical TypeDef owns these constraints. Close them using
            // its checked argument vector, never a synthesized source bound.
            var closed = FBoundStarProjectionErasure.SubstituteDeclarationTypeArguments(bound, ownerArguments, []);
            var open = false;
            BirGraphNameFields.VisitTypeNodes(closed, type => open |= type is TypeNode.Tv or TypeNode.Projection);
            return !open && FBoundStarProjectionErasure.IsClrAssignable(argument, closed, current.Definitions,
                carriers.References, physicalTypes: true, allowBoxing: true);
        }

        bool OrdinaryArgument(TypeNode logical, TypeNode lowered)
        {
            if (logical is not TypeNode.Fqn sourceAtom
                || BirTypeLowering.CanonicalPhysicalSlotType(lowered) is not TypeNode.Fqn { Args: null } physicalAtom
                || SignatureValueTypes.IsVoid(physicalAtom)
                || carriers.References.SelectedValueRepresentation(sourceAtom) != null) return false;
            if (sourceAtom.DeclarationAssembly != null && physicalAtom.DeclarationAssembly != null
                && refs.FindSelectedType(sourceAtom) is { } selected && PublicImportedArgument(selected)
                && refs.PhysicalTypeForProof(sourceAtom) is { } shipped && VisibleClosedArgument(shipped))
                return refs.PhysicalTypeForProof(physicalAtom) == shipped;
            if (LocalPublicDefinition(sourceAtom) is { } local && IsSelectedLocal(physicalAtom, local.Physical))
                return (local.Physical is BirEnumDefinition || local.Physical.Kind.OrDefault() is "class" or "interface")
                    && TypeParameterFrame.Count(local.Source) == 0 && TypeParameterFrame.Count(local.Physical) == 0
                    && VisibleLocalOwners(local.Physical);

            // Scope-free primitive vocabulary has an authoritative CLI atom.
            // In particular, the bottom type's Object storage is not an exact
            // ordinary argument and a local homonym is not core vocabulary.
            return sourceAtom.DeclarationAssembly == null && !current.Definitions.ContainsKey(sourceAtom.Name)
                && BirTypeLowering.UsesCompilerVocabulary(sourceAtom) && sourceAtom.Name != "kotlin.Nothing"
                && BirTypeLowering.IsKotlinBuiltinValueVocabulary(sourceAtom.Name)
                && BirTypeLowering.CanonicalExpressionResult(sourceAtom) is TypeNode.Fqn primitive
                && ExactReferenceTypeName.IsPrimitiveName(primitive.Name) && primitive.Name == physicalAtom.Name
                && (physicalAtom.DeclarationAssembly == null
                    || carriers.References.ResolvesToCoreType(physicalAtom.Name, physicalAtom.DeclarationAssembly));
        }
    }
}
