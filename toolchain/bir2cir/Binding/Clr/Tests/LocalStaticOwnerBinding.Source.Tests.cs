using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class LocalStaticOwnerBinding
{
    internal static void SelfTestSource()
    {
        var integer = new TypeNode.Fqn("kotlin.Int");
        var method = new BirFunctionDeclaration { Name = "invoke", Static = true, DeclarationId = "invoke-function" };
        var getter = new BirFunctionDeclaration { Name = "readValue", Static = true, PropertyName = "value", PropertyAccessor = "get",
            DeclarationId = "value-getter" };
        var generated = new BirFunctionDeclaration { Name = "helper", Static = true, Generated = true };
        var type = new BirClassDefinition { Name = "PhysicalCarrier", StaticCarrier = new BirStaticCarrier { Owner = "SourceOwner" },
            Methods = new[] { method, getter, generated } };
        var producer = new BirFileDeclaration { FileClass = "Producer", Types = new IBirTypeDeclaration[] { type } };
        var index = Collect(new[] { producer });
        Require(index.Count == 1 && index["SourceOwner"].PhysicalOwner == "PhysicalCarrier"
            && index["SourceOwner"].Declarations.Count == 2
            && index["SourceOwner"].Declarations["invoke-function"] == ("invoke", false)
            && index["SourceOwner"].Declarations["value-getter"] == ("readValue", true), "exact source/carrier declaration index");
        BirCallStatic Call(string member) => new() { Target = BirStaticTarget.Lowered(ownerType: new TypeNode.Fqn("SourceOwner")),
        Method = member,
            ArgTypes = new TypeNode[] { integer }, Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding(), Sty = integer } } };
        var call = Call("invoke"); call.Sig = OptionalField<TypeNode[]>.Null; call.Target = call.Target.WithDeclarationId("invoke-function");
        // A function call is the declaration its id selects: a same-name call without that id is not a selection,
        // and a function's id never stands in for a property marker.
        var unselectedFunction = Call("invoke");
        var functionAsProperty = Call("invoke"); functionAsProperty.Prop = "get"; functionAsProperty.Target = functionAsProperty.Target.WithDeclarationId("invoke-function");
        var property = Call("value"); property.Prop = "get"; property.Target = property.Target.WithDeclarationId("value-getter");
        var unresolvedProperty = Call("missing"); unresolvedProperty.Prop = "set";
        // Same source name and role without the selected declaration is not a selection.
        var namesake = Call("value"); namesake.Prop = "get";
        var helper = Call("helper");
        var explicitNull = Call("invoke"); explicitNull.Target = explicitNull.Target.WithOwner(OptionalField<TypeNode>.Null);
        var explicitEmpty = Call("invoke"); explicitEmpty.Sig = Array.Empty<TypeNode>(); explicitEmpty.Target = explicitEmpty.Target.WithDeclarationId("invoke-function");
        var operations = new[] { call, property, unresolvedProperty, namesake, helper, explicitNull, explicitEmpty,
            unselectedFunction, functionAsProperty };
        var body = operations.Select(x => (IBirStatement)new BirExpressionStatement { Expr = x }).ToArray();
        var consumerMethod = new BirFunctionDeclaration { Name = "consumer", Body = body };
        var consumer = new BirFileDeclaration { FileClass = "Consumer", Methods = new[] { consumerMethod } };
        Require(ReferenceEquals(Apply(consumer, index), consumer) && ReferenceEquals(consumerMethod.Body.Value, body), "owning declaration and body identity");
        Require(call.Owner.OrDefault() is TypeNode.Fqn { Name: "PhysicalCarrier" } && !call.OwnerType.IsPresent
            && call.Sig.Value.Length == 1 && !ReferenceEquals(call.Sig.Value, call.ArgTypes.Value), "exact owner and independent signature fill");
        Require(property.Method.OrDefault() == "readValue" && !property.Prop.IsPresent
            && property.PropertyName.OrDefault() == "value" && property.PropertyAccessor.OrDefault() == "get", "source property identity survives accessor allocation");
        Require(namesake.Method.OrDefault() == "value" && namesake.Prop.OrDefault() == "get" && namesake.OwnerType.HasValue,
            "a property call without its selected declaration was bound by source name and role");
        Require(unselectedFunction.OwnerType.HasValue && !unselectedFunction.Owner.IsPresent
            && functionAsProperty.OwnerType.HasValue && functionAsProperty.Prop.OrDefault() == "get",
            "a static function call without its selected declaration was bound by name");
        Require(unresolvedProperty.OwnerType.HasValue && helper.OwnerType.HasValue && explicitNull.Owner.IsNull
            && explicitNull.OwnerType.HasValue && explicitEmpty.Sig.Value.Length == 0, "unselected, generated, explicit-null owner and empty signature are not reinterpreted");
        var conflict = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { new BirClassDefinition {
            Name = "OtherCarrier", StaticCarrier = new BirStaticCarrier { Owner = "SourceOwner" }, Methods = new[] { method },
        } } };
        try { Collect(new[] { producer, conflict }); throw new Exception("missing conflicting owner refusal"); }
        catch (InvalidOperationException error) when (error.Message.Contains("multiple local static owners")) { }
        var twin = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { new BirClassDefinition {
            Name = "PhysicalCarrier", StaticCarrier = new BirStaticCarrier { Owner = "SourceOwner" },
            Methods = new[] { new BirFunctionDeclaration { Name = "invokeTwin", Static = true, DeclarationId = "invoke-function" } },
        } } };
        try { Collect(new[] { producer, twin }); throw new Exception("missing duplicate declaration refusal"); }
        catch (InvalidOperationException error) when (error.Message.Contains("has two physical methods")) { }
        Console.WriteLine("[typed local static owners] self-test OK (module snapshot, explicit carrier, declaration identity, presence and exclusions)");

        static void Require(bool condition, string site)
        {
            if (!condition) throw new InvalidOperationException("Local static owner source self-test failed: " + site);
        }
    }
}
