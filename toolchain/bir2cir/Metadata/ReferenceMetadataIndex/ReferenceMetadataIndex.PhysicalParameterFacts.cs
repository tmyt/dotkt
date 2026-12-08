using static ReferenceMetadataReader;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using System.Reflection;

sealed partial class ReferenceMetadataIndex
{
    internal bool IsInvariantForeignConstruction(TypeNode.Fqn type) =>
        ResolveForeignProjectionType(type) is { IsGenericTypeDefinition: true } definition
        && definition.GetGenericArguments().All(p =>
            (p.GenericParameterAttributes & System.Reflection.GenericParameterAttributes.VarianceMask) == 0)
        && type.Args?.Any(arg => arg is TypeNode.Projection or TypeNode.Star) != true;

    readonly Dictionary<(string Id, bool NativeNames), ProjectedConstructorPlan> constructorPlans = new();
    readonly Dictionary<System.Type, ProjectedConstructorPlan> ownerConstructorPlans = new();
    internal ProjectedMethodPlan ProjectedMethod(string id)
    {
        if (SelectedReferenceMethod(id) is not { } declaration) return null;
        var parameters = PhysicalMethodTypeParametersInPhysicalFrame(id, nativeNames: true)
            ?? throw new InvalidOperationException($"No shipped projected method '{id}'");
        return ReadProjectedMethodPlan(declaration, parameters, WitnessConstraintKey);
    }
    internal TypeNode WitnessConstraintKey(TypeNode type) =>
        ClrMemberResolution.MethodImplComparisonType(PhysicalConstraintType(type), this);
    internal BirTypeParameter SelectedNativeTypeParameter(System.Type parameter) =>
        GenericParamDeclaration(parameter, native: true,
            projectConstraint: constraint => ClrDeclarationMatching.RefTypeOf(this, null, constraint, scoped: true));
    internal ProjectedConstructorPlan ConstructorPlan(string id, bool nativeNames)
    {
        if (constructorPlans.TryGetValue((id, nativeNames), out var plan)) return plan;
        if (SelectedReferenceMethod(id) is not { } declaration) return null;
        var shipped = ShippedMethod(declaration) ?? throw new InvalidOperationException($"No shipped constructor factory '{id}'");
        return constructorPlans[(id, nativeNames)] = ReadConstructorPlan(declaration, shipped, WitnessConstraintKey, nativeNames);
    }

    internal ProjectedConstructorPlan OwnerConstructorPlan(TypeNode.Fqn owner)
    {
        if (!TryReferenceExistentialCarrier(owner, out var carrier) || ResolveRefType(carrier) is not { } definition)
            return null;
        if (ownerConstructorPlans.TryGetValue(definition, out var plan)) return plan;

        // These entries belong to the selected carrier TypeDef. All constructor
        // overloads share one storage frame; no constructor is being selected.
        foreach (var method in definition.GetMethods(BindingFlags.Static | BindingFlags.Public
            | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
        {
            if (!IsProjectedConstructorEntry(method)) continue;
            var next = ReadConstructorPlan(method, ShippedMethod(method) ?? method, WitnessConstraintKey, nativeNames: false);
            if (plan != null && !SameFrame(plan, next))
                throw new InvalidOperationException($"Projected constructor entries for '{owner.Name}' disagree on their owner frame");
            plan = next;
        }
        return ownerConstructorPlans[definition] = plan;

        static bool SameFrame(ProjectedConstructorPlan left, ProjectedConstructorPlan right) =>
            left.Captured == right.Captured && left.PrimaryArity == right.PrimaryArity
            && left.PrimaryParameters.Zip(right.PrimaryParameters)
                .All(p => p.First.StructurallyEquals(p.Second))
            && left.WitnessParameters.Zip(right.WitnessParameters)
                .All(p => p.First.StructurallyEquals(p.Second))
            && left.Facets.Length == right.Facets.Length
            && left.Facets.Zip(right.Facets).All(p => p.First.Primary == p.Second.Primary
                && p.First.Bound == p.Second.Bound && p.First.NativeArgument == p.Second.NativeArgument
                && p.First.Constraints.SequenceEqual(p.Second.Constraints));
    }

    // Unlike OwnerTypeParametersInPhysicalFrame, these rows are reflected from
    // the actual shipped CLR TypeDef, including a required runtime twin. Source
    // metadata cannot supply a physical proof absent from that declaration.
    // Return independent records rather than exposing cached mutable facts.
    internal BirTypeParameter[] PhysicalOwnerTypeParametersInPhysicalFrame(string owner, bool nativeNames = false)
        => PhysicalOwnerForParameterFacts(owner) is { } type
            ? type.GetGenericArguments().Select(p => GenericParamDeclaration(p, nativeNames)).ToArray() : null;

    internal BirTypeParameter[] SelectedOwnerTypeParametersInPhysicalFrame(TypeNode.Fqn owner, bool nativeNames = false,
        bool scopedConstraints = false)
        => owner.DeclarationAssembly != null ? SelectedPhysicalOwnerTypeParameters(PhysicalTypeForProof(owner), nativeNames, scopedConstraints)
            : PhysicalOwnerForParameterFacts(owner.Name)?.GetGenericArguments()
                .Select(p => scopedConstraints ? SelectedNativeTypeParameter(p) : GenericParamDeclaration(p, nativeNames)).ToArray();

    internal BirTypeParameter[] SelectedPhysicalOwnerTypeParameters(System.Type definition, bool nativeNames = false,
        bool scopedConstraints = false) => definition?.GetGenericArguments()
            .Select(p => scopedConstraints ? SelectedNativeTypeParameter(p) : GenericParamDeclaration(p, nativeNames,
                projectConstraint: constraint => ClrDeclarationMatching.RefTypeOf(this, null, constraint, scoped: true))).ToArray();

    // The identity selects an exact reference MethodDef token, then the existing
    // twin resolver selects its shipped declaration. Do not reuse the owner's
    // local/admission guard or a source parameter row as another selector here.
    internal BirTypeParameter[] PhysicalMethodTypeParametersInPhysicalFrame(string identity, bool nativeNames = false,
        bool scopedConstraints = false)
        => SelectedPhysicalMethod(identity) is { } method
            ? method.GetGenericArguments().Select(p => scopedConstraints ? SelectedNativeTypeParameter(p)
                : GenericParamDeclaration(p, native: nativeNames)).ToArray() : null;
}
