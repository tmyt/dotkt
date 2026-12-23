using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;

// Kotlin covariance needs a private exact-return CLR MethodImpl body while
// retaining the authored narrow declaration and its virtual forwarding slot.
// The owning source producer and the final override consumer retain the actual
// implementation occurrence together with the exact physical descriptor key.
static partial class CovariantInterfaceReturnBridge
{
    internal static string DescriptorKey(TypeNode.Fqn descriptorOwner, string descriptorMember, int methodArity,
        IEnumerable<TypeNode> slotParams, TypeNode slotRet, ReferenceMetadataIndex refs, ValueTypeOracle isValue)
    {
        return ReferencedPhysicalTypeKey(descriptorOwner, refs, isValue) + "::" + descriptorMember + "`" + methodArity + "("
            + string.Join(",", slotParams.Select(type => ReferencedPhysicalTypeKey(type, refs, isValue))) + ")->"
            + ReferencedPhysicalTypeKey(slotRet, refs, isValue);
    }

    static string ReferencedPhysicalTypeKey(TypeNode type, ReferenceMetadataIndex refs, ValueTypeOracle isValue)
        => TypeKey(ClrMemberResolution.SelectedPhysicalSlotKey(
            BirTypeLowering.LowerPhysicalType(type, SlotProjection(refs, isValue), typeArg: false), refs));

    // The producer and its consumers compare against the ABI of the same
    // output: the reference twin retains the Kotlin declaration frame.
    static BirTypeLowering.PhysicalTypeContext SlotProjection(ReferenceMetadataIndex refs, ValueTypeOracle isValue) =>
        new(refs, refBuild: refs?.EmitsReferenceStdlib == true, isValue: isValue);

    static bool ParametersEqual(IReadOnlyList<TypeNode> implementation, IReadOnlyList<TypeNode> slots, TypeNode[] ownerArgs)
    {
        if (implementation.Count != slots.Count) return false;
        for (var index = 0; index < implementation.Count; index++)
            if (implementation[index] == null || SupertypeGraph.SubstOwnerTvs(implementation[index], ownerArgs) != slots[index]) return false;
        return true;
    }

    static bool ParametersPhysicallyEqual(IReadOnlyList<TypeNode> parameters, IReadOnlyList<TypeNode> slots,
        TypeNode[] ownerArgs, ReferenceMetadataIndex refs, ValueTypeOracle isValue)
    {
        if (parameters.Count != slots.Count) return false;
        for (var index = 0; index < parameters.Count; index++)
        {
            if (parameters[index] == null) return false;
            var implementation = SupertypeGraph.SubstOwnerTvs(parameters[index], ownerArgs);
            if (implementation != slots[index] && !BirTypeLowering.SamePhysicalSlotType(slots[index],
                implementation,
                SlotProjection(refs, isValue),
                returnPosition: false, compareSlotOwners: true)) return false;
        }
        return true;
    }

    static TypeNode[] EffectiveArgs(TypeNode.Fqn spec, int arity) => arity == 0 ? Array.Empty<TypeNode>()
        : spec.Args is { } args && args.Length == arity ? args : null;


    static string TypeKey(TypeNode type) => TypeJson.Write(type).ToJsonString();
    static string SafeName(string name) => new(name.Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
    static bool IsUnit(TypeNode type) => (SignatureValueTypes.IsVoid(type) || type is TypeNode.Fqn { Args: null, Name: "kotlin.Unit" or "Unit" });
}
