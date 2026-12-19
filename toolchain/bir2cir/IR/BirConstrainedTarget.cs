#nullable enable
using DotKt.Cir;

namespace DotKt.Bir.Lowering;

internal sealed partial record BirConstrainedTarget
{
    internal MethodDefinitionIdentity? LocalDefinition { get; private init; }
    internal bool SelectsKotlin => Kind.OrDefault() == "kotlin";

    internal static BirConstrainedTarget Lowered(OptionalField<TypeNode> iface = default) => new() { Iface = iface };

    internal static BirConstrainedTarget Kotlin(OptionalField<TypeNode> iface, OptionalField<string> id,
        OptionalField<string> witness = default) =>
        new() { Kind = "kotlin", Iface = iface, DeclarationId = id, NativeMethodKey = witness };

    internal static BirConstrainedTarget Native(OptionalField<TypeNode> iface, OptionalField<string> key) =>
        new() { Kind = "native", Iface = iface, NativeMethodKey = key };

    internal static BirConstrainedTarget External(BirMemberReference reference) =>
        new() { Kind = "external", Iface = RuntimeMethodDefinitions.ExternalOwner(reference), MemberRef = reference };

    internal static BirConstrainedTarget Local(OptionalField<TypeNode> iface, MethodDefinitionIdentity definition) =>
        new() { Kind = "local", Iface = iface, LocalDefinition = definition };

    internal BirConstrainedTarget BindExternal(BirMemberReference reference) =>
        Kind.OrDefault() is "kotlin" or "native"
            ? External(reference)
            : throw new InvalidOperationException("Only a source selection can bind a constrained external method");

    internal BirConstrainedTarget AuthorNative(string key) =>
        Kind.IsPresent
            ? throw new InvalidOperationException("Cannot author a native key over an existing constrained target")
            : Native(Iface, key);

    internal BirConstrainedTarget WithLocalDefinition(MethodDefinitionIdentity? definition)
    {
        if (definition == null) return LocalDefinition != null ? Lowered(Iface) : this;
        if (MemberRef.IsPresent || NativeMethodKey.IsPresent)
            throw new InvalidOperationException("A constrained local declaration cannot consume a native method selection");
        return Local(Iface, definition);
    }

    // Transfer an operation already carrying its declaration selection. The
    // receiver frame is not a selector and never enters this translation.
    internal static BirConstrainedTarget Transfer(OptionalField<TypeNode> iface, OptionalField<string> id,
        OptionalField<string> key, OptionalField<BirMemberReference> reference, MethodDefinitionIdentity? local = null,
        ReferenceMetadataIndex? references = null)
    {
        if (local != null)
        {
            // Local selection may already have materialized a source
            // declaration or one of its physical bridges. An unconsumed
            // source ID is provenance, not a second lookup of that slot.
            if (reference.IsPresent || key.HasValue)
                throw new InvalidOperationException("A constrained call cannot transfer two method selections");
            return Local(iface, local);
        }
        if (reference.HasValue)
        {
            // The source instance and property shapes can retain an original
            // key beside a link. Consume that witness only after comparing it
            // to the linked definition, never by choosing the reference first.
            if (id.HasValue || key.HasValue)
            {
                var selected = references?.CheckLinkedMethod(reference.Value, id.OrDefault(), key.OrDefault())
                    ?? throw new InvalidOperationException("A constrained call's link disagrees with its declaration selection");
                ClrMemberResolution.CheckNativeWitness(references!, selected, key.OrDefault());
            }
            return External(reference.Value);
        }
        return id.HasValue ? Kotlin(iface, id, key)
            : key.HasValue ? Native(iface, key)
            : Lowered(iface);
    }

    internal BirConstrainedTarget Checked()
    {
        if (!ValidShape || Iface.OrDefault() is not TypeNode.Fqn || LocalDefinition != null
            || DeclarationId.OrDefault() == "" || NativeMethodKey.OrDefault() == "")
            throw new FormatException("Invalid constrained selection");
        if (MemberRef.HasValue)
        {
            var reference = TypedCirProjection.ProjectMemberReference(MemberRef.Value);
            if (reference.Kind is not (MemberRefNode.Kinds.Method or MemberRefNode.Kinds.PropertyAccessor or MemberRefNode.Kinds.EventAccessor)
                || reference.CallingConvention is not (MemberRefNode.Instance or MemberRefNode.VarargInstance))
                throw new FormatException("A constrained target requires an instance method reference");
            if (!TypeNodeDataEquality.Equal(Iface.Value, RuntimeMethodDefinitions.ExternalOwner(MemberRef.Value)))
                throw new FormatException("Constrained target owner disagrees with its external declaration");
        }
        return this;
    }
}
