using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class EnumIntrinsicLowering
{
    internal static void SelfTest()
    {
        var refs = ReferenceMetadataIndex.Build(Array.Empty<string>());
        var parameter = new TypeNode.Tv("method", 0);
        var generic = new BirEnumValues { Type = parameter };
        var input = new BirParameter { Name = "value", Type = new TypeNode.Fqn("Ordinary") };
        var ordinary = new BirEnumOrdinal { Type = input.Type, E = new BirLocal { Binding = input.Binding } };
        var method = new BirFunctionDeclaration { Name = "use", Params = new[] { input },
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Body = new IBirStatement[] {
                new BirExpressionStatement { Expr = generic }, new BirExpressionStatement { Expr = ordinary } } };
        var file = new BirFileDeclaration { Methods = new[] { method }, Types = new IBirTypeDeclaration[] {
            new BirEnumDefinition { Kind = "enum", Name = "Ordinary", Entries = new[] {
                new BirEnumEntryDeclaration { Name = "FIRST", Ordinal = 0 }, new BirEnumEntryDeclaration { Name = "SECOND", Ordinal = 1 } } } } };
        var physical = ClrEnumLowering.Apply(new[] { file }, out var parse);
        var runtime = EnumValueLowering.Apply(file, refs, EnumValueLowering.CollectRichInstanceFields(new[] { file }),
            new HashSet<string> { "Ordinary" }, physical, parse, (_, _, _, _, _) => false);
        if (!runtime || ((BirExpressionStatement)method.Body.Value[0]).Expr.Value is not BirCast { Type.Value: TypeNode.Array { Elem: TypeNode.Tv { Scope: "method", I: 0 } },
                E.Value: BirCallStatic { Method.Value: "kotlinEnumValues", Args.Value: [BirClassReference { Type.Value: TypeNode.Tv { Scope: "method", I: 0 } }] } }
            || !parse.ContainsKey("Ordinary") || physical.ContainsKey("Ordinary") || ordinary.Type.IsPresent || ordinary.Values.IsPresent)
            throw new InvalidOperationException("Typed enum values lost the runtime operation/frame or ordinary ordinal's constant-time form");

        var enumType = new TypeNode.Fqn("EnumType");
        var storage = new TypeNode.Fqn("StorageType");
        var frame = new NullableRepresentationFrame(1, Array.Empty<int>(), physicalOrder: new[] { 1, 0 }, storageIndices: new[] { 0 });
        var arguments = new TypeNode[] { storage, enumType };
        if (!ReferenceEquals(SourceArgument(arguments, frame), enumType) || SourceArgument(arguments, null) != null
            || SourceArgument(new TypeNode[] { enumType }, frame) != null)
            throw new InvalidOperationException("Typed enum intrinsic lost its selected source argument frame");
        var rich = new TypeNode.Fqn("MappedEntry");
        var valuesApi = new BirFunctionDeclaration { Name = "chosenEntriesApi", DeclarationId = "enum:values", Ret = new TypeNode.Array(rich) };
        var parseApi = new BirFunctionDeclaration { Name = "chosenParseApi", DeclarationId = "enum:parse", Ret = rich,
            Params = new[] { new BirParameter { Name = "name", Type = new TypeNode.Fqn("kotlin.String") } } };
        var richOwner = new BirClassDefinition { Kind = "class", Name = rich.Name, EnumRich = true,
            Methods = new[] { new BirFunctionDeclaration { Name = "valueOf", DeclarationId = "enum:namesake" }, valuesApi, parseApi },
            RichEnum = new BirRichEnumDeclaration { Values = "enum:values", ValueOf = "enum:parse" } };
        var localApis = CollectRichEnums([new BirFileDeclaration { Types = new IBirTypeDeclaration[] { richOwner } }]);
        var valueOfArgument = new BirCallStatic {
            Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Probe")),
            Method = "name", Args = Array.Empty<IBirExpression>(), Ret = new TypeNode.Fqn("kotlin.String") };
        var framedCall = new BirCallStatic { Method = "allocatedName", Target = BirStaticTarget.Kotlin("enum-values-frame"), TypeArgs = arguments, Args = Array.Empty<IBirExpression>() };
        var richParse = new BirEnumParse { Type = rich, Arg = valueOfArgument };
        var explicitOwner = new BirCallStatic {
            Target = BirStaticTarget.Lowered(new TypeNode.Fqn("User")),
            Method = "enumValues", TypeArgs = new TypeNode[] { rich }, Args = Array.Empty<IBirExpression>() };
        var sourceMethod = new BirFunctionDeclaration { Name = "source", DeclarationId = "enum:source", Params = Array.Empty<BirParameter>(), Body = new IBirStatement[] {
            new BirExpressionStatement { Expr = framedCall }, new BirExpressionStatement { Expr = richParse }, new BirExpressionStatement { Expr = explicitOwner } } };
        var sources = new[] { sourceMethod };
        var uses = new BirFileDeclaration { Methods = sources, Types = Array.Empty<IBirTypeDeclaration>() };
        SourceModuleIndex.Declaration? Select(string id) => id == "enum-values-frame"
            ? new("kotlin.LibraryKt", "enumValues", 0, true) : null;
        Apply(uses, localApis, Select, refs,
            new Dictionary<string, NullableRepresentationFrame> { ["enum-values-frame"] = frame });
        var richCall = ((BirExpressionStatement)sourceMethod.Body.Value[1]).Expr.Value as BirCallStatic;
        if (!ReferenceEquals(uses.Methods.Value, sources) || !ReferenceEquals(uses.Methods.Value[0], sourceMethod)
            || ((BirExpressionStatement)sourceMethod.Body.Value[0]).Expr.Value is not BirEnumValues { Type.Value: TypeNode.Fqn { Name: "EnumType" } }
            || richCall?.Method.OrDefault() != "chosenParseApi" || richCall.DeclarationId.Value != "enum:parse" || richCall.Ret.Value != rich
            || richCall.Sig.Value is not [TypeNode.Fqn { Name: "kotlin.String" }] || ReferenceEquals(richCall.Args.Value[0], valueOfArgument)
            || !ReferenceEquals(((BirExpressionStatement)sourceMethod.Body.Value[2]).Expr.Value, explicitOwner))
            throw new InvalidOperationException("Typed enum intrinsic changed owning declarations, selected frame, rich descriptor or explicit owner");
        var shadow = new BirCallStatic { Method = "enumValues", Target = BirStaticTarget.Kotlin("user-namesake"), TypeArgs = new TypeNode[] { rich }, Args = Array.Empty<IBirExpression>() };
        var shadowFile = new BirFileDeclaration { Fields = new[] { new BirFieldDeclaration { Name = "shadow", Init = shadow } } };
        Apply(shadowFile, localApis, Select, refs,
            new Dictionary<string, NullableRepresentationFrame>());
        if (!ReferenceEquals(shadowFile.Fields.Value[0].Init.Value, shadow))
            throw new InvalidOperationException("Typed enum intrinsic selected a user top-level shadow");
        var mappedValues = RichEnumCall(rich, localApis[rich.Name].Values, null);
        var mappedParse = RichEnumCall(rich, localApis[rich.Name].Parse, valueOfArgument);
        if (mappedValues.DeclarationId.Value != "enum:values"
            || BirNodeType.Of(mappedValues) != new TypeNode.Array(rich) || BirNodeType.Of(mappedParse) != rich
            || ArrayConstructionLowering.ArrayElementOf(BirGraphStaticType.Surface((IBirExpression)mappedValues, new Dictionary<BirLocalBinding, TypeNode>())) != rich)
            throw new InvalidOperationException("Typed rich enum API lost its exact array/result type before array lowering");
        // Exercise the actual continuing owner, rather than only the static
        // type helper that supplies its element derivation.
        var arraySource = new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration {
            Name = "enumerate", Static = true, Params = Array.Empty<BirParameter>(),
            Ret = new TypeNode.Fqn("kotlin.Unit"), Body = new IBirStatement[] {
                new BirForArray { Var = "entry", Array = mappedValues, Body = Array.Empty<IBirStatement>() },
            },
        } } };
        ArrayConstructionLowering.Apply(arraySource, refs);
        if (((BirForArray)arraySource.Methods.Value[0].Body.Value[0]).Elem.Value != rich)
            throw new InvalidOperationException("The continuing array owner lost the generated rich API's element type");
        Console.WriteLine("[enum intrinsic frame] self-test OK (owning declarations, shadow/owner selection, ordinary frame, rich descriptors)");
    }
}
