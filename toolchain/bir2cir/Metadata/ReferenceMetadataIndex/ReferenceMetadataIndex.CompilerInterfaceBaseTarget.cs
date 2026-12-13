using System.Reflection;
using DotKt.Bir;
using static ReferenceMetadataReader;

sealed partial class ReferenceMetadataIndex
{
    // The producer publishes this interface mapping in reference assemblies too.
    // Select its actual MethodDef, never a generated-name convention or body shape.
    internal (MethodInfo Method, TypeNode.Fqn Owner)? CompilerInterfaceBaseTarget(
        TypeNode.Fqn owner, RuntimeInstanceSlot slot)
    {
        // An imported base cannot implement a contract defined by this output.
        if (slot.Reference is not { } declaration) return null;
        var start = ClrMemberResolution.ResolveOwnerType(owner, this);
        var contract = new MetadataMethodSlot(OpenMetadataOwner(declaration.DeclaringType), declaration);
        // The reference image maps its own slots; apps map the shipped
        // counterpart. Compare each row against the exact declaration in its
        // own image, since the two MethodDefs may have different signatures.
        var shippedContract = PhysicalTwinOf(declaration) is { } shipped
            ? new MetadataMethodSlot(OpenMetadataOwner(shipped.DeclaringType), shipped)
            : (MetadataMethodSlot?)null;
        for (var current = start; current != null; current = current.BaseType)
        {
            var definition = current.IsConstructedGenericType ? current.GetGenericTypeDefinition() : current;
            var spec = current == start ? owner :
                (TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(SelectedDeclarationTypeNode(current, this, nominalDelegates: true), owner.Args ?? []);
            var provider = MetadataInterfaceRoot(definition, spec.Args ?? []);
            var body = DeclaredNativeSlotBody(provider, contract)
                ?? (shippedContract is { } physical ? DeclaredNativeSlotBody(provider, physical) : null);
            if (body is not { } selected)
                continue;
            var method = selected.Method;
            if (!method.IsAbstract && (method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly))
                return (method, spec);
            throw new InvalidOperationException("Compiler interface base implementation is not accessible");
        }
        return null;
    }
}
