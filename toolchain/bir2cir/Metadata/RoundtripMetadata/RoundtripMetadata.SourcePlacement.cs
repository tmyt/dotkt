using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RoundtripMetadata
{
    static BirAttribute PlacementCarrier(string name, byte[] content, string codec = BirCarrier.MessagePackV1) => new() {
        Attr = new TypeNode.Fqn(name),
        LocalCtorIndex = CompilerCarrierConstructorIndex,
        ArgTypes = new TypeNode[] { new TypeNode.Fqn("System.String"), new TypeNode.Array(new TypeNode.Fqn("System.Byte")) },
        Args = new IBirAttributeValue[] {
            new BirAttributeLiteral { Type = new TypeNode.Fqn("System.String"), Value = new BirLiteral.TextLiteral(codec) },
            new BirOpaqueBytes { Bytes = content },
        },
    };

    public static void PreserveTypeVisibility(IBirTypeDeclaration type)
    {
        var current = TypeRecord(type);
        if (current.Visibility is null)
            type.RoundtripTypeFacts = current with { Visibility = type.Vis.Value };
    }

    internal static void PreferNativeTypeVisibility(IReadOnlyList<BirFileDeclaration> files)
    {
        foreach (var file in files)
        foreach (var type in file.Types.OrEmpty())
        {
            // Only an authored nested TypeDef has an unambiguous CLR representation of Kotlin internal.
            if (type.NestedIn.HasValue && type.Vis.OrDefault() == "internal" &&
                type.RoundtripTypeFacts is { Role: KotlinTypeRole.Authored, Visibility: "internal" } facts)
                type.RoundtripTypeFacts = facts with { Visibility = null };
        }
    }

    internal static void StampPropertyStorage(BirFunctionDeclaration getter, string owner, string field)
    {
        var placement = PropertyPlacement(getter);
        placement.StorageOwner = owner;
        placement.StorageField = field;
    }

    internal static void StampLateinitState(BirFunctionDeclaration getter, string owner, string declaration)
    {
        var placement = PropertyPlacement(getter);
        placement.StateOwner = owner;
        placement.StateDeclaration = declaration;
    }

    static BirPendingPropertyPlacement PropertyPlacement(BirFunctionDeclaration method)
    {
        if (method.RoundtripPropertyPlacement.OrDefault() is { } existing) return existing;
        var placement = new BirPendingPropertyPlacement();
        method.RoundtripPropertyPlacement = placement;
        return placement;
    }

    // A body copy can still need the physical-value decision, but is not the
    // exact externally selectable MethodDef on which the plan was placed.
    internal sealed record InvocationPlanPlacement(MemberInvocationPlan Plan, bool Publish = true, bool Coerce = true);

    internal static void StampProjectedMethod(BirFunctionDeclaration method, ProjectedMethodPlan plan)
        => method.RoundtripInvocationPlan = new(new MemberInvocationPlan.Method(
            plan.Facets.Select(f => new MemberPlanFacet(f.OwnerIndex, f.Bound, f.NativeArgument)).ToArray(),
            plan.AddressOperands, plan.NativeIndices, plan.ReferenceIndices, plan.RepresentationDeclaration));

    internal static void StampProjectedConstructor(BirFunctionDeclaration factory, ProjectedConstructorPlan plan)
        => factory.RoundtripInvocationPlan = new(new MemberInvocationPlan.Factory(plan.PrimaryArity, plan.Captured,
            plan.Facets.Select(f => new MemberPlanFacet(f.Primary, f.Bound, f.NativeArgument)).ToArray()));

    internal static void StampExtensionCore(BirFunctionDeclaration wrapper, string core)
        => PropertyPlacement(wrapper).ExtensionCore = core;

    // Shared physical declarations have two consumers: local allocation and
    // the other stdlib image. The latter needs the same ID after allocation
    // has consumed the former's temporary handle.
    internal static void PublishPhysicalDeclaration(BirFunctionDeclaration method, string id)
    {
        method.DeclarationId = id;
        PublishPhysicalMethodDefinition(method, id);
    }

    // A generated MethodDef can be shared across images without introducing
    // another declaration for Kotlin binding or local name allocation.
    internal static void PublishPhysicalMethodDefinition(BirFunctionDeclaration method, string id)
        => method.RoundtripDeclarationIdentity = new BirRoundtripDeclarationIdentity { DeclarationId = id };

    internal static void PublishInheritedMethod(BirFunctionDeclaration method, string owner, string[] selected,
        bool allocate = false)
    {
        // Local calls can already target the materialized slot. Keep that key for
        // allocation; consumers of the DLL identify the view by its selected sources.
        var id = method.DeclarationId.OrDefault() ?? DeclarationIdentityBinding.InheritedProjectionId(owner, selected);
        if (allocate) method.DeclarationId = id;
        method.RoundtripDeclarationIdentity = new BirRoundtripDeclarationIdentity {
            DeclarationId = id, InheritedSources = selected.Distinct(StringComparer.Ordinal).ToArray(),
        };
    }

    internal static string[] SelectedOverrideIds(BirFunctionDeclaration method) => SelectedOverrideIds(method.Overrides.OrEmpty());

    // The override closure already contains the declarations behind each inherited view.
    // Its intermediate MethodDef key exists only in the module materializing that view.
    internal static string[] SelectedOverrideIds(IEnumerable<BirOverride> edges) => edges
        .Where(edge => edge.DeclarationId.HasValue && !edge.InheritedTargets.HasValue)
        .Select(edge => edge.DeclarationId.Value).ToArray();

    // The Kotlin declarations an inherited view reaches. Its imported MethodDef targets are the same lineage's native
    // part; they have no Kotlin identity and never contribute to a published projection.
    internal static string[] InheritedKotlinTargetIds(BirOverride edge) => edge.InheritedTargets.OrEmpty()
        .Where(target => target.DeclarationId.HasValue).Select(target => target.DeclarationId.Value).ToArray();

    internal static void AddSourceMethodIdentity(BirFunctionDeclaration method, string sourceName,
        string sourceDeclaration = null)
    {
        if (method.RoundtripMemberOrigin.OrDefault() is { } prior)
        {
            if (prior.Name.OrDefault() != sourceName || prior.SourceDeclaration.OrDefault() != sourceDeclaration)
                throw new InvalidOperationException($"conflicting source associations on '{method.Name.OrDefault()}'");
            return;
        }
        var origin = new BirPendingMemberOrigin();
        if (sourceName is not null) origin.Name = sourceName;
        if (sourceDeclaration is not null) origin.SourceDeclaration = sourceDeclaration;
        method.RoundtripMemberOrigin = origin;
    }

    internal static void CopySourceOverloadPriority(BirFunctionDeclaration source, BirFunctionDeclaration target)
    {
        foreach (var attribute in source.Attrs.OrEmpty())
            if (attribute.Attr.OrDefault() is TypeNode.Fqn { Name: SourceLowPriority })
                target.Attrs = target.Attrs.OrEmpty().Append((BirAttribute)attribute.DeepClone()).ToArray();
    }

    internal static void CopySourceMethodIdentity(BirFunctionDeclaration source, BirFunctionDeclaration target)
    {
        if (!target.RoundtripMemberOrigin.HasValue && source.RoundtripMemberOrigin.OrDefault() is { } origin)
            target.RoundtripMemberOrigin = origin with { };
    }
}
