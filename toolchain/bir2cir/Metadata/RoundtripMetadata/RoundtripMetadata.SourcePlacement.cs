using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using MessagePack;

static partial class RoundtripMetadata
{
    internal static byte[] VisibilityContent(string visibility) => BirCarrier.EncodeMetadata(visibility,
        static (ref MessagePackWriter writer, string value) => {
            writer.WriteMapHeader(1); writer.Write("visibility"); IrMessagePack.WriteString(ref writer, value);
        });

    static BirAttribute PlacementCarrier(string name, byte[] content, string codec = BirCarrier.MessagePackV1) => new() {
        Attr = new TypeNode.Fqn(name),
        ArgTypes = new TypeNode[] { new TypeNode.Fqn("System.String"), new TypeNode.Array(new TypeNode.Fqn("System.Byte")) },
        Args = new IBirAttributeValue[] {
            new BirAttributeLiteral { Type = new TypeNode.Fqn("System.String"), Value = new BirLiteral.TextLiteral(codec) },
            new BirOpaqueBytes { Bytes = content },
        },
    };

    public static void PreserveTypeVisibility(IBirTypeDeclaration type) => type.Attrs = type.Attrs.OrEmpty()
        .Append(PlacementCarrier(AKTypeVisibility, VisibilityContent(type.Vis.Value))).ToArray();

    internal static void PreferNativeTypeVisibility(IReadOnlyList<BirFileDeclaration> files)
    {
        var internalVisibility = VisibilityContent("internal");
        foreach (var file in files)
        foreach (var type in file.Types.OrEmpty())
        {
            // Only an authored nested TypeDef has an unambiguous CLR representation of Kotlin internal.
            if (!type.NestedIn.HasValue || type.Vis.OrDefault() != "internal" || type.Generated.OrDefault()) continue;
            var attributes = type.Attrs.OrEmpty();
            if (!attributes.Any(attribute =>
                attribute.Attr.OrDefault() is TypeNode.Fqn { Name: KotlinTypeAbiAttribute, Assembly: null })) continue;
            var retained = attributes.Where(attribute =>
                attribute.Attr.OrDefault() is not TypeNode.Fqn { Name: AKTypeVisibility, Assembly: null } ||
                attribute.Args.OrEmpty() is not [BirAttributeLiteral { Value.Value: BirLiteral.TextLiteral { Value: BirCarrier.MessagePackV1 } },
                    BirOpaqueBytes { Bytes.HasValue: true } body] || !body.Bytes.Value.AsSpan().SequenceEqual(internalVisibility)).ToArray();
            if (retained.Length != attributes.Length) type.Attrs = retained;
        }
    }

    internal static void StampPropertyStorage(BirFunctionDeclaration getter, string owner, string field)
    {
        var placement = PropertyPlacement(getter);
        placement.StorageOwner = owner;
        placement.StorageField = field;
    }

    internal static void StampLateinitState(BirFunctionDeclaration getter, string owner, string method, bool isStatic)
    {
        var placement = PropertyPlacement(getter);
        placement.StateOwner = owner;
        placement.StateMethod = method;
        placement.StateStatic = isStatic;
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
