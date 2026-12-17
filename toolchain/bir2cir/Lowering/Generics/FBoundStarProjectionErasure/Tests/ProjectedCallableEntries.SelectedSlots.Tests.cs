using DotKt.Bir;
using DotKt.Bir.Lowering;

sealed partial class ProjectedCallableEntries
{
    interface ReferencedPair<A, B>
    {
        string Read(A value);
        string Read(B value);
    }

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
            new ReferencedDeclarationSlot.Local("Pair", first, true), "read-first");
        if (!ReferenceEquals(derived.Methods.Value.Single(), bridge)
            || !bridge.ClrInterfaceImpls.Value.SequenceEqual(new[] { sibling, other }))
            throw new InvalidOperationException("Replacing a MethodImpl lost a different slot with the same closed signature");

        var methods = typeof(ReferencedPair<,>).GetMethods().ToDictionary(
            method => method.GetParameters()[0].ParameterType.GenericParameterPosition);
        var external = new TypeNode.Fqn(typeof(ReferencedPair<,>).FullName, [text, text]) {
            Assembly = typeof(ReferencedPair<,>).Assembly.GetName().Name,
        };
        BirMethodImpl ReferencedRow(int position) => new() {
            Owner = external, Member = "Read", Arity = 0, Params = new TypeNode[] { text }, Ret = text,
            SelectedReferenceMethod = methods[position],
        };
        var referencedFirst = ReferencedRow(0);
        var referencedSecond = ReferencedRow(1);
        bridge.ClrInterfaceImpls = new[] { referencedSecond, referencedFirst };
        derived.Methods = new[] { bridge };
        // The imported declaration shares a source ID with the local one above.
        // The selected MethodDef, not membership in the local index, controls retirement.
        entries.RetireSlotForwarder(derived, external,
            new ReferencedDeclarationSlot(external.Name, "Read", 0, [firstParameter], text, true, false, methods[0]), "read-first");
        if (!ReferenceEquals(derived.Methods.Value.SingleOrDefault(), bridge)
            || !bridge.ClrInterfaceImpls.Value.SequenceEqual(new[] { referencedSecond }))
            throw new InvalidOperationException("Replacing a selected external MethodImpl removed its same-signature sibling");

        // Apply captures only B. Its !0 closes to Pair's !1; the next slot is a method witness, not B.
        var caller = new BirFunctionDeclaration { Name = "Pass", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Params = new[] { new BirParameter { Name = "value", Type = secondParameter } }, Ret = secondParameter };
        var file = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { pair } };
        entries.WithConstraintEvidence([file], pair, caller, caller, [(0, text)], (_, slot, _) => slot);
        var invoke = (BirCallInstance)((BirReturn)caller.Body.Value.Single()).Value.Value;
        var view = (TypeNode.Fqn)invoke.OwnerType.Value;
        if (invoke.Sig.Value.Single() != firstParameter || invoke.CalleeRet.Value != firstParameter
            || SupertypeGraph.SubstOwnerTvs(invoke.CalleeRet.Value, view.Args) != secondParameter)
            throw new InvalidOperationException("Constraint forwarder lost the open Apply signature");
    }
}
