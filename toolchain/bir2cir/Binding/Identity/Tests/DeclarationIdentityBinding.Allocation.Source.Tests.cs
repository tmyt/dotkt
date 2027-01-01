using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DeclarationIdentityBinding
{
    internal static void LocalAllocationSourceSelfTest()
    {
        static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Owning declaration allocation: " + message); }
        static TypeNode.Fqn Named(string name) => new(name);
        BirFunctionDeclaration Method(string id, string name = "read", TypeNode parameter = null) => new() {
            Name = name, DeclarationSourceName = name, DeclarationId = id, Ret = Named("void"),
            Params = parameter == null ? Array.Empty<BirParameter>() : new[] { new BirParameter { Type = parameter } },
        };
        void Refused(Action action, string expected)
        {
            try { action(); }
            catch (InvalidOperationException error) when (error.Message.Contains(expected, StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException("Expected declaration allocation refusal: " + expected);
        }
        var authored = Method("authored") with { ExplicitClrName = "selected" };
        var physical = Method(PhysicalOnlyId("authored", "wrapper"));
        var existential = Method("authored" + ExistentialSlotMarker + "slot");
        var root = new BirFileDeclaration { FileClass = "pkg.Facade", Methods = new[] { authored },
            Types = new IBirTypeDeclaration[] { new BirClassDefinition { Name = "Physical", Generated = true,
                Methods = new[] { physical, existential with { Name = "separate" } } } } };
        var names = AllocatePhysicalNames(new[] { root }, out var ids);
        Require(names["authored"] == "selected" && names[physical.DeclarationId.Value] == "selected"
            && names[existential.DeclarationId.Value] == "separate"
            && ids.SetEquals(new[] { physical.DeclarationId.Value, existential.DeclarationId.Value }),
            "explicit source-name propagation or separate generated naming domain changed");
        var virtualMethod = Method("virtual", "echo") with { Virtual = true };
        var owner = new BirClassDefinition { Name = "VirtualOwner", Kind = "class", Methods = new[] { virtualMethod } };
        var family = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { owner } };
        Require(AllocatePhysicalNames(new[] { family }, out _)["virtual"] == "echo", "open physical family was renamed");
        virtualMethod.ExplicitClrName = "renamed";
        var defaultInterface = Method("default", "echo") with { Virtual = true, ExplicitClrName = "fromDefault" };
        var abstractInterface = Method("interface", "echo") with { Virtual = true, Abstract = true, ExplicitClrName = "fromInterface" };
        var implementation = Method("implementation", "echo") with { Virtual = true,
            SignatureOverrideDeclarations = new[] { "interface", "default" } };
        var derived = Method("derived", "echo") with { Virtual = true, Override = true,
            SignatureOverrideDeclarations = new[] { "interface", "virtual", "default" } };
        family.Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Name = "DerivedOwner", Kind = "class", Methods = new[] { derived } },
            new BirClassDefinition { Name = "ImplOwner", Kind = "class", Methods = new[] { implementation } },
            new BirInterfaceDefinition { Name = "DefaultSlot", Kind = "interface", Methods = new[] { defaultInterface } },
            owner,
            new BirInterfaceDefinition { Name = "AbstractSlot", Kind = "interface", Methods = new[] { abstractInterface } },
        };
        var slotFamily = AllocatePhysicalNames(new[] { family }, out _);
        Require(slotFamily["virtual"] == "renamed" && slotFamily["derived"] == "renamed",
            "the selected open class slot did not supply the override's name");
        Require(slotFamily["interface"] == "fromInterface" && slotFamily["default"] == "fromDefault"
            && slotFamily["implementation"] == "echo", "distinct interface names chose an arbitrary body spelling");
        implementation.ExplicitClrName = "fromInterface";
        Refused(() => AllocatePhysicalNames(new[] { family }, out _), "only the declaration introducing the slot");

        var first = Method("first", parameter: Named("System.String"));
        var second = Method("second", parameter: Named("System.Int32"));
        var sameShape = new BirFileDeclaration { FileClass = "pkg.First", Methods = new[] { first, second } };
        AllocatePhysicalNames(new[] { sameShape }, out var sameFamily);
        Require(sameFamily.SetEquals(new[] { "first", "second" }), "same-source scalar-shape carrier family disappeared");
        var cross = new BirFileDeclaration { FileClass = "pkg.Second", Methods = new[] { Method("other", parameter: Named("System.String")) } };
        AllocatePhysicalNames(new[] { new BirFileDeclaration { FileClass = "pkg.First", Methods = new[] { first } }, cross }, out var packageIds);
        Require(packageIds.SetEquals(new[] { "first", "other" }), "merged package/facade collision lost semantic carriers");
        var collisions = new BirFileDeclaration { FileClass = "Collision", Methods = new[] { Method("left"), Method("right") } };
        var forward = AllocatePhysicalNames(new[] { collisions }, out _);
        Array.Reverse(collisions.Methods.Value);
        var reverse = AllocatePhysicalNames(new[] { collisions }, out _);
        Require(forward["left"] != forward["right"] && forward.All(p => reverse[p.Key] == p.Value),
            "equal signatures must remain distinct independently of declaration order");
        collisions.Methods.Value.Single(m => m.DeclarationId.Value == "left").Vis = "private";
        var published = AllocatePhysicalNames(new[] { collisions }, out _);
        Require(published["right"] == "read" && published["left"] != "read",
            "a private sibling displaced the public name when signatures were indistinguishable");
        // The kotlin.Any override owns its System.Object slot spelling; an interface member of the same CLR
        // signature is the one displaced, whatever order the identities sort in.
        static BirFunctionDeclaration Returning(BirFunctionDeclaration method, string type) => method with { Ret = new TypeNode.Fqn(type) };
        var interfaceHomonym = Returning(Method("aa-interface-hash", "GetHashCode"), "kotlin.Int") with { Virtual = true, Override = true,
            Overrides = new[] { new BirOverride { Owner = Named("HashLike"), Member = "GetHashCode", Kind = "method", Arity = 0 } } };
        var objectSlot = Returning(Method("zz-object-hash", "GetHashCode"), "kotlin.Int") with { Virtual = true, Override = true, ObjectOverride = true,
            Overrides = new[] { new BirOverride { Owner = Named("kotlin.Any"), Member = "hashCode", Kind = "method", Arity = 0 } } };
        var slotOwner = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { new BirClassDefinition {
            Name = "SlotOwner", Kind = "class", Methods = new[] { interfaceHomonym, objectSlot } } } };
        var slotNames = AllocatePhysicalNames(new[] { slotOwner }, out _);
        Require(slotNames["zz-object-hash"] == "GetHashCode" && slotNames["aa-interface-hash"] != "GetHashCode",
            "an ordinary homonym displaced the System.Object override from its slot");
        // A non-colliding spelling does not create a reserved name.
        var plain = Returning(Method("plain-to-string", "ToString"), "kotlin.String");
        var declared = Returning(Method("declared-to-string", "ToString"), "kotlin.String") with { Abstract = true, Virtual = true };
        var plainNames = AllocatePhysicalNames(new[] { new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Name = "PlainOwner", Kind = "class", Methods = new[] { plain } },
            new BirInterfaceDefinition { Name = "TextLike", Kind = "interface", Methods = new[] { declared } } } } }, out _);
        Require(plainNames["plain-to-string"] == "ToString" && plainNames["declared-to-string"] == "ToString",
            "an ordinary declaration was renamed without a physical collision");

        var generated = Method("generated") with { Generated = true };
        AllocatePhysicalNames(new[] { new BirFileDeclaration { FileClass = "Generated", Methods = new[] { generated, generated with { } } } }, out _);
        Refused(() => AllocatePhysicalNames(new[] { new BirFileDeclaration { Methods = new[] {
            Method("duplicate", "one"), Method("duplicate", "two") } } }, out _), "multiple physical names");
        foreach (var invalid in new[] { "", ".ctor", ".cctor", "bad\0name", "bad\uD800" })
            Refused(() => AllocatePhysicalNames(new[] { new BirFileDeclaration { Methods = new[] {
                Method("explicit") with { ExplicitClrName = invalid } } } }, out _), "malformed @ClrName");
        var flexibleHelper = Method("a helper", "shared") with { Generated = true, GeneratedNameCanMove = true };
        foreach (var explicitName in new[] { default(OptionalField<string>), OptionalField<string>.Of("shared") })
        {
            var authoredCollision = Method("z authored", "shared") with { ExplicitClrName = explicitName };
            var allocated = AllocatePhysicalNames(new[] { new BirFileDeclaration { Methods = new[] { flexibleHelper, authoredCollision } } }, out _);
            Require(allocated["z authored"] == "shared" && allocated["a helper"] != "shared",
                "independently named generated helper displaced an authored declaration");
        }

        LocalUseSourceSelfTest();
        Console.WriteLine("[owning declaration allocation] self-test OK (names, families, facades, exact local uses and identity consumption)");
    }

    static void LocalUseSourceSelfTest()
    {
        static TypeNode.Fqn Named(string name) => new(name);
        static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Owning selected local use: " + message); }
        var id = "selected";
        var selected = new BirFunctionDeclaration { DeclarationId = id, Name = "source", Ret = new TypeNode.Fqn("Box",
            new TypeNode[] { new TypeNode.Tv("method", 1) }), TypeParams = new[] {
                new BirTypeParameter { Name = "T" }, new BirTypeParameter { Name = "S" } },
            Params = new[] { new BirParameter { Type = Named("System.Object") },
                new BirParameter { Type = new TypeNode.Tv("method", 0) },
                new BirParameter { Type = new TypeNode.Mod(false, Named("Marker"), new TypeNode.Tv("method", 1)) } } };
        TypeNode[] Signature() => new TypeNode[] { Named("semantic.Receiver"), Named("System.String"), Named("System.Int32") };
        var inputs = new[] { new BirParameter { Name = "receiver", Type = Named("System.Object") },
            new BirParameter { Name = "argument", Type = Named("System.Object") },
            new BirParameter { Name = "second", Type = Named("System.String") }, new BirParameter { Name = "third", Type = Named("System.Int32") } };
        var receiver = new BirLocal { Binding = inputs[0].Binding };
        var argument = new BirLocal { Binding = inputs[1].Binding };
        var arguments = new IBirExpression[] { argument, new BirLocal { Binding = inputs[2].Binding }, new BirLocal { Binding = inputs[3].Binding } };
        var stat = new BirCallStatic {
            Target = BirStaticTarget.Kotlin(id), Sig = Signature(), Prop = "get", Args = arguments };
        var instance = new BirCallInstance { Target = BirInstanceTarget.Kotlin(default, id), Sig = Signature(), Prop = "get", Recv = receiver };
        var constrained = new BirConstrainedCall { Target = BirConstrainedTarget.Kotlin(default, id), Sig = Signature(), Prop = "get" };
        var prelinked = new BirConstrainedCall {
            Target = BirConstrainedTarget.Transfer(Named("Owner"), "ordinary", default, default,
                RuntimeMethodDefinitions.IdentityOf(selected)),
            Sig = Signature(), Prop = "get",
        };
        var unbound = new BirNewDelegate { DeclarationId = id, Sig = Signature() };
        var bound = new BirNewBoundDelegate { DeclarationId = id, Sig = Signature() };
        var attributeValue = new BirAttributeLiteral { Type = Named("System.String"), Value = new BirLiteral.TextLiteral("source") };
        var accessor = new BirFunctionDeclaration { Name = "unsafe", UnsafeTargetDeclarationId = id,
            Attrs = new[] { new BirAttribute { Attr = Named("System.Runtime.CompilerServices.UnsafeAccessorAttribute"),
                NamedArgs = new[] { new BirAttributeNamedArgument { Name = "Name",
                    Value = OptionalField<IBirAttributeValue>.Of(attributeValue) } } } } };
        var consumed = new BirFunctionDeclaration { Name = "physical", DeclarationSourceName = "logical",
            DeclarationId = PhysicalOnlyId("original", "bridge"), Ret = Named("void"),
            TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            NullableRepresentationFrame = new NullableRepresentationFrame(1, Array.Empty<int>()),
            MethodTypeParameterBoundsPre = new SourceBoundsSnapshot(new Dictionary<int, TypeNode[]> { [0] = Array.Empty<TypeNode>() }),
            Params = Array.Empty<BirParameter>() };
        var slot = consumed with { DeclarationId = "original" + ExistentialSlotMarker + "slot", Name = "slot" };
        var cold = consumed with { DeclarationId = "original|cold", Name = "cold" };
        var alias = consumed with { DeclarationId = "original" + AliasHelperHoist.IdentitySuffix, Name = "alias" };
        var absent = consumed with { DeclarationId = "ordinary", Name = "ordinary", NullableRepresentationFrame = default,
            MethodTypeParameterBoundsPre = default, DeclarationSemanticSignature = OptionalField<SourceDeclarationSignature>.Null };
        var semantic = consumed with { DeclarationId = "semantic", Name = "semantic", NullableRepresentationFrame = default };
        var semanticFacts = new SourceDeclarationSignatures();
        semanticFacts.Capture(new[] { new BirFileDeclaration { Methods = new[] { semantic } } });
        var owner = new BirClassDefinition { Name = "Owner", Methods = new[] { consumed, slot, cold, alias, absent, semantic } };
        var expressions = new IBirExpression[] { stat, instance, constrained, prelinked, unbound, bound };
        var caller = new BirFunctionDeclaration { Name = "caller", Params = inputs, Body = expressions.Select(expression =>
            (IBirStatement)new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(expression) }).ToArray() };
        var root = new BirFileDeclaration { Methods = new[] { selected, accessor, caller }, Types = new IBirTypeDeclaration[] { owner } };
        var names = new Dictionary<string, string> { [id] = "physicalSelected" };
        foreach (var method in owner.Methods.Value) names.Add(method.DeclarationId.Value, method.Name.Value);
        var notices = new List<BirFunctionDeclaration>();
        ApplyLocal(new[] { root }, names, new HashSet<string> { "semantic" }, semanticFacts,
            new Dictionary<string, int[]> { [id] = new[] { 0 } }, (file, actualOwner, method, beforeId) => {
                Require(ReferenceEquals(file, root) && ReferenceEquals(actualOwner, owner)
                    && owner.Methods.Value.Contains(method, ReferenceEqualityComparer.Instance)
                    && method.DeclarationId.Value == beforeId && ReferenceEquals(method, consumed),
                    "ID consumption was not reported on the exact attached occurrence before clearing");
                notices.Add(method);
            });
        Require(notices.Count == 1 && !consumed.DeclarationId.IsPresent && !consumed.DeclarationSourceName.IsPresent
            && !consumed.NullableRepresentationFrame.IsPresent && !consumed.MethodTypeParameterBoundsPre.IsPresent
            && slot.DeclarationId.HasValue && !slot.NullableRepresentationFrame.IsPresent && cold.DeclarationId.HasValue
            && alias.DeclarationId.HasValue && !absent.DeclarationSemanticSignature.IsPresent
            && semantic.DeclarationSemanticSignature.HasValue,
            "physical-only/existential/cold/alias/source metadata branches changed");
        Require(ReferenceEquals(stat.Args.Value, arguments) && ReferenceEquals(arguments[0], argument)
            && ReferenceEquals(instance.Recv.Value, receiver) && !stat.Prop.IsPresent && !instance.Prop.IsPresent
            && !constrained.Prop.IsPresent && attributeValue.Value.Value is BirLiteral.TextLiteral { Value: "physicalSelected" }
            && !accessor.UnsafeTargetDeclarationId.IsPresent,
            "local binding copied an operand or lost property/unsafe selected identity");
        foreach (var expression in expressions)
            Require(!((BirGraphValue)expression).DeclarationIdentityFact.IsPresent, "a selected local use retained its ID");
        var definition = selected.LocalMethodDefinition;
        Require(definition != null && new BirGraphValue[] { stat, instance, constrained, prelinked, unbound, bound }
            .All(use => ReferenceEquals(use.LocalMethodDefinition, definition) && ReferenceEquals(use.DeepClone().LocalMethodDefinition, definition)),
            "the source ID was consumed without transferring the selected MethodDef");
        Require(prelinked.Method.Value == "physicalSelected" && prelinked.CalleeRet.Value == selected.Ret.Value
            && prelinked.CalleeParams.Value.Length == 3 && !prelinked.Prop.IsPresent,
            "a prelinked constrained call stamped the source provenance instead of its selected declaration");
        var projected = RuntimeMethodDefinitions.CloneForNewDefinitions(selected, out var copies);
        Require(!ReferenceEquals(RuntimeMethodDefinitions.IdentityOf(projected), definition),
            "an additional physical MethodDef was born with the original declaration's identity");
        var relocatedConstrained = (BirConstrainedCall)prelinked.DeepClone();
        var relocatedIface = RuntimeMethodDefinitions.RelocateExecutableOwner(relocatedConstrained,
            "iface", prelinked.Iface.Value, Named("ProjectedOwner"), copies);
        relocatedConstrained.Target = relocatedConstrained.Target.WithIface(relocatedIface);
        Require(ReferenceEquals(relocatedConstrained.LocalMethodDefinition, projected.LocalMethodDefinition)
            && ReferenceEquals(prelinked.LocalMethodDefinition, definition)
            && relocatedConstrained.Iface.Value == Named("ProjectedOwner"),
            "a constrained use did not relocate with the selected local definition");
        var relocatedCall = (BirCallInstance)instance.DeepClone();
        relocatedCall.Target = relocatedCall.Target.WithOwnerType(RuntimeMethodDefinitions.RelocateExecutableOwner(relocatedCall, "ownerType",
            Named("Owner"), Named("ProjectedOwner"), copies));
        Require(ReferenceEquals(relocatedCall.LocalMethodDefinition, projected.LocalMethodDefinition)
            && ReferenceEquals(instance.LocalMethodDefinition, definition)
            && relocatedCall.OwnerType.Value == Named("ProjectedOwner"),
            "projecting the owner must transport the selected MethodDef to its copy, without changing the original use");
        foreach (var (name, result, signature, parameters) in new[] {
            (stat.Method, stat.CalleeRet, stat.Sig, stat.CalleeParams),
            (instance.Method, instance.CalleeRet, instance.Sig, instance.CalleeParams),
            (constrained.Method, constrained.CalleeRet, constrained.Sig, constrained.CalleeParams),
            (unbound.Method, unbound.CalleeRet, unbound.Sig, unbound.CalleeParams),
            (bound.Method, bound.CalleeRet, bound.Sig, bound.CalleeParams) })
            Require(name.Value == "physicalSelected" && result.Value == selected.Ret.Value
                && signature.Value[0] == Named("System.Object") && signature.Value[1] == Named("System.String")
                && signature.Value[2] == Named("System.Int32") && parameters.Value[2] is TypeNode.Mod,
                "selected declaration return/discriminator or partial physical signature rewrite changed");

        var unresolved = new BirCallStatic { Target = BirStaticTarget.Kotlin("missing") };
        try
        {
            ApplyLocal(new[] { new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration {
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = unresolved } } } } } },
                new Dictionary<string, string>(), new HashSet<string>(), semanticFacts, new Dictionary<string, int[]>(),
                (_, _, _, _) => { });
            throw new Exception("An unresolved current ID was silently accepted");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("unresolved frontend declaration identity", StringComparison.Ordinal)) { }
    }
}
