using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RoundtripMetadata
{
    // Local declaration identities have already been transferred and used for
    // binding. The CLR surface publishes only standard metadata, in both DLLs.
    static void CompleteClrClass(BirClassDefinition type)
    {
        type.Attrs = Add(type.Attrs, NrtMarker(ANullableCtx, HeaderMarker(ANullableCtx, "System.Byte", 1)), prepend: true);
        type.ClrClassAbi = default;
        type.RoundtripTypeHeaderPending = default;
        type.RoundtripSupertypesPre = default;
        foreach (var generic in type.TypeParams.OrEmpty())
            generic.Attrs = Add(generic.Attrs, NullableAttribute(new[] { 2 }));

        foreach (var constructor in type.Ctors.OrEmpty())
        {
            constructor.RoundtripMetadataPending = default;
            constructor.RoundtripDeclarationIdentity = default;
            CompleteClrParameters(constructor.Params.OrEmpty());
        }
        foreach (var method in type.Methods.OrEmpty())
        {
            method.RoundtripMetadataPending = default;
            method.RoundtripDeclarationIdentity = default;
            method.KotlinPropertyAccessorCarrier = default;
            method.RetKotlinType = default;
            method.NullableGenericRet = default;
            method.CollIdentityRet = default;
            method.RetAttrs = Add(method.RetAttrs, NullableAttribute(method.RetNullableFlags));
            CompleteClrParameters(method.Params.OrEmpty());
        }
        foreach (var field in type.Fields.OrEmpty())
        {
            field.RoundtripMetadataPending = default;
            field.KotlinType = default;
            field.NullableGeneric = default;
            field.CollIdentity = default;
            field.Attrs = Add(field.Attrs, NullableAttribute(field.NullableFlags), prepend: true);
        }
        foreach (var property in type.Properties.OrEmpty())
        {
            property.RoundtripMetadataPending = default;
            property.KotlinType = default;
            property.NullableGeneric = default;
            property.CollIdentity = default;
            property.Attrs = Add(property.Attrs, NullableAttribute(property.NullableFlags), prepend: true);
        }
    }

    static void CompleteClrParameters(IEnumerable<BirParameter> parameters)
    {
        foreach (var parameter in parameters)
        {
            parameter.RoundtripMetadataPending = default;
            parameter.KotlinType = default;
            parameter.NullableGeneric = default;
            parameter.CollIdentity = default;
            parameter.Attrs = Add(parameter.Attrs, NullableAttribute(parameter.NullableFlags), prepend: true);
        }
    }
}
