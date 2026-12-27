using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Kotlin Comparable admits both a generic CLR comparison implementation and native CLR enums,
// which only implement non-generic IComparable. A CLR generic constraint cannot express that union.
// Keep the source bound in metadata and pass the selected argument type to shared stdlib dispatch.
static class ComparableRepresentationLowering
{
    const string RuntimeOwner = "kotlin.comparisons.ComparisonsKt";
    const string RuntimeMethod = "clrTypedCompareTo";
    static readonly TypeNode Object = new TypeNode.Fqn("kotlin.Any");
    static readonly TypeNode Result = new TypeNode.Fqn("kotlin.Int");
    static readonly TypeNode Parameter = new TypeNode.Tv("method", 0);
    static readonly TypeNode Boolean = new TypeNode.Fqn("kotlin.Boolean");
    // Physical slot lowering mutates each call's signature in place.
    static TypeNode[] ComparisonSignature => [Object, Parameter, Boolean];
    sealed record ComparisonRoles(TypeNode.Fqn Comparable, TypeNode.Fqn Enum,
        Func<string> ComparableSlot, Func<string> EnumSlot, Func<TypeNode.Fqn, TypeNode.Fqn, bool> SameDefinition)
    {
        internal bool IsComparable(TypeNode owner) => owner is TypeNode.Fqn named && SameDefinition(Comparable, named);
        internal bool IsEnum(TypeNode owner) => owner is TypeNode.Fqn named && SameDefinition(Enum, named);
    }

    internal static BirFileDeclaration[] Apply(IReadOnlyList<BirFileDeclaration> roots, bool referenceBuild,
        ReferenceMetadataIndex references)
    {
        var helpers = new Lazy<SourceHelperBinder>(() => new(roots, references));
        var roles = SourceRoles(references);
        // The upstream nullable comparison operation uses Comparable<Any> as an erased view.
        // Outside this declaration, that same type still selects the closed CLR object slot.
        var nullableParameter = new TypeNode.Nullable(Parameter);
        var erasedComparison = references.OwnsStdlibRuntimeDeclaration(RuntimeOwner)
            ? helpers.Value.SelectLocal(RuntimeOwner, "compareValues", 1, [nullableParameter, nullableParameter], shape =>
                !shape.HasReceiverParameters
                && shape.GenericBounds is [[TypeNode.Fqn { Args: [TypeNode.Star] } bound]]
                && roles.IsComparable(bound) && shape.Result == Result).Identity
            : null;
        if (references.OwnsStdlibRuntimeDeclaration(RuntimeOwner))
            roots = BindStdlibBodies(roots, helpers.Value, roles, references.CompilerRuntimeDeclaration("kotlin.Comparator"));
        if (references.OwnsStdlibRuntimeDeclaration(KotlinComparableSlotSynthesis.Face))
            KotlinComparableSlotSynthesis.OwnPhysicalInterface(roots, KotlinComparisonSlot(references));
        return Apply(roots, referenceBuild, references, roles,
            (member, arity) => references.CompilerRuntimeInstanceSlot(RichEnumComparisonSynthesis.Face, member, arity),
            () => helpers.Value.Select(RuntimeOwner, RuntimeMethod, 1, ComparisonSignature), erasedComparison);
    }

    static ComparisonRoles SourceRoles(ReferenceMetadataIndex references) =>
        new(references.CompilerRuntimeDeclaration("kotlin.Comparable"), references.CompilerRuntimeDeclaration("kotlin.Enum"),
            () => references.CompilerRuntimeInstanceSlot("kotlin.Comparable", "compareTo", 1, ownerArity: 1).Identity,
            () => references.CompilerRuntimeInstanceSlot("kotlin.Enum", "compareTo", 1, ownerArity: 1).Identity,
            references.SameNominalTypeDefinition);

    static ReferenceMetadataIndex.RuntimeInstanceSlot KotlinComparisonSlot(ReferenceMetadataIndex references) =>
        references.CompilerRuntimeInstanceSlot(KotlinComparableSlotSynthesis.Face, "compareKotlinTo", 1, ownerArity: 1);

    internal static void MaterializeKotlinSlots(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex references,
        ValueTypeOracle sourceIsValue)
    {
        var roles = SourceRoles(references);
        // The exact object application does not need a variance guard. In a
        // reified argument position this also includes boxed nullable values.
        bool HasExactArgument(TypeNode argument) => !BirTypeLowering.ComparableApplicationCollapses(
            NullableGenericErasure.EraseArgument(argument, sourceIsValue), references);
        KotlinComparableSlotSynthesis.Apply(roots, roles.IsComparable, roles.ComparableSlot, HasExactArgument,
            () => KotlinComparisonSlot(references));
    }

    static IReadOnlyList<BirFileDeclaration> BindStdlibBodies(IReadOnlyList<BirFileDeclaration> roots,
        SourceHelperBinder helpers, ComparisonRoles roles, TypeNode.Fqn comparator)
    {
        bool HasTypedOrderRole(SourceHelperBinder.LocalShape shape) => !shape.HasReceiverParameters
            && shape.GenericBounds is [[TypeNode.Fqn { Args: [var argument] } bound]]
            && roles.IsComparable(bound) && argument == Parameter
            && shape.Result is TypeNode.Fqn { Args: [var element] } result
            && roles.SameDefinition(comparator, result) && element == Parameter;

        var natural = helpers.SelectLocal(RuntimeOwner, "naturalOrder", 1, [], HasTypedOrderRole).Identity;
        var reverse = helpers.SelectLocal(RuntimeOwner, "reverseOrder", 1, [], HasTypedOrderRole).Identity;
        var factory = helpers.SelectLocal("kotlin.comparisons.TypedOrderKt", "clrTypedOrder", 1, [Boolean], HasTypedOrderRole);
        var objectArgument = helpers.SelectLocal(RuntimeOwner, "clrObjectComparisonArgument", 1, [], shape =>
            !shape.HasReceiverParameters && shape.GenericBounds is [[]] && shape.Result == Boolean).Identity;
        bool NeedsClrBody(BirFunctionDeclaration method) => method.DeclarationId.OrDefault() is { } identity
            && (identity == natural || identity == reverse || identity == objectArgument);

        BirFunctionDeclaration Implement(BirFunctionDeclaration method)
        {
            if (!NeedsClrBody(method)) return method;
            if (method.DeclarationId.Value == objectArgument)
                return method with { Body = new IBirStatement[] { new BirReturn { Value = new BirBinaryOperation {
                    Op = "===", Lhs = new BirClassReference { Type = Parameter }, Rhs = new BirClassReference { Type = Object },
                } } } };
            // Bind in the selected factory's own frame. Ordinary calls and
            // stored comparators need no factory recognition at use sites.
            var mode = new BirConstant { Type = Boolean, Value = new BirLiteral.BooleanLiteral(method.DeclarationId.Value == reverse) };
            var call = factory.Call([Boolean], [mode], method.Ret.Value, [Parameter]) with { Sty = method.Ret };
            return method with { Body = new IBirStatement[] { new BirReturn { Value = call } } };
        }
        return roots.Select(root => root.Methods.OrEmpty().Any(NeedsClrBody)
            ? root with { Methods = root.Methods.Value.Select(Implement).ToArray() }
            : root).ToArray();
    }

    static BirFileDeclaration[] Apply(IReadOnlyList<BirFileDeclaration> roots, bool referenceBuild,
        ReferenceMetadataIndex references, ComparisonRoles roles, Func<string, int, ReferenceMetadataIndex.RuntimeInstanceSlot> selectEnumSlot,
        Func<SourceHelperBinder.Selected> selectDispatch, string erasedComparison)
    {
        SourceHelperBinder.Selected dispatch = null;
        return roots.Select(root =>
        {
            root = RichEnumComparisonSynthesis.Apply(root, selectEnumSlot, references);
            if (!root.FileClass.HasValue) return root;
            var rewritten = (BirFileDeclaration)RewriteTyped(root);
            return referenceBuild ? rewritten : (BirFileDeclaration)EraseBounds(rewritten, roles);
        }).ToArray();

        BirGraphValue RewriteTyped(BirGraphValue node) => Rewrite(node, erased: false);
        BirGraphValue RewriteErased(BirGraphValue node) => Rewrite(node, erased: true);

        BirGraphValue Rewrite(BirGraphValue node, bool erased)
        {
            if (node is BirAttribute or BirOverride) return node;
            if (node is BirFunctionDeclaration declaration)
                erased = erasedComparison != null && declaration.DeclarationId.OrDefault() == erasedComparison;
            node = node.RewriteChildren(erased ? RewriteErased : RewriteTyped);
            if (node is not BirCallInstance call || ComparisonContract(call, roles) is not TypeNode.Fqn comparable
                || call.Args.OrDefault() is not { Length: 1 } args) return node;
            var argument = comparable.Args[0];
            if (argument is TypeNode.Projection projection) argument = projection.Of;
            if (argument is TypeNode.Star) argument = Object;
            // Keep the authored declaration so normal call lowering supplies
            // its physical generic frame, including any additional storage slots.
            dispatch ??= selectDispatch();
            var mode = new BirConstant { Type = Boolean, Value = new BirLiteral.BooleanLiteral(erased) };
            return dispatch.Call(ComparisonSignature, [new BirCast { Type = Object, E = call.Recv }, args[0], mode],
                Result, [argument])
                with { Sty = Result };
        }
    }

    static TypeNode.Fqn ComparisonContract(BirCallInstance call, ComparisonRoles roles)
    {
        if (call.OwnerType.OrDefault() is not TypeNode.Fqn owner || call.Super.HasValue
            || call.DeclarationId.OrDefault() is not { } selected) return null;
        if (roles.IsComparable(owner))
            return owner.Args is { Length: 1 } && selected == roles.ComparableSlot() ? owner : null;
        // An erased generic classifier cannot retain the generic comparison slot on its physical owner.
        // The frontend's override contract identifies the Kotlin operation; close that contract in the
        // selected owner's frame before nullable/storage companions change either frame. Ordinary class
        // overrides and explicit super calls retain their selected implementation.
        if (!call.Overrides.HasValue) return null;
        var overrides = call.Overrides.Value;
        // A concrete enum reference selects the final Enum comparison through its concrete owner.
        // Its explicit override chain, not that owner's eventual CLR shape, identifies the operation.
        if (!roles.IsEnum(owner) && !overrides.Any(edge => roles.IsEnum(edge.Owner.OrDefault())
            && edge.DeclarationId.OrDefault() == roles.EnumSlot()))
            return null;
        if (selected != roles.EnumSlot()) return null;
        var comparableSlot = roles.ComparableSlot();
        return overrides.Where(edge => edge.DeclarationId.OrDefault() == comparableSlot)
            .Select(slot => slot.Owner.OrDefault())
            .OfType<TypeNode.Fqn>()
            .Where(contract => contract.Args is { Length: 1 } && roles.IsComparable(contract))
            .Select(contract => SupertypeGraph.SubstOwnerTvs(contract, owner.Args ?? Array.Empty<TypeNode>()))
            .OfType<TypeNode.Fqn>()
            .DistinctBy(SupertypeGraph.TypeKey)
            .SingleOrDefault();
    }

    static BirGraphValue EraseBounds(BirGraphValue node, ComparisonRoles roles) => SourceConstraintErasure.Apply(node, constraints => {
        var retained = constraints.Where(bound => !roles.IsComparable(bound)).ToArray();
        return (retained, retained.Length != constraints.Length);
    }, includeEmptyBounds: false);

    // Authored sparse self-test inputs cross the same typed consumer boundary.
    static ReferenceMetadataIndex.RuntimeInstanceSlot FixtureComparisonSlot(string member = "compareEnumTo", int arity = 1) =>
        new(new TypeNode.Fqn(RichEnumComparisonSynthesis.Face), "fixture-enum-" + member, member, false);
    static readonly Lazy<ReferenceMetadataIndex> FixtureReferences =
        new(() => ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location }));
    static readonly ComparisonRoles FixtureRoles = new(new("kotlin.Comparable"), new("kotlin.Enum"),
        () => "fixture-comparable-compare", () => "fixture-enum-compare",
        (left, right) => FixtureReferences.Value.SameNominalTypeDefinition(left, right));
    static readonly SourceHelperBinder.Selected FixtureDispatch = new(new TypeNode.Fqn(RuntimeOwner) { KotlinAssembly = "FixtureStdlib" },
        RuntimeMethod, "fixture-typed-comparison", Result);
    internal static BirFileDeclaration[] ApplySelfTest(IReadOnlyList<BirFileDeclaration> roots, bool referenceBuild) =>
        Apply(roots, referenceBuild, FixtureReferences.Value, FixtureRoles, FixtureComparisonSlot, () => FixtureDispatch, null);

    static BirFileDeclaration[] ApplyFixtures(IEnumerable<JsonNode> roots, bool referenceBuild)
    {
        var inputs = roots.Select(root => BirGraphJson.ReadFile(Encoding.UTF8.GetBytes(root.ToJsonString(BirJson.Writer)))).ToArray();
        var before = inputs.Select(input => input.ToDom()).ToArray();
        var outputs = ApplySelfTest(inputs, referenceBuild);
        for (var index = 0; index < inputs.Length; index++)
            if (!JsonNode.DeepEquals(before[index], inputs[index].ToDom()))
                throw new InvalidOperationException("Comparison rewrote its caller-owned typed input graph");
        return outputs;
    }

    internal static void SelfTest()
    {
        var formalOwners = typeof(BirGraphValue).Assembly.GetTypes().Where(type => type.IsSubclassOf(typeof(BirGraphValue))
            && !type.IsSubclassOf(typeof(BirGraphNode))
            && !typeof(IBirExecutablePayload).IsAssignableFrom(type)
            && type.GetProperty("TypeParams")?.PropertyType == typeof(OptionalField<BirTypeParameter[]>))
            .Select(type => type.Name).ToHashSet(StringComparer.Ordinal);
        if (!formalOwners.SetEquals(new[] { nameof(BirFunctionDeclaration), nameof(BirClassDefinition), nameof(BirInterfaceDefinition),
            nameof(BirEnumDefinition), nameof(BirClosureDefinition), nameof(BirRefTypeDeclaration), nameof(BirInheritedClassMethod),
            nameof(BirInheritedImplementation), nameof(BirMethodImpl) }))
            throw new InvalidOperationException("Audit comparable bound erasure for the current declaration families");
        SourceTypeFacts.SelfTest();
        var comparable = new TypeNode.Fqn("kotlin.Comparable", new TypeNode[] { new TypeNode.Tv("method", 0) });
        var foreignComparable = comparable with { KotlinAssembly = "OtherAssembly" };
        var sibling = new TypeNode.Fqn("Sibling");
        var parameters = new[] {
            new BirTypeParameter { Name = "T", Constraints = new TypeNode[] { comparable, sibling, foreignComparable } },
            new BirTypeParameter { Name = "U", Constraints = new TypeNode[] { sibling } },
        };
        foreach (var (declaration, carrier) in new (BirGraphValue, string)[] {
            (new BirFunctionDeclaration { TypeParams = parameters }, "methodTypeParameterBoundsPre"),
            (new BirClassDefinition { Kind = "class", TypeParams = parameters }, "kotlinSupertypesPre"),
            (new BirInterfaceDefinition { Kind = "interface", TypeParams = parameters }, "kotlinSupertypesPre"),
            (new BirEnumDefinition { Kind = "enum", TypeParams = parameters }, "kotlinSupertypesPre"),
            (new BirClosureDefinition { TypeParams = parameters }, "methodTypeParameterBoundsPre"),
            (new BirRefTypeDeclaration { TypeParams = parameters }, "methodTypeParameterBoundsPre"),
            (new BirInheritedClassMethod { TypeParams = parameters }, "methodTypeParameterBoundsPre"),
            (new BirInheritedImplementation { Kind = "method", TypeParams = parameters }, "methodTypeParameterBoundsPre"),
            (new BirMethodImpl { TypeParams = parameters }, "methodTypeParameterBoundsPre"),
        })
        {
            var before = declaration.ToDom();
            var erased = EraseBounds(declaration, FixtureRoles).ToDom();
            var bounds = JsonNode.Parse(erased[carrier].GetValue<string>())["bounds"];
            var wrong = carrier == "kotlinSupertypesPre" ? "methodTypeParameterBoundsPre" : "kotlinSupertypesPre";
            var retained = erased["typeParams"][0]["constraints"].AsArray();
            if (erased.ContainsKey(wrong) || retained.Count != 2 || !JsonNode.DeepEquals(retained[1], TypeJson.Write(foreignComparable))
                || !JsonNode.DeepEquals(bounds["0"], before["typeParams"][0]["constraints"])
                || !JsonNode.DeepEquals(bounds["1"], before["typeParams"][1]["constraints"])
                || !JsonNode.DeepEquals(before, declaration.ToDom()))
                throw new InvalidOperationException("Source bound carrier/ownership changed for " + declaration.GetType().Name);
        }
        var first = JsonNode.Parse("""
        {"fileClass":"Comparisons","methods":[{"name":"first","static":true,
         "typeParams":[{"name":"T","constraints":[{"t":"fqn","name":"kotlin.Comparable",
          "args":[{"t":"tv","scope":"method","i":0}]}]},
          {"name":"U","constraints":[{"t":"fqn","name":"Box","args":[
           {"t":"nullable","of":{"t":"fqn","name":"kotlin.Int"}}]}]}],
         "params":[],"ret":{"t":"fqn","name":"kotlin.Int"},"body":[{"k":"return","value":{
          "k":"callInstance","method":"compareTo","target":{"kind":"kotlin","ownerType":{"t":"fqn","name":"kotlin.Comparable",
           "args":[{"t":"tv","scope":"method","i":0}]},"declarationId":"fixture-comparable-compare"},
          "recv":{"k":"callStatic","target":{"kind":"kotlin","owner":null,"declarationId":"ReadLeft"},"method":"ReadLeft"},
          "args":[{"k":"callStatic","target":{"kind":"kotlin","owner":null,"declarationId":"ReadRight"},"method":"ReadRight"}]}}]}]}
        """).AsObject();
        var second = first.DeepClone().AsObject();
        var textArgument = new TypeNode.Fqn("kotlin.String");
        second["fileClass"] = "OtherComparisons";
        second["methods"][0]["name"] = "second";
        second["methods"][0]["body"][0]["value"]["target"]["ownerType"]["args"][0] =
            TypeJson.Write(new TypeNode.Projection("in", textArgument));
        var sourceBounds = first["methods"][0]["typeParams"][0]["constraints"].DeepClone();
        var otherBounds = first["methods"][0]["typeParams"][1]["constraints"].DeepClone();
        first["methods"].AsArray().Add(new JsonObject { ["name"] = "authored", ["explicitClrName"] = "$comparableDispatch$0",
            ["params"] = new JsonArray(), ["ret"] = TypeJson.Fqn("kotlin.Unit"), ["body"] = new JsonArray() });
        var rewrittenFixtures = ApplyFixtures(new JsonNode[] { first, second }, referenceBuild: false);
        if (rewrittenFixtures[0].Methods.Value is not [_, { ExplicitClrName.Value: "$comparableDispatch$0" }]
            || rewrittenFixtures[1].Methods.Value.Length != 1)
            throw new InvalidOperationException("Comparable dispatch changed authored declarations or generated a local helper");
        TypeNode[] previousSignature = null;
        foreach (var (root, expectedArgument) in rewrittenFixtures.Zip(new TypeNode[] { Parameter, textArgument }))
        {
            var declaration = root.Methods.Value[0];
            if (declaration.Body.Value.Single() is not BirReturn { Value.Value: BirCallStatic call }
                || call.TypeArgs.OrEmpty().Single() != expectedArgument
                || call.DeclarationId.OrDefault() != FixtureDispatch.Identity || call.Owner.OrDefault() != FixtureDispatch.Owner
                || call.Method.OrDefault() != FixtureDispatch.Method || call.Ret.OrDefault() != Result
                || !call.Sig.OrEmpty().SequenceEqual(ComparisonSignature)
                || call.Args.Value is not [BirCast { E.Value: BirCallStatic { Method.Value: "ReadLeft" } },
                    BirCallStatic { Method.Value: "ReadRight" },
                    BirConstant { Type.Value: TypeNode.Fqn { Name: "kotlin.Boolean" },
                        Value.Value: BirLiteral.BooleanLiteral { Value: false } }])
                throw new InvalidOperationException("Comparable dispatch lost its runtime contract, selected argument, or evaluation order");

            if (ReferenceEquals(previousSignature, call.Sig.Value))
                throw new InvalidOperationException("Comparable calls share a mutable signature");
            previousSignature = call.Sig.Value;
            var method = declaration.ToDom();
            var bounds = JsonNode.Parse(Text(method[NullableGenericErasure.MethodTypeParameterBoundsPre]));
            if (method["typeParams"][0]["constraints"].AsArray().Count != 0
                || !JsonNode.DeepEquals(bounds["bounds"]["0"], sourceBounds)
                || !JsonNode.DeepEquals(bounds["bounds"]["1"], otherBounds))
                throw new InvalidOperationException("Comparable dispatch lost source bound metadata");
        }
        var inherited = new BirCallInstance {
            Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("kotlin.Enum", new[] { new TypeNode.Tv("method", 1) }), FixtureRoles.EnumSlot(), overrides: new[] { new BirOverride {
                Owner = new TypeNode.Fqn("kotlin.Comparable", new[] { new TypeNode.Tv("type", 0) }),
                Member = "compareTo", Kind = "method", DeclarationId = FixtureRoles.ComparableSlot(),
            } }),
        };
        if (ComparisonContract(inherited, FixtureRoles) is not TypeNode.Fqn { Args.Length: 1 } inheritedOwner
            || inheritedOwner.Args[0] is not TypeNode.Tv { Scope: "method", I: 1 })
            throw new InvalidOperationException("Inherited comparison contract lost the selected owner's frame");
        inherited = inherited with { Target = inherited.Target.WithOwnerType(new TypeNode.Fqn("AuthoredComparison")) };
        if (ComparisonContract(inherited, FixtureRoles) != null)
            throw new InvalidOperationException("Ordinary class comparison lost its selected implementation");
        var enumReference = new BirCallInstance {
            Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("ConcreteEnum"), FixtureRoles.EnumSlot(), overrides: new[] { new BirOverride { Owner = new TypeNode.Fqn("kotlin.Enum", new TypeNode[] { new TypeNode.Fqn("ConcreteEnum") }),
                Member = "compareTo", Kind = "method", DeclarationId = FixtureRoles.EnumSlot() },
                new BirOverride { Owner = new TypeNode.Fqn("kotlin.Comparable", new TypeNode[] { new TypeNode.Fqn("ConcreteEnum") }),
                    Member = "compareTo", Kind = "method", DeclarationId = FixtureRoles.ComparableSlot() } }),
        };
        if (ComparisonContract(enumReference, FixtureRoles) is not TypeNode.Fqn { Args.Length: 1 } enumContract
            || TypeJson.OwnerName(TypeJson.Write(enumContract.Args[0])) != "ConcreteEnum")
            throw new InvalidOperationException("Concrete enum reference lost its selected comparison contract");
        enumReference = enumReference with { Super = true };
        if (ComparisonContract(enumReference, FixtureRoles) != null)
            throw new InvalidOperationException("Explicit super comparison lost its selected implementation");
        if (ComparisonContract(enumReference with { Super = false }, FixtureRoles) != null
            || ComparisonContract(enumReference with { Super = OptionalField<bool>.Null }, FixtureRoles) == null)
            throw new InvalidOperationException("Comparison contract changed explicit super presence");
        var direct = new BirCallInstance { Target = BirInstanceTarget.Kotlin(comparable, FixtureRoles.ComparableSlot()), Method = "compareTo" };
        if (ComparisonContract(direct, FixtureRoles) != comparable
            || ComparisonContract(direct with { Target = direct.Target.WithDeclarationId("wrong-slot") }, FixtureRoles) != null
            || ComparisonContract(direct with { Target = direct.Target.WithOwnerType(foreignComparable) }, FixtureRoles) != null)
            throw new InvalidOperationException("Comparison classification ignored the selected declaration or its owning TypeDef");
        var enumRoot = JsonNode.Parse("""
        {"fileClass":"EnumComparisons","types":[{"name":"RichOrder","kind":"class","interfaces":[],
          "fields":[{"name":"selectedOrdinalField","declarationId":"enum:ordinal","type":{"t":"fqn","name":"kotlin.Int"}},
                    {"name":"selectedNameField","declarationId":"enum:name","type":{"t":"fqn","name":"kotlin.String"}}],
          "methods":[],"ctors":[{"params":[],"baseArgs":null,"thisArgs":null,"delegationDeclarationId":"replace-base-target","body":[]},
          {"params":[],"baseArgs":null,"thisArgs":[],"delegationSig":[],"delegationDeclarationId":"retain-this-target","body":[]}],
          "richEnum":{"ordinal":"enum:ordinal","name":"enum:name"}}],"methods":[]}
        """).AsObject();
        var typedEnum = BirGraphJson.ReadFile(Encoding.UTF8.GetBytes(enumRoot.ToJsonString(BirJson.Writer)));
        var localSlot = FixtureComparisonSlot();
        var selectedMethod = typeof(IComparable).GetMethod(nameof(IComparable.CompareTo))
            ?? throw new InvalidOperationException("Comparison fixture has no referenced method");
        var referenceSlot = localSlot with { Owner = localSlot.Owner with { KotlinAssembly = "FixtureRuntime" },
            Reference = selectedMethod };
        foreach (var slot in new[] { localSlot, referenceSlot })
        {
            var expanded = RichEnumComparisonSynthesis.Apply(typedEnum,
                (member, arity) => member == "compareEnumTo" ? slot : FixtureComparisonSlot(member, arity), references: null);
            var target = expanded.Types.Value.Single().Methods.Value[0].ClrInterfaceImpls.Value.Single();
            if (target.Owner.Value != slot.Owner || !ReferenceEquals(target.SelectedReferenceMethod, slot.Reference)
                || target.LocalOverrideTarget != (slot.Reference == null ? slot.Identity : null))
                throw new InvalidOperationException("Rich enum MethodImpl lost its selected declaration");
        }
        enumRoot = ApplyFixtures(new JsonNode[] { enumRoot }, referenceBuild: false)[0].ToDom();
        var enumBridge = enumRoot["types"][0]["methods"][0];
        if (BirTypeLowering.PhysicalHead("kotlin.Enum", "System.Object", new[] { Parameter })
                is not TypeNode.Fqn { Name: "System.Object", Args: null }
            || !BirTypeLowering.AliasHeadRequiresSourceIdentity("kotlin.Enum", "System.Object")
            || BirTypeLowering.ProjectedAliasHasReifiedGenericHead("kotlin.Enum", "System.Object",
                new TypeNode[] { new TypeNode.Star() }, new BirTypeLowering.PhysicalTypeContext(null))
            || Text(enumBridge["body"][0]["value"]["lhs"]["name"]) != "selectedOrdinalField"
            || Text(enumRoot["types"][0]["methods"][1]["body"][0]["value"]["name"]) != "selectedNameField"
            || Text(enumRoot["types"][0]["methods"][2]["body"][0]["value"]["name"]) != "selectedOrdinalField"
            || TypeJson.OwnerName(enumRoot["types"][0]["base"]) != "DotKt.Runtime.CompilerServices.KotlinEnumComparable"
            || enumRoot["types"][0]["ctors"][0]["baseArgs"] is not JsonArray { Count: 0 }
            || enumRoot["types"][0]["ctors"][0]["delegationSig"] is not JsonArray { Count: 0 }
            || enumRoot["types"][0]["ctors"][0].AsObject().ContainsKey("delegationDeclarationId")
            || enumRoot["types"][0]["ctors"][1]["baseArgs"] != null
            || enumRoot["types"][0]["ctors"][1]["thisArgs"] is not JsonArray { Count: 0 }
            || Text(enumRoot["types"][0]["ctors"][1]["delegationDeclarationId"]) != "retain-this-target"
            || !KotlinPropertyAccessors.IsPhysicalSlotBridge(enumBridge.AsObject())
            || Text(enumBridge["clrInterfaceImpls"][0]["member"]) != "compareEnumTo")
            throw new InvalidOperationException("Enum comparison lost the shared value view or the producer's ordinal map");
        Console.WriteLine("[comparable representation] self-test OK (shared runtime contract, evaluation, source bounds, inherited owner frame)");
    }

    static string Text(JsonNode node) => (node as JsonValue)?.TryGetValue<string>(out var value) == true ? value : null;
}
