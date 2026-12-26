using System.Text;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CirDeclarationProjection
{
    // Current source fixtures enter the real owning projection directly. These
    // helpers are test-only, not a second implementation of physical projection.
    internal static CirFileDeclaration ReadCirFileDeclaration(JsonNode source, bool runtimeMode = false)
        => ReadCirFileDeclaration(BirGraphDom.ReadBirFileDeclaration(source), runtimeMode);

    static CirFileDeclaration ReadCirFileDeclaration(BirFileDeclaration graph, bool runtimeMode = false)
    {
        RoundtripMetadata.CompleteMetadata(graph, runtimeMode);
        RoundtripMetadata.FinalizeDeclarationRecords(graph, runtimeMode, reportDefinitionRows: runtimeMode);
        var emitted = graph.Types.OrEmpty().Select(TypedCirProjection.TypeName).ToHashSet(StringComparer.Ordinal);
        return new TypedCirProjection(emitted, new BirTypeLowering.PhysicalTypeContext(null, refBuild: true)).ProjectCirFileDeclaration(graph);
    }

    static CirNode ReadCirNode(JsonNode source, params int[] argumentBindings)
    {
        var node = source.DeepClone();
        if (node["k"]?.GetValue<string>() != "var")
            node = new JsonObject { ["k"] = "exprStmt", ["expr"] = node };
        return ProjectFixtureBody(BirGraphDom.ReadBirFunctionDeclaration(new JsonObject {
            ["name"] = "probe", ["static"] = true, ["ret"] = TypeJson.Fqn("System.Void"),
            ["params"] = new JsonArray(argumentBindings.Select(binding =>
                (JsonNode)new JsonObject { ["binding"] = binding, ["type"] = TypeJson.Fqn("System.Object") }).ToArray()),
            ["body"] = new JsonArray(node),
        }));
    }

    static CirNode ProjectFixtureBody(BirFunctionDeclaration method)
    {
        var body = new TypedCirProjection(new HashSet<string>(), new BirTypeLowering.PhysicalTypeContext(null, refBuild: true))
            .ProjectCirMethod(method).Body.Value.Single();
        return body is CirExpressionStatement expression ? (CirNode)expression.Expr : (CirNode)body;
    }

    internal static void SelfTest()
    {
        // Hand prepared source facts to the real metadata owner and typed projection.
        var nested = new TypeNode.Fqn("Physical.Container", [new TypeNode.Fqn("kotlin.collections.List",
            [new TypeNode.Fqn("kotlin.Int")])]);
        var physicalSlot = new TypeNode.Fqn("Physical.Container", [new TypeNode.Fqn("System.Collections.Generic.IReadOnlyList",
            [new TypeNode.Fqn("int")])]);
        var method = new BirFunctionDeclaration { Name = "M", Static = true, Override = false, Virtual = false,
            Params = new[] { new BirParameter { Name = "value", Type = physicalSlot, KotlinType = nested } },
            Ret = physicalSlot, RetKotlinType = nested, Body = Array.Empty<IBirStatement>(), LocalMethodDefinitionSlot = 0 };
        var source = new BirFileDeclaration { FileClass = "Probe", Methods = new[] { method },
            Fields = new[] { new BirFieldDeclaration { Name = "F", Type = physicalSlot, KotlinType = nested } },
            Properties = new[] { new BirPropertyDeclaration { Name = "P", Type = physicalSlot, KotlinType = nested, GetSlot = 0 } },
            Types = Array.Empty<IBirTypeDeclaration>() };
        RoundtripMetadata.PrepareMetadata(source, runtimeMode: false, (_, _, _, _) =>
            throw new InvalidOperationException("Exact slot fixture has no raw method identity to transfer"));
        AddCarrierDefinition(source, "KotlinDotKtAbiAttribute");
        var declarations = ReadCirFileDeclaration(source);
        if (declarations.Properties.Value[0].GetSlot.Value != declarations.Methods[0].LocalMethodDefinitionSlot.Value)
            throw new Exception("Property projection did not preserve the exact accessor slot");
        (AttributeApplication[] Site, SlotMetadataTarget Target)[] sites = [
            (declarations.Methods[0].RetAttrs.Value, SlotMetadataTarget.Return),
            (declarations.Methods[0].Params[0].Attrs.Value, SlotMetadataTarget.Parameter),
            (declarations.Fields[0].Attrs.Value, SlotMetadataTarget.Field)];
        if (declarations.Properties.Value[0].Attrs.OrEmpty().Any(a => a.Attr is TypeNode.Fqn { Name: SlotMetadataCodec.AttributeName }))
            throw new Exception("Property repeated the accessor's source type");
        foreach (var (site, target) in sites)
        {
            var attribute = site.Single(a => a.Attr is TypeNode.Fqn { Name: SlotMetadataCodec.AttributeName });
            if (attribute.Args[0] is not AttributeArgument.TextValue { Value: BirCarrier.DotKtAbiV1 } codec
                || attribute.Args[1] is not AttributeArgument.BytesValue bytes
                || !TypeNodeDataEquality.Equal((target == SlotMetadataTarget.Field
                    ? MemberMetadataCodec.Decode(codec.Value, bytes.Bytes, MemberMetadataTarget.Field).FieldSlot
                    : SlotMetadataCodec.Decode(codec.Value, bytes.Bytes, target)).Exact, nested))
                throw new Exception("Slot handoff lost its exact source metadata payload");
        }

        var runtimeMethod = Method();
        runtimeMethod[DeclarationIdentityBinding.Key] = "probe:runtime";
        runtimeMethod["declarationSourceName"] = "M";
        runtimeMethod["typeParams"] = new JsonArray(new JsonObject { ["name"] = "T" }, new JsonObject { ["name"] = "N" });
        runtimeMethod[ReifiedNullabilityWitnessLowering.SemanticIndicesKey] = new JsonArray(0);
        runtimeMethod[ReifiedNullabilityWitnessLowering.WitnessIndicesKey] = new JsonArray(1);
        runtimeMethod[FBoundStarProjectionErasure.InnerConstructorFactoryKey] = new JsonObject {
            ["inner"] = "Physical.Inner", ["declaration"] = "probe:inner", ["typeArgs"] = new JsonArray()
        };
        var runtime = File();
        runtime["types"] = new JsonArray(new JsonObject {
            ["name"] = "Physical.Carrier", ["kind"] = "class", ["base"] = null,
            ["methods"] = new JsonArray(runtimeMethod),
            ["companionCarrier"] = new JsonObject { ["owner"] = "Physical.Owner",
                ["name"] = "Companion", ["visibility"] = "public" },
            ["staticCarrier"] = new JsonObject { ["owner"] = "Physical.Owner" }
        });
        var runtimeSource = BirGraphDom.ReadBirFileDeclaration(runtime);
        var transfers = 0;
        RoundtripMetadata.PrepareMetadata(runtimeSource, runtimeMode: true, (file, owner, actualMethod, pending) => {
            if (!ReferenceEquals(file, runtimeSource) || !ReferenceEquals(owner, runtimeSource.Types.Value[0])
                || !ReferenceEquals(actualMethod, owner.Methods.Value[0]) || actualMethod.DeclarationId.Value != "probe:runtime"
                || !ReferenceEquals(actualMethod.RoundtripDeclarationIdentity.Value, pending))
                throw new InvalidOperationException("CIR metadata boundary lost its actual pending identity target");
            transfers++;
        });
        var runtimeDeclarations = ReadCirFileDeclaration(runtimeSource, runtimeMode: true);
        var physical = runtimeDeclarations.Types[0].Methods.Value[0];
        if (transfers != 1 || physical.Name != "M" || physical.TypeParams.Value.Length != 2 || !physical.Body.HasValue
            || physical.DefinitionKey.OrDefault() != "probe:runtime" || physical.Attrs.OrEmpty().Length != 0)
            throw new Exception("Runtime handoff consumption changed the physical declaration or its linkage");
        Console.WriteLine("[CIR declaration boundary] self-test OK (exact slot metadata, runtime handoffs, physical frames/linkage)");
    }

    static JsonObject Method() => new() {
        ["name"] = "M", ["static"] = true, ["override"] = false, ["virtual"] = false,
        ["params"] = new JsonArray(), ["ret"] = TypeJson.Fqn("void"), ["body"] = new JsonArray()
    };

    static JsonObject File(params JsonObject[] methods) => new() {
        ["fileClass"] = "Probe", ["fields"] = new JsonArray(),
        ["methods"] = new JsonArray(methods.Cast<JsonNode>().ToArray()), ["types"] = new JsonArray()
    };

    static void AddCarrierDefinition(BirFileDeclaration file, string name)
    {
        // Attribute admission is part of this boundary test; declaration emission is covered by real binaries.
        file.Types = file.Types.OrEmpty().Append<IBirTypeDeclaration>(new BirClassDefinition {
            Name = "DotKt.Runtime.CompilerServices." + name, Kind = "class",
        }).ToArray();
    }
}
