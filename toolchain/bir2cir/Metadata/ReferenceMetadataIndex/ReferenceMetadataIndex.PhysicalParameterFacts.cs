using static ReferenceMetadataReader;
using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;

sealed partial class ReferenceMetadataIndex
{
    Type ForeignConstraintDefinition(TypeNode.Fqn type) =>
        type.Args?.Any(arg => arg is TypeNode.Projection or TypeNode.Star) != true
        && ResolveForeignProjectionType(type) is { IsGenericTypeDefinition: true } definition ? definition : null;

    internal bool IsInvariantForeignConstruction(TypeNode.Fqn type) => ForeignConstraintDefinition(type) is { } definition
        && definition.GetGenericArguments().All(parameter =>
            (parameter.GenericParameterAttributes & GenericParameterAttributes.VarianceMask) == 0);

    internal bool CanCompareInvariantArguments(TypeNode.Fqn expected, TypeNode.Fqn actual)
    {
        if (ForeignConstraintDefinition(expected) is not { } definition
            || expected.Args is not { } required || actual.Args is not { } supplied
            || required.Length != supplied.Length) return false;
        var formals = definition.GetGenericArguments();
        if (formals.Length != required.Length) return false;
        // Identical variant arguments need no proof. Only a differing
        // invariant argument imposes an equality constraint.
        for (var i = 0; i < formals.Length; ++i)
            if ((formals[i].GenericParameterAttributes & GenericParameterAttributes.VarianceMask) != 0
                && required[i] != supplied[i]) return false;
        return true;
    }

    readonly Dictionary<(MethodInfo Declaration, bool NativeNames), ProjectedConstructorPlan> constructorPlans = new();
    readonly Dictionary<System.Type, ProjectedConstructorPlan> ownerConstructorPlans = new();
    internal sealed record ProjectedConstructorFactory(MethodInfo Declaration, MethodInfo Physical);
    // Constraint-call entries can participate in the normal declaration index
    // even though their derived IDs are not source overloads. The selected
    // interface still owns the lookup; a projected entry on another TypeDef
    // cannot satisfy this slot.
    internal bool HasProjectedMethodEntry(TypeNode.Fqn owner, string sourceId) =>
        owner.DeclarationAssembly != null && sourceId != null
        && TrySelectedMethodInDeclaringFrame(owner, ProjectedCallableEntries.EntryId(sourceId), out _);

    internal ProjectedMethodPlan ProjectedMethod(string id)
    {
        if (SelectedReferenceMethod(id) is not { } declaration) return null;
        var parameters = PhysicalMethodTypeParametersInPhysicalFrame(id)
            ?? throw new InvalidOperationException($"No shipped projected method '{id}'");
        return ReadProjectedMethodPlan(declaration, parameters, WitnessConstraintKey);
    }
    internal TypeNode WitnessConstraintKey(TypeNode type) =>
        ClrMemberResolution.MethodImplComparisonType(PhysicalConstraintType(type), this);
    // A reflected GenericParamConstraint already refers to a selected type.
    // Preserve its metadata scope (including nested arguments) on every physical read.
    internal BirTypeParameter SelectedNativeTypeParameter(System.Type parameter) =>
        GenericParamDeclaration(parameter, native: true,
            projectConstraint: constraint => ClrDeclarationMatching.RefTypeOf(this, null, constraint, scoped: true));
    internal ProjectedConstructorFactory SelectProjectedConstructor(TypeNode.Fqn owner, string id)
    {
        // The Kotlin constructor selected its own TypeDef already. Only that
        // TypeDef's carrier can publish the corresponding factory MethodDef.
        if (id == null || owner.DeclarationAssembly == null || !TryReferenceExistentialCarrier(owner, out var carrier)
            || !TryMembersOnExactOwner(carrier, out var declarations)
            || declarations.SingleOrDefault(member => member.DeclarationId == id) is not { } binding) return null;
        var declaration = SelectedReferenceMethod(binding)
            ?? throw new InvalidOperationException($"No selected constructor factory '{id}'");
        if (ShippedMethod(declaration) is not MethodInfo { IsStatic: true } shipped)
            throw new InvalidOperationException($"No shipped static constructor factory '{id}'");
        return new(declaration, shipped);
    }

    internal ProjectedConstructorPlan ConstructorPlan(ProjectedConstructorFactory factory, bool nativeNames)
    {
        if (factory == null) return null;
        var key = (factory.Declaration, nativeNames);
        if (!constructorPlans.TryGetValue(key, out var plan))
            constructorPlans[key] = plan = ReadConstructorPlan(factory.Declaration, factory.Physical, this, nativeNames);
        return plan;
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
            var next = ReadConstructorPlan(method, ShippedMethod(method) ?? method, this, nativeNames: false);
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
    internal BirTypeParameter[] PhysicalOwnerTypeParametersInPhysicalFrame(TypeNode.Fqn owner) =>
        owner == null ? null : SelectedPhysicalOwnerTypeParameters(PhysicalOwnerForParameterFacts(owner.Name, StatedArity(owner)));

    internal BirTypeParameter[] SelectedOwnerTypeParametersInPhysicalFrame(TypeNode.Fqn owner) =>
        SelectedPhysicalOwnerTypeParameters(owner.DeclarationAssembly != null
            ? PhysicalTypeForProof(owner) : PhysicalOwnerForParameterFacts(owner.Name, StatedArity(owner)));

    // The arity an owner spelling states: its type arguments, or none for a bare Kotlin/CLR name. An exact metadata
    // spelling already names its TypeDef (`Foo`1`, `Outer+Leaf`), so it states no separate arity.
    internal static int? StatedArity(TypeNode.Fqn owner) =>
        owner.Args?.Length ?? (HasExactOwnerPunctuation(owner.Name) ? null : 0);

    internal BirTypeParameter[] SelectedPhysicalOwnerTypeParameters(System.Type definition) =>
        definition?.GetGenericArguments().Select(SelectedNativeTypeParameter).ToArray();

    // The identity selects an exact reference MethodDef token, then the existing
    // twin resolver selects its shipped declaration. Do not reuse the owner's
    // local/admission guard or a source parameter row as another selector here.
    internal BirTypeParameter[] PhysicalMethodTypeParametersInPhysicalFrame(string identity) =>
        SelectedPhysicalMethodTypeParameters(SelectedPhysicalMethod(identity));

    internal BirTypeParameter[] SelectedPhysicalMethodTypeParameters(MethodBase definition) =>
        definition?.GetGenericArguments().Select(SelectedNativeTypeParameter).ToArray();
}
