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
// Keep the source bound in metadata and author an ordinary, verifier-clean dispatch helper.
static class ComparableRepresentationLowering
{
    static readonly TypeNode Object = new TypeNode.Fqn("kotlin.Any");
    static readonly TypeNode Result = new TypeNode.Fqn("kotlin.Int");
    static readonly TypeNode.Fqn NativeObject = new("System.Object");
    static readonly TypeNode.Fqn NativeResult = new("System.Int32");
    static readonly TypeNode.Fn NativeEnumComparison = new(false, Result, [Object, Object]);
    static readonly TypeNode.Fn ErasedComparison = new(false, Result, [Object, new TypeNode.Nullable(Object)]);
    static readonly TypeNode Parameter = new TypeNode.Tv("method", 0);
    sealed record ComparisonRoles(TypeNode.Fqn Comparable, TypeNode.Fqn Enum,
        Func<string> ComparableSlot, Func<string> EnumSlot, Func<TypeNode.Fqn, TypeNode.Fqn, bool> SameDefinition)
    {
        internal bool IsComparable(TypeNode owner) => owner is TypeNode.Fqn named && SameDefinition(Comparable, named);
        internal bool IsEnum(TypeNode owner) => owner is TypeNode.Fqn named && SameDefinition(Enum, named);
    }

    internal static BirFileDeclaration[] Apply(IReadOnlyList<BirFileDeclaration> roots, bool referenceBuild,
        ReferenceMetadataIndex references) =>
        Apply(roots, referenceBuild, references,
            new(references.CompilerRuntimeDeclaration("kotlin.Comparable"), references.CompilerRuntimeDeclaration("kotlin.Enum"),
                () => references.CompilerRuntimeInstanceSlot("kotlin.Comparable", "compareTo", 1, ownerArity: 1).Identity,
                () => references.CompilerRuntimeInstanceSlot("kotlin.Enum", "compareTo", 1, ownerArity: 1).Identity,
                references.SameNominalTypeDefinition),
            (member, arity) => references.CompilerRuntimeInstanceSlot(RichEnumComparisonSynthesis.Face, member, arity));

    static BirFileDeclaration[] Apply(IReadOnlyList<BirFileDeclaration> roots, bool referenceBuild,
        ReferenceMetadataIndex references, ComparisonRoles roles, Func<string, int, ReferenceMetadataIndex.RuntimeInstanceSlot> selectEnumSlot)
    {
        var enriched = roots.Select(root => RichEnumComparisonSynthesis.Apply(root, selectEnumSlot, references)).ToArray();
        var helperNames = enriched.Where(root => root.FileClass.HasValue)
            .GroupBy(root => root.FileClass.Value).ToDictionary(group => group.Key, group => {
                var names = ReservedMethodNames(group.SelectMany(root => root.Methods.OrEmpty()));
                var suffix = 0;
                string name;
                do { name = "$comparableDispatch$" + suffix++; } while (names.Contains(name));
                return name;
            });
        var inserted = new HashSet<string>(StringComparer.Ordinal);
        return enriched.Select(root =>
        {
            if (!root.FileClass.HasValue) return root;
            var owner = root.FileClass.Value;
            var input = root.Methods.HasValue ? root : root with { Methods = Array.Empty<BirFunctionDeclaration>() };
            var helperName = helperNames[owner];
            var identity = "dotkt-comparable-dispatch:" + owner + ":" + helperName;
            var used = false;
            BirGraphValue Rewrite(BirGraphValue node)
            {
                if (node is BirAttribute or BirOverride) return node;
                node = node.RewriteChildren(Rewrite);
                if (node is not BirCallInstance call || ComparisonContract(call, roles) is not TypeNode.Fqn comparable
                    || call.Args.OrDefault() is not { Length: 1 } args) return node;
                var argument = comparable.Args[0];
                if (argument is TypeNode.Projection projection) argument = projection.Of;
                if (argument is TypeNode.Star) argument = Object;
                used = true;
                return new BirCallStatic {
                    Target = BirStaticTarget.Kotlin(identity, owner: new TypeNode.Fqn(owner)), Method = helperName,
                    TypeArgs = new[] { argument }, Sig = new[] { Object, Parameter },
                    Args = new[] { new BirCast { Type = Object, E = call.Recv }, args[0] }, Ret = Result, Sty = Result,
                };
            }
            var rewritten = (BirFileDeclaration)Rewrite(input);
            if (used && inserted.Add(owner)) rewritten = rewritten with {
                Methods = rewritten.Methods.Value.Append(Helper(references, helperName, identity, selectEnumSlot("compareEnumTo", 1))).ToArray(),
            };
            return referenceBuild ? rewritten : (BirFileDeclaration)EraseBounds(rewritten, roles);
        }).ToArray();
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

    static BirFunctionDeclaration Helper(ReferenceMetadataIndex references, string name, string identity,
        ReferenceMetadataIndex.RuntimeInstanceSlot enumSlot)
    {
        var enumFace = enumSlot.Owner;
        var generic = ClrMemberResolution.CoreOwner(references, "System.IComparable`1", new[] { Parameter });
        var nativeEnum = ClrMemberResolution.CoreOwner(references, "System.Enum");
        var receiver = new BirParameter { Name = "receiver", Type = Object };
        var other = new BirParameter { Name = "other", Type = Parameter };
        BirLocal Read(BirParameter parameter) => new() { Binding = parameter.Binding };
        BirCast Convert(TypeNode type, IBirExpression value) => new() { Type = type, E = OptionalField<IBirExpression>.Of(value) };
        BirIsInstance Is(TypeNode type, IBirExpression value) => new() { Type = type, E = OptionalField<IBirExpression>.Of(value) };
        BirConditional Choose(IBirExpression condition, IBirExpression yes, IBirExpression no) => new() {
            Type = Result, Cond = OptionalField<IBirExpression>.Of(condition),
            Then = OptionalField<IBirExpression>.Of(yes), Else = OptionalField<IBirExpression>.Of(no),
        };
        BirNativeInstance Compare(TypeNode owner, TypeNode argument) => new() {
            Type = owner, Method = "CompareTo", Recv = Convert(owner, Read(receiver)),
            NativeMethodKey = ClrMemberResolution.AuthoredMethodKey(references, owner, "CompareTo",
                instance: true, methodArity: 0, new[] { argument }),
            ArgTypes = new[] { argument }, Args = new IBirExpression[] { Convert(argument, Read(other)) }, Ret = Result,
        };
        BirCallStatic CompareNativeEnum() => LocalRuntimeStaticCalls.KotlinCall("DotKt.Runtime.CompilerServices.EnumRuntimeKt",
            "kotlinEnumCompareTo", NativeEnumComparison, NativeResult, [NativeObject, NativeObject],
            Convert(Object, Read(receiver)), Convert(Object, Read(other)));
        BirCallStatic CompareErased() => LocalRuntimeStaticCalls.KotlinCall("kotlin.comparisons.ComparisonsKt",
            "clrErasedCompareTo", ErasedComparison, NativeResult, [NativeObject, NativeObject],
            Convert(Object, Read(receiver)), Convert(new TypeNode.Nullable(Object), Read(other)));
        BirCallStatic CompareStrings(IBirExpression left, IBirExpression right)
        {
            var text = new TypeNode.Fqn("kotlin.String");
            var nativeText = new TypeNode.Fqn("System.String");
            return LocalRuntimeStaticCalls.KotlinCall("kotlin.comparisons.ComparisonsKt", "clrStringCompare",
                new TypeNode.Fn(false, Result, [text, text]), NativeResult, [nativeText, nativeText], left, right);
        }
        BirConditional KotlinComparison(string type, Func<IBirExpression, IBirExpression, BirCallStatic> compare,
            IBirExpression otherwise)
        {
            var operand = new TypeNode.Fqn(type);
            var comparison = compare(Convert(operand, Read(receiver)), Convert(operand, Convert(Object, Read(other))));
            return Choose(new BirConditional {
                    Type = new TypeNode.Fqn("kotlin.Boolean"),
                    Cond = Is(operand, Read(receiver)),
                    Then = Is(operand, Convert(Object, Read(other))),
                    Else = new BirConstant {
                        Type = new TypeNode.Fqn("kotlin.Boolean"), Value = new BirLiteral.BooleanLiteral(false),
                    },
                }, comparison with { Ret = Result, Sty = Result }, otherwise);
        }
        var dispatch = Choose(Is(enumFace, Read(receiver)),
            enumSlot.Call(Convert(enumFace, Read(receiver)), [Object], [Convert(Object, Read(other))], Result),
            Choose(Is(generic, Read(receiver)), Compare(generic, Parameter),
            Choose(Is(nativeEnum, Read(receiver)), CompareNativeEnum(), CompareErased())));
        // Both native comparison slots disagree with Kotlin for floating-point and
        // string pairs. Keep authored implementations and invalid arguments on the
        // existing dispatch paths by testing both operands.
        return new BirFunctionDeclaration {
            Name = name, DeclarationId = identity, Static = true, Vis = "public", Generated = true,
            Virtual = false, Override = false, Abstract = false,
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Ret = Result,
            Attrs = new[] { new BirAttribute {
                Attr = new TypeNode.Fqn("System.Runtime.CompilerServices.CompilerGeneratedAttribute"),
                Args = Array.Empty<IBirAttributeValue>(),
            } },
            Params = new[] { receiver, other },
            Body = new IBirStatement[] { new BirReturn {
                Value = KotlinComparison("kotlin.Double", (a, b) => FaithfulHints.FloatCall("clrDoubleCompare", a, b),
                    KotlinComparison("kotlin.Float", (a, b) => FaithfulHints.FloatCall("clrFloatCompare", a, b),
                    KotlinComparison("kotlin.String", CompareStrings, dispatch))),
            } },
        };
    }

    static BirGraphValue EraseBounds(BirGraphValue node, ComparisonRoles roles) => SourceConstraintErasure.Apply(node, constraints => {
        var retained = constraints.Where(bound => !roles.IsComparable(bound)).ToArray();
        return (retained, retained.Length != constraints.Length);
    }, includeEmptyBounds: false);

    // Helpers are named before physical allocation. Reserve both the current BIR spelling
    // and the user's fixed CLR spelling; only our synthesized implementation may move.
    internal static HashSet<string> ReservedMethodNames(IEnumerable<BirFunctionDeclaration> methods)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in methods)
        {
            if (method.Name.HasValue) names.Add(method.Name.Value);
            if (method.ExplicitClrName.HasValue) names.Add(method.ExplicitClrName.Value);
        }
        return names;
    }

    // Authored sparse self-test inputs cross the same typed consumer boundary.
    static ReferenceMetadataIndex.RuntimeInstanceSlot FixtureComparisonSlot(string member = "compareEnumTo", int arity = 1) =>
        new(new TypeNode.Fqn(RichEnumComparisonSynthesis.Face), "fixture-enum-" + member, member, false);
    // The dispatch helper's native comparison is selected from the core library.
    static readonly Lazy<ReferenceMetadataIndex> FixtureReferences =
        new(() => ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location }));
    static readonly ComparisonRoles FixtureRoles = new(new("kotlin.Comparable"), new("kotlin.Enum"),
        () => "fixture-comparable-compare", () => "fixture-enum-compare",
        (left, right) => FixtureReferences.Value.SameNominalTypeDefinition(left, right));
    internal static BirFileDeclaration[] ApplySelfTest(IReadOnlyList<BirFileDeclaration> roots, bool referenceBuild) =>
        Apply(roots, referenceBuild, FixtureReferences.Value, FixtureRoles, FixtureComparisonSlot);

    internal static JsonObject[] ApplyFixtures(IEnumerable<JsonNode> roots, bool referenceBuild)
    {
        var inputs = roots.Select(root => BirGraphJson.ReadFile(Encoding.UTF8.GetBytes(root.ToJsonString(BirJson.Writer)))).ToArray();
        var before = inputs.Select(input => input.ToDom()).ToArray();
        var outputs = ApplySelfTest(inputs, referenceBuild);
        for (var index = 0; index < inputs.Length; index++)
            if (!JsonNode.DeepEquals(before[index], inputs[index].ToDom()))
                throw new InvalidOperationException("Comparison rewrote its caller-owned typed input graph");
        return outputs.Select(root => root.ToDom()).ToArray();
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
        var typedHelper = Helper(FixtureReferences.Value,
            "typedComparison", "typed-comparison", FixtureComparisonSlot());
        var selectedHelpers = new List<BirCallStatic>();
        BirCallInstance enumCall = null;
        typedHelper.Visit(node => {
            if (node is BirCallStatic call) selectedHelpers.Add(call);
            if (node is BirCallInstance callInstance) enumCall = callInstance;
        });
        if (typedHelper.DeclarationId.Value != "typed-comparison"
            || typedHelper.TypeParams.Value.Single().Name.Value != "T"
            || enumCall?.DeclarationId.OrDefault() != FixtureComparisonSlot().Identity
            || selectedHelpers.Count != 5
            || selectedHelpers.Any(call => call.TypeArgs.IsPresent || call.Args.Value.Length != 2
                || call.RuntimeStaticSlot is not { RequireLocal: false, ReferenceSignature.Params.Length: 2,
                    Return: TypeNode.Fqn { Name: "System.Int32" } }))
            throw new InvalidOperationException("Typed comparison construction lost its exact helper declarations or frames");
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
        second["methods"][0]["name"] = "second";
        var sourceBounds = first["methods"][0]["typeParams"][0]["constraints"].DeepClone();
        var otherBounds = first["methods"][0]["typeParams"][1]["constraints"].DeepClone();
        first["methods"].AsArray().Add(new JsonObject { ["name"] = "$comparableDispatch$0", ["generated"] = false,
            ["params"] = new JsonArray(), ["ret"] = TypeJson.Fqn("kotlin.Unit"), ["body"] = new JsonArray() });
        var rewrittenFixtures = ApplyFixtures(new JsonNode[] { first, second }, referenceBuild: false);
        first = rewrittenFixtures[0]; second = rewrittenFixtures[1];
        var helpers = new[] { first, second }.SelectMany(root => root["methods"].AsArray().OfType<JsonObject>())
            .Where(method => method["generated"]?.GetValue<bool>() == true
                && Text(method["name"]).StartsWith("$comparableDispatch$", StringComparison.Ordinal)).ToArray();
        if (helpers.Length != 1 || Text(helpers[0]["name"]) != "$comparableDispatch$1")
            throw new InvalidOperationException("Comparable dispatch duplicated a shared facade helper");
        foreach (var root in new[] { first, second })
        {
            var method = root["methods"][0];
            var call = method["body"][0]["value"];
            var bounds = JsonNode.Parse(Text(method[NullableGenericErasure.MethodTypeParameterBoundsPre]));
            if (Text(call["k"]) != "callStatic"
                || Text(call["args"][0]["e"]["method"]) != "ReadLeft"
                || Text(call["args"][1]["method"]) != "ReadRight"
                || method["typeParams"][0]["constraints"].AsArray().Count != 0
                || !JsonNode.DeepEquals(bounds["bounds"]["0"], sourceBounds)
                || !JsonNode.DeepEquals(bounds["bounds"]["1"], otherBounds))
                throw new InvalidOperationException("Comparable dispatch lost evaluation or source bound metadata");
        }
        var dispatch = helpers[0]["body"][0]["value"];
        var receiverBinding = helpers[0]["params"][0]["binding"]!.GetValue<int>();
        var otherBinding = helpers[0]["params"][1]["binding"]!.GetValue<int>();
        if (receiverBinding == otherBinding) throw new InvalidOperationException("Comparable dispatch shares its two formals");
        foreach (var (primitive, comparison) in new[] {
            ("kotlin.Double", "clrDoubleCompare"), ("kotlin.Float", "clrFloatCompare"), ("kotlin.String", "clrStringCompare") })
        {
            if (TypeJson.OwnerName(dispatch["cond"]["cond"]["type"]) != primitive
                || dispatch["cond"]["cond"]["e"]["binding"]?.GetValue<int>() != receiverBinding
                || TypeJson.OwnerName(dispatch["cond"]["then"]["type"]) != primitive
                || dispatch["cond"]["then"]["e"]["e"]["binding"]?.GetValue<int>() != otherBinding
                || Text(dispatch["then"]["method"]) != comparison
                || TypeJson.OwnerName(dispatch["then"]["ret"]) != "kotlin.Int"
                || dispatch["then"]["args"].AsArray().Count != 2)
                throw new InvalidOperationException("Comparable dispatch lost Kotlin ordering for " + primitive);
            dispatch = dispatch["else"];
        }
        var branch = dispatch["else"];
        if (TypeJson.Read(branch["then"]["type"]) != ClrMemberResolution.CoreOwner(FixtureReferences.Value, "System.IComparable`1", [Parameter])
            || !JsonNode.DeepEquals(branch["cond"]["type"], branch["then"]["type"])
            || Text(branch["then"]["nativeMethodKey"]) == null
            || TypeJson.Read(branch["else"]["cond"]["type"]) != ClrMemberResolution.CoreOwner(FixtureReferences.Value, "System.Enum")
            || Text(branch["else"]["then"]["method"]) != "kotlinEnumCompareTo"
            || TypeJson.OwnerName(branch["else"]["else"]["target"]["owner"]) != "kotlin.comparisons.ComparisonsKt"
            || Text(branch["else"]["else"]["method"]) != "clrErasedCompareTo")
            throw new InvalidOperationException("Comparable dispatch lost generic-first/erased dispatch order");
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
        enumRoot = ApplyFixtures(new JsonNode[] { enumRoot }, referenceBuild: false)[0];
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
        Console.WriteLine("[comparable representation] self-test OK (shared facade, evaluation, source bounds, generic-first dispatch, inherited owner frame)");
    }

    static string Text(JsonNode node) => (node as JsonValue)?.TryGetValue<string>(out var value) == true ? value : null;
}
