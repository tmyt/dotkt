using System.Reflection;
using DotKt.Bir;
using static ReferenceMetadataReader;

sealed partial class ReferenceMetadataIndex
{
    // The producer publishes this interface mapping in reference assemblies too.
    // Select its actual MethodDef, never a generated-name convention or body shape.
    internal (MethodInfo Method, TypeNode.Fqn Owner)? CompilerInterfaceBaseTarget(
        TypeNode.Fqn owner, string contract, string member)
    {
        var start = ClrMemberResolution.ResolveOwnerType(owner, this);
        var iface = ClrMemberResolution.ResolveOwnerType(new TypeNode.Fqn(contract), this);
        if (start == null || iface == null) return null;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        for (var current = start; current != null; current = current.BaseType)
        {
            var definition = current.IsConstructedGenericType ? current.GetGenericTypeDefinition() : current;
            var spec = current == start ? owner :
                (TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(NativeDeclarationType(current), owner.Args ?? []);
            foreach (var row in DeclaredMethodImpls(definition))
            {
                if (row.Member != member || row.NominalOwner.Name != iface.FullName
                    || row.NominalOwner.Scope != iface.Assembly.FullName &&
                        !_universe.SameDefinition(iface.FullName, row.NominalOwner.Scope, iface.Assembly.FullName)) continue;
                var method = definition.GetMethods(flags).Single(method => method.MetadataToken == row.BodyMethodDef);
                if (!method.IsAbstract && (method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly))
                    return (method, spec);
                throw new InvalidOperationException("Compiler interface base implementation is not accessible");
            }
        }
        return null;
    }
}
