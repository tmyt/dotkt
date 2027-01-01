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
        IReadOnlyList<BirTypeParameter> parameters;
        NullableRepresentationFrame layout;
        Type imported = null;
        if (application.KotlinAssembly != null)
        {
            var selected = refs.DescribeSelectedType(application);
            if (!selected.KotlinAbi || selected.ClrAlias != null
                || selected.Definition is not { IsVisible: true, IsNested: false, IsValueType: false, IsGenericTypeDefinition: true } definition
                || !definition.IsClass && !definition.IsInterface) return null;
            imported = definition;
            (parameters, layout) = refs.SourceOwnerParameters(application);
        }
        else
        {
            if (LocalPublicReference(application) is not { } emitted) return null;
            parameters = TypeParameterFrame.Declarations(emitted).ToArray();
            layout = carriers.ClassApplicationLayout(application);
        }
        if (parameters.Count != arguments.Length
            || layout != null && (layout.SourceArity != arguments.Length || layout.RequiresMetadata)
            || parameters.Any(parameter => parameter.Variance.OrDefault() is "in" or "out"
                || parameter.SpecialConstraints.OrEmpty().Length != 0)
            || arguments.Any(argument => argument is not TypeNode.Fqn { Args: null, ProducerRelative: not true })) return null;

        // This slice has no companion arguments to materialize. Keep its
        // declared head and lower its ordinary argument coordinates normally.
        if (BirTypeLowering.LowerPhysicalType(carriers.Rewrite(application, preserveConstructedHead: true),
                lowering, typeArg: false) is not TypeNode.Fqn { Args: { } physicalArguments } exact
            || !(imported != null ? refs.FindSelectedType(exact) == imported
                : refs.SameNominalTypeDefinition(application, exact))
            || physicalArguments.Length != arguments.Length
            || !arguments.Zip(physicalArguments, OrdinaryArgument).All(valid => valid)
            || !parameters.Select((parameter, i) => parameter.Constraints.OrEmpty().All(bound =>
                SatisfiesBound(physicalArguments[i], bound, physicalArguments))).All(valid => valid)
            || !FBoundStarProjectionErasure.IsClrAssignable(exact, carrier, current.Definitions, carriers.References,
                physicalTypes: true)) return null;
        return exact;

        IBirTypeDeclaration LocalPublicReference(TypeNode.Fqn type)
        {
            if (type.DeclarationAssembly != null || type.ProducerRelative == true || carriers.IsBindingAlias(type)
                || !carriers.Preparation.Bindings.SourceDefinitions.TryGetValue(type.Name, out var sourceBinding)
                || !current.Bindings.TryGetValue(type.Name, out var physicalBinding)
                || !ReferenceEquals(sourceBinding, physicalBinding)
                || sourceBinding.Source is not IBirTypeDeclaration authored
                || authored.Kind.OrDefault() is not ("class" or "interface")
                || (authored.RoundtripTypeFacts?.Visibility ?? authored.Vis.OrDefault("public")) != "public"
                || authored.Generated.OrDefault() || authored.SemanticOwner.HasValue || authored.NestedIn.HasValue
                || !current.Definitions.TryGetValue(type.Name, out var selected)
                || selected.Vis.OrDefault("public") != "public"
                || selected.Kind.OrDefault() != authored.Kind.OrDefault()
                || selected is BirClassDefinition { Underlying.HasValue: true }) return null;
            return selected;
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
                && refs.FindSelectedType(sourceAtom) is { IsVisible: true, ContainsGenericParameters: false, IsByRefLike: false } selected)
                return refs.FindSelectedType(physicalAtom) == selected;
            if (physicalAtom.DeclarationAssembly == null &&
                carriers.References.SameNominalTypeDefinition(sourceAtom, physicalAtom)
                && LocalPublicReference(sourceAtom) is { } local)
                return TypeParameterFrame.Count(local) == 0;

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
