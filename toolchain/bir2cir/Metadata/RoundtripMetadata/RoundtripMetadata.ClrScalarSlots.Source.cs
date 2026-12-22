using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RoundtripMetadata
{
    internal static void PreferNativeScalarTypes(BirFileDeclaration file, IReadOnlySet<string> localTypes,
        ReferenceMetadataIndex references, IReadOnlySet<string> firLinks)
    {
        Members(file.Methods.OrEmpty(), file.Fields.OrEmpty(), file.Attrs.OrEmpty());
        foreach (var type in file.Types.OrEmpty())
        {
            var attributes = type.Attrs.OrEmpty();
            Members(type.Methods.OrEmpty(), type.Fields.OrEmpty(), attributes);
            var context = Nullability(attributes, ANullableCtx, missing: null);
            foreach (var constructor in type.Ctors.OrEmpty())
                Parameters(constructor.Params.OrEmpty(), Nullability(constructor.Attrs.OrEmpty(), ANullableCtx, context));
        }

        void Members(BirFunctionDeclaration[] methods, BirFieldDeclaration[] fields,
            BirAttribute[] attributes)
        {
            var context = Nullability(attributes, ANullableCtx, missing: null);
            foreach (var method in methods)
            {
                var methodContext = Nullability(method.Attrs.OrEmpty(), ANullableCtx, context);
                var record = method.RoundtripDeclarationIdentity.OrDefault();
                var privateBody = method.Vis.OrDefault() == "private" && firLinks is FirLinks linksForOwner &&
                    !linksForOwner.Contains(record?.DeclarationId.OrDefault());
                Minimize(method.Ret.OrDefault(), method.RoundtripReturnSlot, method.RetAttrs, methodContext, privateBody);
                var parameters = method.Params.OrEmpty();
                Parameters(parameters, methodContext, privateBody);
                if (record?.DeclarationSemanticSignature.OrDefault() is not { } signature ||
                    firLinks?.Contains(record.DeclarationId.Value) != true) continue;
                var witnesses = record.NullableWitnessIndices.OrEmpty().Length;
                if (parameters.Length != signature.Parameters.Count + witnesses) continue;
                // Witnesses are appended by lowering, not Kotlin parameters.
                // Their positions are in the callable plan and types in the CLI signature.
                for (int i = signature.Parameters.Count; i < parameters.Length; i++)
                    parameters[i].RoundtripSlot = default;
                // Overload family membership alone is not a physical difference.
                // Keep descriptors needed by frame/witness and slot-reference consumers.
                if (witnesses == 0 && !record.NullableRepresentationFrame.HasValue &&
                    SameScalar(signature.Return, method.Ret.OrDefault(), method.RetAttrs.OrEmpty(), methodContext) &&
                    parameters.Select((p, i) => SameScalar(signature.Parameters[i], p.Type.OrDefault(),
                        p.Attrs.OrEmpty(), methodContext)).All(same => same))
                    record.DeclarationSemanticSignature = default;
                // A scalar whose exact fact was removed above can still participate
                // in direct sharing. Require a positive CLI + NRT proof for every
                // absent slot; an erased or suspended slot alone is not proof.
                else if (firLinks is FirLinks links &&
                    Proven(method.RoundtripReturnSlot, signature.Return, method.Ret.OrDefault(), method.RetAttrs) &&
                    parameters.Take(signature.Parameters.Count).Select((p, i) =>
                        Proven(p.RoundtripSlot, signature.Parameters[i], p.Type.OrDefault(), p.Attrs)).All(x => x))
                    links.NativeSlots.Add(method);

                bool Proven(OptionalField<BirPendingSlotMetadata> slot, TypeNode source, TypeNode physical,
                    OptionalField<BirAttribute[]> attrs) => slot.OrDefault()?.Exact.HasValue == true ||
                        SlotFacts(slot) is not { IsEmpty: false } && SameScalar(source, physical, attrs.OrEmpty(), methodContext);
            }
            foreach (var field in fields) Minimize(field.Type.OrDefault(), field.RoundtripSlot, field.Attrs, context);
        }

        void Parameters(BirParameter[] parameters, int? context, bool privateBody = false)
        {
            foreach (var parameter in parameters) Minimize(parameter.Type.OrDefault(), parameter.RoundtripSlot, parameter.Attrs, context, privateBody);
        }

        void Minimize(TypeNode physical, OptionalField<BirPendingSlotMetadata> pending,
            OptionalField<BirAttribute[]> attributes, int? context, bool privateBody = false)
        {
            if (pending.OrDefault() is not { Exact.HasValue: true } slot
                || slot.Erased.HasValue || slot.SuspendFunction.HasValue
                || slot.ReceiverFunction.OrDefault() || slot.ContextCount.HasValue) return;
            if (SameScalar(slot.Exact.Value, physical, attributes.OrEmpty(), context) ||
                privateBody && NativeSlotProjection.IsPhysical(slot.Exact.Value, physical,
                    (argument, cli) => SameScalar(argument, cli, [], null))) slot.Exact = default;
        }

        bool SameScalar(TypeNode source, TypeNode physical, BirAttribute[] rows, int? context)
        {
            var sourceNullable = source is TypeNode.Nullable;
            if (source is TypeNode.Nullable sourceWrapper) source = sourceWrapper.Of;
            if (source is not TypeNode.Fqn { Args: null, Assembly: null, Classifier: null } name ||
                name.Name is "kotlin.Nothing" or "kotlin.Unit" ||
                BirTypeLowering.CanonicalExpressionResult(name) is not TypeNode.Fqn expected ||
                expected.Name == name.Name) return false;

            var physicalNullable = physical is TypeNode.Nullable;
            if (physical is TypeNode.Nullable physicalWrapper) physical = physicalWrapper.Of;
            if (physical is not TypeNode.Fqn { Args: null, Classifier: null } physicalName ||
                BirTypeLowering.CanonicalPhysicalSlotType(physicalName) is not TypeNode.Fqn clr ||
                clr.Name != expected.Name) return false;
            // A bare BCL spelling can instead name an emitted declaration.
            // Shorthand already names the corresponding CLR primitive.
            if (physicalName.Name == clr.Name || physicalName.Assembly != null)
            {
                if ((physicalName.Assembly == null && localTypes.Contains(physicalName.Name)) ||
                    !references.ResolvesToCoreType(physicalName.Name, physicalName.Assembly))
                    return false;
            }

            // Value type nullability is in the signature; reference
            // nullability is in the owning CLR slot's NRT metadata.
            if (clr.Name is not ("System.String" or "System.Object")) return sourceNullable == physicalNullable;
            return Nullability(rows, ANullable, context) == (sourceNullable ? 2 : 1);
        }
    }

    static int? Nullability(BirAttribute[] attributes, string name, int? missing)
    {
        BirAttribute valueRow = null;
        foreach (var row in attributes)
        {
            if (row.Attr.OrDefault() is not TypeNode.Fqn attribute || attribute.Name != name) continue;
            if (valueRow != null) return null;
            valueRow = row;
        }
        return valueRow == null ? missing : valueRow.Args.OrEmpty() switch
        {
            [BirAttributeLiteral { Value.Value: BirLiteral.IntegerLiteral { Value: >= 0 and <= 2 } value }] => (int)value.Value,
            [BirOpaqueBytes { Bytes.Value: [var value] }] when value <= 2 => value,
            _ => null,
        };
    }
}
