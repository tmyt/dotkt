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
        TypeNode.Fqn { DeclarationAssembly: null, ProducerRelative: not true, Args.Length: > 0 };

    static OptionalField<int[]> NominalInputFlags(TypeNode source, BirTypeLowering.PhysicalTypeContext context) =>
        NullableFlags.ComputeValues(source, context.IsValue, NullableFlags.Convention.ClrSignature) is { } flags
            ? OptionalField<int[]>.Of(flags) : default;

    // The source slot selects the nominal definition; the current physical
    // graph proves its relationship to this exact Kotlin carrier slot.
    internal static TypeNode Nominal(TypeNode source, TypeNode physical, bool input,
        FBoundStarProjectionErasure.CarrierProjectionContext carriers,
        FBoundStarProjectionErasure.CurrentPhysicalTypeView current,
        BirTypeLowering.PhysicalTypeContext lowering)
    {
        if ((input ? WithoutNominalNullability(source) : source) is not TypeNode.Fqn { Args.Length: > 0 } application
            || (input ? WithoutNominalNullability(SignatureValueTypes.Of(physical)) : physical) is not TypeNode.Fqn carrier
            || LocalPublicReference(application, allowInterface: input) is not { } emitted
            || !carriers.IsCarrierOf(application, carrier)) return null;

        var arguments = application.Args;
        var parameters = TypeParameterFrame.Declarations(emitted).ToArray();
        var layout = carriers.ClassApplicationLayout(application);
        if (parameters.Length != arguments.Length
            || layout != null && (layout.SourceArity != arguments.Length || layout.RequiresMetadata)
            || parameters.Any(parameter => parameter.Variance.OrDefault() is "in" or "out"
                || !input && parameter.Constraints.OrEmpty().Length != 0 || parameter.SpecialConstraints.OrEmpty().Length != 0)
            || arguments.Any(argument => argument is not TypeNode.Fqn { Args: null, ProducerRelative: not true })) return null;

        // This slice has no companion arguments to materialize. Keep its
        // declared head and lower its ordinary argument coordinates normally.
        if (BirTypeLowering.LowerPhysicalType(carriers.Rewrite(application, preserveConstructedHead: true),
                lowering, typeArg: false) is not TypeNode.Fqn { Args: { } physicalArguments } exact
            || !carriers.References.SameNominalTypeDefinition(application, exact)
            || physicalArguments.Length != arguments.Length
            || !arguments.Zip(physicalArguments, OrdinaryArgument).All(valid => valid)
            || !parameters.Select((parameter, i) => parameter.Constraints.OrEmpty().All(bound =>
                SatisfiesBound(physicalArguments[i], bound, physicalArguments))).All(valid => valid)
            || !FBoundStarProjectionErasure.IsClrAssignable(exact, carrier, current.Definitions, carriers.References,
                physicalTypes: true)) return null;
        return exact;

        IBirTypeDeclaration LocalPublicReference(TypeNode.Fqn type, bool allowInterface)
        {
            // Absent visibility on an ordinary TypeDef is the same public
            // default consumed by the emitter. Retain the older, class-only
            // proof for results without admitting new output conversions.
            string defaultVisibility = allowInterface ? "public" : null;
            if (type.DeclarationAssembly != null || type.ProducerRelative == true || carriers.IsBindingAlias(type)
                || !carriers.Preparation.Bindings.SourceDefinitions.TryGetValue(type.Name, out var sourceBinding)
                || !current.Bindings.TryGetValue(type.Name, out var physicalBinding)
                || !ReferenceEquals(sourceBinding, physicalBinding)
                || sourceBinding.Source is not IBirTypeDeclaration authored
                || authored.Kind.OrDefault() != "class" && !(allowInterface && authored.Kind.OrDefault() == "interface")
                || (authored.RoundtripTypeFacts?.Visibility ?? authored.Vis.OrDefault(defaultVisibility)) != "public"
                || authored.Generated.OrDefault() || authored.SemanticOwner.HasValue || authored.NestedIn.HasValue
                || !current.Definitions.TryGetValue(type.Name, out var selected)
                || selected.Vis.OrDefault(defaultVisibility) != "public"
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
                && carriers.References.SameNominalTypeDefinition(sourceAtom, physicalAtom))
                return carriers.References.FindSelectedType(physicalAtom) is
                    { IsVisible: true, ContainsGenericParameters: false, IsByRefLike: false };
            if (input && physicalAtom.DeclarationAssembly == null &&
                carriers.References.SameNominalTypeDefinition(sourceAtom, physicalAtom)
                && LocalPublicReference(sourceAtom, allowInterface: true) is { } local)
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
