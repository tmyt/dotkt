using System;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// kotc states the default expression and its Kotlin argument position. The CLR layer freezes that source fact
// before ordinary walkers can lower it, and owns the physical compiler-metadata attribute just as for inline BIR.
static class DefaultBirCarrier
{
    internal const string AttributeName = CompilerCarrierCatalog.Default;

    internal static BirFileDeclaration FreezeSourceDefaults(BirFileDeclaration root)
    {
        var cells = root.RefTypes.OrEmpty();
        return (BirFileDeclaration)root.Rewrite(node =>
        {
            if (node is not BirParameter { DefaultBir.HasValue: true } parameter) return node;
            var source = parameter.DefaultBir.Value;
            return parameter with {
                DefaultBir = default,
                Attrs = parameter.Attrs.OrEmpty().Append(Create(source.Index.Value, WithOwnedCells((BirGraphValue)source.Body.Value, cells))).ToArray(),
            };
        });
    }

    // The cells a default allocates belong to each evaluation site; the payload
    // carries their recipes instead of naming the producer's physical cells.
    static BirGraphValue WithOwnedCells(BirGraphValue body, IReadOnlyCollection<BirRefTypeDeclaration> registry)
    {
        var owned = LocalFieldDefinitions.CaptureDefaultCells(body, registry);
        if (owned.Length == 0) return body;
        if (body is BirDefaultCarrier carrier)
        {
            var owner = (BirDefaultCarrier)carrier.DeepClone();
            owner.RefTypes = owned;
            return owner;
        }
        return new BirDefaultCarrier { Expr = OptionalField<IBirExpression>.Of((IBirExpression)body),
            Lifted = Array.Empty<BirFunctionDeclaration>(), RefTypes = owned };
    }

    internal static BirAttribute Create(int index, BirGraphValue body) => new()
    {
        Attr = new TypeNode.Fqn(AttributeName),
        LocalCtorIndex = RoundtripMetadata.CompilerCarrierConstructorIndex,
        ArgTypes = new TypeNode[] { new TypeNode.Fqn("System.Int32"), new TypeNode.Fqn("System.String"),
            new TypeNode.Array(new TypeNode.Fqn("System.Byte")) },
        Args = new IBirAttributeValue[] {
            new BirConstant { Type = new TypeNode.Fqn("System.Int32"), Value = new BirLiteral.IntegerLiteral(index) },
            new BirConstant { Type = new TypeNode.Fqn("System.String"), Value = new BirLiteral.TextLiteral(ExecutableBirCodec.Codec) },
            new BirOpaqueBytes { Bytes = ExecutableBirCodec.EncodeExpression(ExecutableBirCodec.Codec, (IBirExpression)body) },
        },
    };

    internal static IBirExpression Decode(BirAttribute attribute)
    {
        var arguments = attribute.Args.Value;
        var codec = ((BirLiteral.TextLiteral)((BirConstant)arguments[1]).Value.Value).Value;
        return ExecutableBirCodec.ReadExpression(codec, ((BirOpaqueBytes)arguments[2]).Bytes.Value);
    }

    internal static IBirExpression OfParameter(BirParameter parameter) => parameter.Attrs.OrEmpty()
        .Where(attribute => attribute.Attr.OrDefault() is TypeNode.Fqn { Name: AttributeName })
        .Select(Decode).SingleOrDefault();

    internal static void Rewrite(BirAttribute attribute, Func<IBirExpression, IBirExpression> rewrite)
    {
        var arguments = attribute.Args.Value;
        var codec = ((BirLiteral.TextLiteral)((BirConstant)arguments[1]).Value.Value).Value;
        var payload = rewrite(Decode(attribute));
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

        // A default that allocates a captured cell carries that cell's recipe;
        // an unrelated cell of the same file stays behind.
        var cellType = new TypeNode.Fqn("dotkt$Default$Ref$0");
        var allocation = new BirValueBlock {
            Stmts = new IBirStatement[] { new BirVariable { Name = "count", Type = cellType,
                Init = new BirNew { Type = cellType, Args = new IBirExpression[] { new BirConstant {
                    Type = new TypeNode.Fqn("kotlin.Int"), Value = new BirLiteral.IntegerLiteral(40) } },
                    ArgTypes = new TypeNode[] { new TypeNode.Fqn("kotlin.Int") } } } },
            Result = new BirFieldGet { OwnerType = cellType, Recv = new BirLocal { Name = "count" }, Name = "v", SourceFieldId = "cell-0" },
        };
        var cells = new[] {
            new BirRefTypeDeclaration { Name = cellType.Name, Elem = new TypeNode.Fqn("kotlin.Int"),
                TypeParams = Array.Empty<BirTypeParameter>(), SourceFieldId = "cell-0" },
            new BirRefTypeDeclaration { Name = "dotkt$Default$Ref$1", Elem = new TypeNode.Fqn("kotlin.String"),
                TypeParams = Array.Empty<BirTypeParameter>(), SourceFieldId = "cell-1" },
        };
        var cellInput = new BirFileDeclaration { RefTypes = cells, Methods = new[] { new BirFunctionDeclaration { Params = new[] {
            new BirParameter { Name = "value", Type = new TypeNode.Fqn("kotlin.Int"),
                DefaultBir = new BirDefaultBody { Index = 0, Body = allocation } } } } } };
        if (OfParameter(FreezeSourceDefaults(cellInput).Methods.Value[0].Params.Value[0]) is not BirDefaultCarrier {
                Expr.Value: BirValueBlock, Lifted.Value.Length: 0,
                RefTypes.Value: [BirRefTypeDeclaration { Name.Value: "dotkt$Default$Ref$0", SourceFieldId.Value: "cell-0" }] })
            throw new InvalidOperationException("A default payload must carry exactly the cells it allocates");
    }
}
