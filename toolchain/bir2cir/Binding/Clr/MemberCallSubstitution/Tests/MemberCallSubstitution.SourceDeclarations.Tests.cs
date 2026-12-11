using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class MemberCallSubstitution
{
    internal static void SourceDeclarationSnapshotsSelfTest()
    {
        var text = new TypeNode.Fqn("kotlin.String");
        var sourceArguments = new TypeNode[] { text };
        var parameterType = new TypeNode.Fqn("Container", sourceArguments);
        BirFunctionDeclaration Accessor(string name) => new() {
            Name = name, DeclarationId = name + "-id", PropertyName = "value", PropertyAccessor = "get",
            Params = new[] { new BirParameter { Name = "index", Type = parameterType } }, Ret = text,
        };
        var first = Accessor("first"); var second = Accessor("second");
        var bridge = Accessor("bridge"); bridge.PhysicalSlotBridge = true;
        var generic = Accessor("generic"); generic.TypeParams = new[] { new BirTypeParameter { Name = "T" } };
        var owner = new BirClassDefinition { Kind = "class", Name = "Owner", Methods = new[] { first, bridge, second, generic } };
        var nested = new BirClassDefinition { Kind = "class", Name = "Nested", Methods = new[] { Accessor("nested") } };
        var factoryFrame = new NullableRepresentationFrame(1, new[] { 0 });
        BirFunctionDeclaration Factory(string id, string marker, string kind) => new() {
            Name = id, DeclarationId = id, Ret = new TypeNode.Array(text), NullableRepresentationFrame = factoryFrame,
            Params = new[] { new BirParameter { Name = "before", Type = text },
                new BirParameter { Name = "values", Type = new TypeNode.Array(text), Mods = new BirModifiers { Vararg = true } } },
            Attrs = new[] { new BirAttribute { Attr = new TypeNode.Fqn(marker), Args = new IBirAttributeValue[] {
                new BirAttributeLiteral { Type = text, Value = new BirLiteral.TextLiteral(kind) },
            } } },
        };
        var arrayFactory = Factory("array-factory", "kotlin.clr.ClrArrayFactory", "array");
        var memberFactory = Factory("member-factory", "kotlin.clr.ClrArrayFactory", "sized");
        var nestedFactory = Factory("nested-factory", "kotlin.clr.ClrArrayFactory", "sized");
        nested.Methods = nested.Methods.Value.Append(nestedFactory).ToArray();
        var host = new BirFunctionDeclaration { Name = "host", Body = new IBirStatement[] {
            new BirExpressionStatement { Expr = new BirNewSam { SynthClass = nested } },
        } };
        owner.Methods = owner.Methods.Value.Append(memberFactory).ToArray();
        var root = new BirFileDeclaration { FileClass = "Snapshots", Methods = new[] { arrayFactory, host, Accessor("top-level") },
            Types = new IBirTypeDeclaration[] { owner } };
        var properties = CollectLocalPropertyAccessors(new[] { root });
        // Each type member accessor declaration is found by its own id: namesakes on one owner stay distinct, a
        // physical bridge is no declaration, and nested executable owners are collected.
        var expected = new[] { "first", "second", "generic", "nested" };
        if (properties.Count != expected.Length
            || expected.Any(name => !properties.TryGetValue(name + "-id", out var actual) || actual != name)
            || properties.ContainsKey("bridge-id"))
            throw new InvalidOperationException("Property snapshots lost a declaration id, a namesake, or the bridge exclusion");
        var aliased = new BirClassDefinition { Kind = "class", Name = "Aliased", Methods = new[] { Accessor("aliased") },
            Attrs = new[] { new BirAttribute { Attr = new TypeNode.Fqn("kotlin.clr.ClrTypeAlias") } } };
        if (CollectLocalPropertyAccessors(new[] { new BirFileDeclaration { Types = new IBirTypeDeclaration[] { aliased } } }).Count != 0)
            throw new InvalidOperationException("A @ClrTypeAlias class's accessor binding was collected as a local accessor");
        var anonymous = Accessor("anonymous"); anonymous.DeclarationId = default;
        var conflicting = Accessor("conflict"); conflicting.DeclarationId = "first-id";
        if (CollectLocalPropertyAccessors(new[] { new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
                new BirClassDefinition { Kind = "class", Name = "Anonymous", Methods = new[] { anonymous } } } } }).Count != 0)
            throw new InvalidOperationException("An accessor without a declaration id became selectable");
        try
        {
            CollectLocalPropertyAccessors(new[] { new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
                new BirClassDefinition { Kind = "class", Name = "Conflict", Methods = new[] { first, conflicting } } } } });
            throw new InvalidOperationException("One declaration id with two physical names was accepted");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("two physical names")) { }
        var factories = CollectLocalFactories(new[] { root });
        if (factories.Count != 2 || factories.ContainsKey("nested-factory")
            || factories["array-factory"].ArrayKind != "array"
            || factories["member-factory"].ArrayKind != "sized"
            || factories["array-factory"].ArrayElementHint != "kotlin.String"
            || !ReferenceEquals(factories["array-factory"].Frame, factoryFrame))
            throw new InvalidOperationException("Factory snapshot lost exact declaration identity, frame, or declaration-only traversal");
        sourceArguments[0] = new TypeNode.Fqn("kotlin.Int");
        first.Name = "renamed"; arrayFactory.DeclarationId = "changed"; arrayFactory.Params.Value[1].Mods.Value.Vararg = false;
        if (properties["first-id"] != "first" || !factories.ContainsKey("array-factory"))
            throw new InvalidOperationException("Declaration snapshots retain mutable declaration/type storage");
    }
}
