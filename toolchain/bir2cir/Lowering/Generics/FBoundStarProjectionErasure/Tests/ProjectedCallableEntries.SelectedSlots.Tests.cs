using DotKt.Bir;
using DotKt.Bir.Lowering;

sealed partial class ProjectedCallableEntries
{
    internal static void SelectedSlotRetirementSelfTest()
    {
        var text = new TypeNode.Fqn("System.String");
        var firstParameter = new TypeNode.Tv("type", 0);
        var secondParameter = new TypeNode.Tv("type", 1);
        var applied = new TypeNode.Fqn("Pair", [text, text]);
        var otherApplication = new TypeNode.Fqn("Pair", [text, new TypeNode.Fqn("System.Object")]);
        BirFunctionDeclaration Declare(string id, TypeNode parameter) => new() {
            Name = "Read", DeclarationId = id, Params = new[] { new BirParameter { Type = parameter } }, Ret = text,
            RoundtripDeclarationIdentity = new BirRoundtripDeclarationIdentity { DeclarationId = id },
        };
        var first = Declare("read-first", firstParameter);
        var second = Declare("read-second", secondParameter);
        var pair = new BirInterfaceDefinition { Name = "Pair", Kind = "interface", Methods = new[] { second, first },
            TypeParams = new[] { new BirTypeParameter { Name = "A" }, new BirTypeParameter { Name = "B" } } };
        BirMethodImpl Row(TypeNode.Fqn owner, BirFunctionDeclaration selected) => new() {
            Owner = owner, Member = "Read", Arity = 0, Params = new TypeNode[] { text }, Ret = text,
            LocalOverrideTarget = selected.DeclarationId.Value,
            LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(selected),
        };
        var selected = Row(applied, first);
        var sibling = Row(applied, second);
        sibling.LocalOverrideTarget = first.DeclarationId.Value;
        var beforePhysicalBinding = Row(applied, first);
        beforePhysicalBinding.LocalMethodDefinition = null;
        var other = Row(otherApplication, first);
        var bridge = new BirFunctionDeclaration { Name = "Bridge", Generated = true, ClrInterfaceSlotBridge = true,
            ClrInterfaceImpls = new[] { sibling, other, selected, beforePhysicalBinding } };
        var derived = new BirInterfaceDefinition { Name = "Derived", Kind = "interface", Methods = new[] { bridge } };
        var entries = new ProjectedCallableEntries([new BirFileDeclaration { Types = new IBirTypeDeclaration[] { pair, derived } }],
            null, false, null, null, null, []);
        entries.RetireSlotForwarder(derived, applied,
            new ReferencedDeclarationSlot("Pair", "Read", 0, [firstParameter], text, true, false), "read-first");
        if (!ReferenceEquals(derived.Methods.Value.Single(), bridge)
            || !bridge.ClrInterfaceImpls.Value.SequenceEqual(new[] { sibling, other }))
            throw new InvalidOperationException("Replacing a MethodImpl lost a different slot with the same closed signature");
    }
}
