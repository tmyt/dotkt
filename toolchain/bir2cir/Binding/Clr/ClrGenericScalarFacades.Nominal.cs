using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using DotKt.Toolchain;

sealed partial class ClrGenericScalarFacades
{
    // The source slot selects the nominal definition; the current physical
    // graph proves its relationship to this exact Kotlin carrier slot.
    internal static TypeNode Nominal(TypeNode source, TypeNode physical,
        FBoundStarProjectionErasure.CarrierProjectionContext carriers,
        FBoundStarProjectionErasure.CurrentPhysicalTypeView current,
        BirTypeLowering.PhysicalTypeContext lowering)
    {
        if (source is not TypeNode.Fqn { DeclarationAssembly: null, ProducerRelative: not true, Args.Length: > 0 } application
            || physical is not TypeNode.Fqn carrier
            || !carriers.Preparation.Bindings.SourceDefinitions.TryGetValue(application.Name, out var sourceBinding)
            || !current.Bindings.TryGetValue(application.Name, out var currentBinding)
            || !ReferenceEquals(sourceBinding, currentBinding)
            || sourceBinding.Source is not BirClassDefinition authored || authored.Kind.OrDefault() != "class"
            || (authored.RoundtripTypeFacts?.Visibility ?? authored.Vis.OrDefault()) != "public" || authored.Generated.OrDefault()
            || authored.SemanticOwner.HasValue || authored.NestedIn.HasValue
            || current.Definitions[application.Name] is not BirClassDefinition emitted
            || emitted.Vis.OrDefault() != "public" || carriers.IsBindingAlias(application)
            || !carriers.IsCarrierOf(application, carrier)) return null;

        var arguments = application.Args;
        var parameters = TypeParameterFrame.Declarations(emitted).ToArray();
        var layout = carriers.ClassApplicationLayout(application);
        if (parameters.Length != arguments.Length
            || layout != null && (layout.SourceArity != arguments.Length || layout.RequiresMetadata)
            || parameters.Any(parameter => parameter.Variance.OrDefault() is "in" or "out"
                || parameter.Constraints.OrEmpty().Length != 0 || parameter.SpecialConstraints.OrEmpty().Length != 0)
            || arguments.Any(argument => argument is not TypeNode.Fqn { Args: null, ProducerRelative: not true })) return null;

        // This slice has no companion arguments to materialize. Keep its
        // declared head and lower its ordinary argument coordinates normally.
        if (BirTypeLowering.LowerPhysicalType(carriers.Rewrite(application, preserveConstructedHead: true),
                lowering, typeArg: false) is not TypeNode.Fqn { Args: { } physicalArguments } exact
            || !carriers.References.SameNominalTypeDefinition(application, exact)
            || physicalArguments.Length != arguments.Length
            || !arguments.Zip(physicalArguments, OrdinaryArgument).All(valid => valid)
            || !FBoundStarProjectionErasure.IsClrAssignable(exact, carrier, current.Definitions, carriers.References,
                physicalTypes: true)) return null;
        return exact;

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
