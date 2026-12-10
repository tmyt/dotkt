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
        // App MethodImpls link to the shipped stdlib. Translate the selected
        // reference row by declaration identity before comparing PE rows.
        declaration = PhysicalTwinOf(declaration) ?? declaration;
        var contract = new MetadataMethodSlot(OpenMetadataOwner(declaration.DeclaringType), declaration);
        for (var current = start; current != null; current = current.BaseType)
        {
            var definition = current.IsConstructedGenericType ? current.GetGenericTypeDefinition() : current;
            var spec = current == start ? owner :
                (TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(NativeDeclarationType(current), owner.Args ?? []);
            if (DeclaredNativeSlotBody(MetadataInterfaceRoot(definition, spec.Args ?? []), contract) is not { } body)
                continue;
            var method = body.Method;
            if (!method.IsAbstract && (method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly))
                return (method, spec);
            throw new InvalidOperationException("Compiler interface base implementation is not accessible");
        }
        return null;
    }
}
