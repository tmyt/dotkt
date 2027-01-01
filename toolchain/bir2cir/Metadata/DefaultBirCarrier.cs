using System;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// kotc states the default expression and its Kotlin argument position. The CLR layer freezes that source fact
// before ordinary walkers can lower it, and owns the physical compiler-metadata attribute just as for inline BIR.
static class DefaultBirCarrier
{
    internal static bool IsDefault(BirAttribute attribute) =>
        !attribute.AttrExternal.OrDefault() && attribute.Attr.OrDefault() is TypeNode.Fqn { Name: CompilerCarrierCatalog.Body }
        && attribute.Args.Value[0] is BirConstant { Value.Value: BirLiteral.IntegerLiteral { Value: >= 0 } };

    internal static BirFileDeclaration FreezeSourceDefaults(BirFileDeclaration root)
    {
        return (BirFileDeclaration)root.Rewrite(node =>
        {
            if (node is not BirParameter { DefaultBir.HasValue: true } parameter) return node;
            var source = parameter.DefaultBir.Value;
            return parameter with {
                DefaultBir = default,
                Attrs = parameter.Attrs.OrEmpty().Append(Create(source.Index.Value, (BirGraphValue)source.Body.Value)).ToArray(),
            };
        });
    }

    internal static BirAttribute Create(int index, BirGraphValue body)
    {
        DeclarationSelectionCustody.Publish(body, $"default payload {index}");
        return ExecutableBirCodec.Carrier(ExecutableBirCodec.EncodeExpression(ExecutableBirCodec.Codec, (IBirExpression)body), index);
    }

    // An inline formal is not a CLR parameter. Its nested default travels as
    // an expression in the enclosing operand stream, not as an attribute blob.
    internal static BirDefaultBody Unpack(BirAttribute attribute) => new() {
        Index = (int)((BirLiteral.IntegerLiteral)((BirConstant)attribute.Args.Value[0]).Value.Value).Value,
        Body = OptionalField<IBirExpression>.Of(Decode(attribute)),
    };

    internal static IBirExpression Decode(BirAttribute attribute) => Decode(attribute, null);

    static IBirExpression Decode(BirAttribute attribute, Guid? module, DefinitionImports imports = null)
    {
        var arguments = attribute.Args.Value;
        var codec = ((BirLiteral.TextLiteral)((BirConstant)arguments[1]).Value.Value).Value;
        return ExecutableBirCodec.ReadExpression(codec, ((BirOpaqueBytes)arguments[2]).Bytes.Value, module, imports);
    }

    internal static IBirExpression Import(string codec, byte[] content, string producerAssembly, string path,
        Guid? module = null, DefinitionImports imports = null) =>
        (IBirExpression)MaterializedBirPayload.AdmitImported(
            (BirGraphValue)ExecutableBirCodec.ReadExpression(codec, content, module, imports),
            producerAssembly, path, module, imports);

    internal static IBirExpression OfParameter(BirParameter parameter) => parameter.Attrs.OrEmpty()
        .Where(IsDefault)
        .Select(Decode).SingleOrDefault();

    internal static Dictionary<int, IBirExpression> ForDeclaration(IEnumerable<BirParameter> parameters) =>
        parameters.SelectMany(parameter => parameter.Attrs.OrEmpty()).Where(IsDefault).ToDictionary(
            attribute => (int)((BirLiteral.IntegerLiteral)((BirConstant)attribute.Args.Value[0]).Value.Value).Value, Decode);

    internal static void Rewrite(BirAttribute attribute, Func<IBirExpression, IBirExpression> rewrite,
        Guid? module = null, DefinitionImports imports = null)
    {
        var arguments = attribute.Args.Value;
        var codec = ((BirLiteral.TextLiteral)((BirConstant)arguments[1]).Value.Value).Value;
        var payload = rewrite(Decode(attribute, module, imports));
        DeclarationSelectionCustody.Publish((BirGraphValue)payload, "default payload");
        ((BirOpaqueBytes)arguments[2]).Bytes = ExecutableBirCodec.EncodeExpression(codec, payload);
    }

    internal static void SelfTest()
    {
        var body = new BirValueBlock {
            Stmts = new IBirStatement[] { new BirSourcePoint { Span = new BirSourceSpan { F = "default.kt", L = 7, C = 1, El = 7, Ec = 2 } } },
            Result = new BirConstant { Type = new TypeNode.Fqn("kotlin.Int"), Value = new BirLiteral.IntegerLiteral(42) },
        };
        var source = new BirParameter { Name = "value", Type = new TypeNode.Fqn("kotlin.Int"),
            DefaultBir = new BirDefaultBody { Index = 2, Body = body } };
        var input = new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration { Params = new[] { source } } } };
        var frozenParameter = FreezeSourceDefaults(input).Methods.Value[0].Params.Value[0];
        if (OfParameter(frozenParameter) is not BirValueBlock {
                Result.Value: BirConstant { Value.Value: BirLiteral.IntegerLiteral { Value: 42 } },
                Stmts.Value: [BirSourcePoint { Span.Value.L.Value: 7 }] })
            throw new InvalidOperationException("Typed default carrier decoding lost its expression or source facts");
        var frozen = frozenParameter.ToDom();
        var wireAttribute = frozen["attrs"][0];
        if (frozen["defaultBir"] != null
            || !((BirGraphValue)ExecutableBirCodec.ReadExpression(wireAttribute["args"][1]["value"].GetValue<string>(),
                Convert.FromBase64String(wireAttribute["args"][2]["bytes"].GetValue<string>()))).StructurallyEquals(body)
            || !source.DefaultBir.HasValue)
            throw new InvalidOperationException("Default BIR source fact did not round-trip through the shared codec");
        if (TypeJson.OwnerName(wireAttribute["argTypes"][0]) != "System.Int32"
            || TypeJson.OwnerName(wireAttribute["argTypes"][1]) != "System.String")
            throw new InvalidOperationException("Default carrier must name its exact physical constructor slots");
        var attribute = frozenParameter.Attrs.Value[0];
        var arguments = attribute.Args.Value;
        MaterializedBirPayload.HideSourceSpans(attribute);
        if (Decode(attribute) is not BirValueBlock { Stmts.Value: [BirSourcePoint { Span.IsPresent: false }] }
            || body.Stmts.Value[0] is not BirSourcePoint { Span.HasValue: true }
            || !ReferenceEquals(arguments, attribute.Args.Value)
            || ((BirConstant)arguments[0]).Value.Value is not BirLiteral.IntegerLiteral { Value: 2 })
            throw new InvalidOperationException("Default carrier rewriting changed source ownership or argument position");
    }
}
