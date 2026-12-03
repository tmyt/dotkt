using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RoundtripMetadata
{
    internal static void PreferNativeScalarTypes(BirFileDeclaration file, IReadOnlySet<string> localTypes, ReferenceMetadataIndex references)
    {
        Members(file.Methods.OrEmpty(), file.Fields.OrEmpty(), file.Properties.OrEmpty(), file.Attrs.OrEmpty());
        foreach (var type in file.Types.OrEmpty())
        {
            var attributes = type.Attrs.OrEmpty();
            Members(type.Methods.OrEmpty(), type.Fields.OrEmpty(), type.Properties.OrEmpty(), attributes);
            var context = Nullability(attributes, ANullableCtx, missing: null);
            foreach (var constructor in type.Ctors.OrEmpty())
                Parameters(constructor.Params.OrEmpty(), Nullability(constructor.Attrs.OrEmpty(), ANullableCtx, context));
        }

        void Members(BirFunctionDeclaration[] methods, BirFieldDeclaration[] fields,
            BirPropertyDeclaration[] properties, BirAttribute[] attributes)
        {
            var context = Nullability(attributes, ANullableCtx, missing: null);
            foreach (var method in methods)
            {
                var methodContext = Nullability(method.Attrs.OrEmpty(), ANullableCtx, context);
                method.RetAttrs = Minimize(method.Ret.OrDefault(), method.RetAttrs, methodContext);
                Parameters(method.Params.OrEmpty(), methodContext);
            }
            foreach (var field in fields) field.Attrs = Minimize(field.Type.OrDefault(), field.Attrs, context);
            foreach (var property in properties) property.Attrs = Minimize(property.Type.OrDefault(), property.Attrs, context);
        }

        void Parameters(BirParameter[] parameters, int? context)
        {
            foreach (var parameter in parameters) parameter.Attrs = Minimize(parameter.Type.OrDefault(), parameter.Attrs, context);
        }

        OptionalField<BirAttribute[]> Minimize(TypeNode physical, OptionalField<BirAttribute[]> attributes, int? context)
        {
            if (!attributes.HasValue) return attributes;
            var rows = attributes.Value;
            BirAttribute carrier = null;
            foreach (var row in rows)
            {
                var name = (row.Attr.OrDefault() as TypeNode.Fqn)?.Name;
                if (name is AKNullableGen or AKSuspendFn or AKCollIdentity or AKExtFn or AKCtxFnType) return attributes;
                if (name != AKType) continue;
                if (carrier != null || row.AttrExternal.OrDefault()) return attributes;
                carrier = row;
            }
            if (carrier == null || carrier.Args.OrEmpty() is not [
                BirAttributeLiteral { Value.Value: BirLiteral.TextLiteral { Value: TypeNodeCarrier.Codec } },
                BirOpaqueBytes { Bytes.HasValue: true } body]) return attributes;
            var source = TypeNodeCarrier.Decode(TypeNodeCarrier.Codec, body.Bytes.Value);
            if (!SameScalar(source, physical, rows, context)) return attributes;
            return rows.Where(attribute => !ReferenceEquals(attribute, carrier)).ToArray();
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
                var selected = physicalName.Assembly is { } scope
                    ? references.ResolveRefTypeIn(physicalName.Name, scope)
                    : localTypes.Contains(physicalName.Name) ? null : references.ResolveRefType(physicalName.Name);
                if (selected?.FullName != clr.Name ||
                    selected.Assembly.GetName().Name is not ("System.Private.CoreLib" or "System.Runtime" or "mscorlib" or "netstandard"))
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
