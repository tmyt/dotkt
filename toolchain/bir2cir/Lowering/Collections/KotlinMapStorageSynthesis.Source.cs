using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinMapStorageSynthesis
{
    internal static IReadOnlyList<string> ApplyAll(IReadOnlyList<BirFileDeclaration> roots,
        ReferenceMetadataIndex refs, bool defineCarrier, Func<TypeNode, TypeNode> projectReferencedValueType,
        Action<BirFileDeclaration, IReadOnlyList<IBirTypeDeclaration>> publishTypes,
        Lazy<KotlinIteratorPhysicalProtocol> iteratorProtocol, CurrentDeclarationBindings declarationsByIdentity = null)
    {
        ArgumentNullException.ThrowIfNull(publishTypes);
        ArgumentNullException.ThrowIfNull(projectReferencedValueType);
        var definitions = SupertypeGraph.CollectSource(roots);
        var declarations = new Dictionary<string, IBirTypeDeclaration>(StringComparer.Ordinal);
        foreach (var declaration in roots.SelectMany(root => root.Types.OrEmpty()))
            if (declaration.Name.OrDefault() is string name) declarations[name] = declaration;
        foreach (var definition in definitions.Values)
        {
            if (definition.Kind != "class") continue;
            var reached = SupertypeGraph.Reachable(definition, definitions, refs).Select(edge => edge.spec).ToArray();
            foreach (var face in StorageFaces(reached))
            {
                var actual = declarations[definition.Name];
                actual.Interfaces = actual.Interfaces.OrEmpty().Append((TypeNode)BirGraphValue.CopyType(face)).ToArray();
            }
        }
        // Only the module that defines the map storage protocol owns its carrier.
        if (!defineCarrier || !declarations.ContainsKey(KotlinCollectionSlotSynthesis.MapSlots))
            return Array.Empty<string>();
        var host = roots.First();
        // These are fresh declarations; publish only the attached records, in
        // the same carrier-then-enumerator order as the physical definitions.
        var iterator = iteratorProtocol.Value;
        var carrier = CarrierSource(refs, projectReferencedValueType, declarationsByIdentity, iterator.Carrier);
        declarationsByIdentity.LinkAuthoredStdlibCalls(carrier, refs.OwnsStdlibRuntimeDeclaration);
        IBirTypeDeclaration[] appended = { carrier,
            ReverseEnumeratorBridgeSynthesis.AdapterSource(refs, EnumeratorName, iterator,
                declarationsByIdentity,
                externalFunctionRuntime: !refs.OwnsStdlibRuntimeDeclaration(FunctionValueRepresentation.FunctionRuntime)) };
        host.Types = host.Types.OrEmpty().Concat(appended).ToArray();
        publishTypes(host, appended);
        return new[] { CarrierName, EnumeratorName };
    }

    internal static string EmitReferenceSurface(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs,
        Action<BirFileDeclaration, IReadOnlyList<IBirTypeDeclaration>> publishTypes)
    {
        ArgumentNullException.ThrowIfNull(publishTypes);
        // A metadata compilation can import the protocol rather than define
        // it. Its carrier belongs to the protocol's declaring module.
        if (!roots.Any(root => root.Types.OrEmpty().Any(type => type.Name.OrDefault() == KotlinCollectionSlotSynthesis.MapSlots)))
            return null;
        var host = roots.First();
        IBirTypeDeclaration[] appended = { CarrierSource(refs, null, declarationOnly: true) };
        host.Types = host.Types.OrEmpty().Concat(appended).ToArray();
        publishTypes(host, appended);
        return CarrierName;
    }

    static TypeNode SourceType(TypeNode type) => BirGraphValue.CopyType(type);
    static BirThis SourceSelf() => new();
    static BirLocal SourceLocal(BirParameter parameter) => new() { Binding = parameter.Binding };
    static BirCast SourceCast(TypeNode type, IBirExpression value) => new() {
        Type = SourceType(type), E = OptionalField<IBirExpression>.Of(value),
    };
    static BirReturn SourceReturn(IBirExpression value) => new() { Value = OptionalField<IBirExpression>.Of(value) };
    static BirExpressionStatement SourceExpr(IBirExpression value) => new() { Expr = OptionalField<IBirExpression>.Of(value) };
    static BirConstant SourceBool(bool value) => new() { Type = SourceType(Bool), Value = new BirLiteral.BooleanLiteral(value) };
    static BirParameter SourceParameter(string name, TypeNode type) => new() { Name = name, Type = SourceType(type) };
    delegate BirCallInstance MapSlotCall(string member, TypeNode ret, params IBirExpression[] args);

    static BirIf SourceIf(IBirExpression condition, params IBirStatement[] body) => new() {
        Branches = new[] { new BirBranch { Cond = OptionalField<IBirExpression>.Of(condition), Body = body } },
    };
    static BirThrow SourceThrow(ReferenceMetadataIndex refs, string type) => new() {
        Value = ClrMemberResolution.CoreConstruction(refs, type, Array.Empty<TypeNode>(), Array.Empty<IBirExpression>()),
    };
    static BirBinaryOperation SourceBinary(string op, IBirExpression left, IBirExpression right) => new() {
        Op = op, Lhs = OptionalField<IBirExpression>.Of(left), Rhs = OptionalField<IBirExpression>.Of(right),
    };
    static BirUnaryOperation SourceNot(IBirExpression value) => new() { Op = "!", E = OptionalField<IBirExpression>.Of(value) };
    static BirIsInstance SourceIs(TypeNode type, IBirExpression value) => new() {
        Type = SourceType(type), E = OptionalField<IBirExpression>.Of(value),
    };
    static BirConditional SourceCondition(IBirExpression condition, IBirExpression whenTrue, IBirExpression whenFalse) => new() {
        Type = SourceType(Bool), Cond = OptionalField<IBirExpression>.Of(condition),
        Then = OptionalField<IBirExpression>.Of(whenTrue), Else = OptionalField<IBirExpression>.Of(whenFalse),
    };
    static BirFunctionDeclaration SourceMethod(ReferenceMetadataIndex refs, TypeNode owner, string member, TypeNode ret,
        BirParameter[] parameters, IBirStatement[] body) => new() {
        Name = "dotkt$map$" + ReferenceMetadataIndex.BareOwnerFqn(((TypeNode.Fqn)owner).Name).Replace('.', '$') + "$" + member,
        Static = false, Virtual = true, Abstract = false, Override = false,
        Vis = "private", Generated = true, ClrInterfaceSlotBridge = true,
        Params = parameters, Ret = SourceType(ret), Body = body,
        ClrInterfaceImpls = new[] { ClrMemberResolution.CompilerCoreInterfaceSlot(refs, (TypeNode.Fqn)owner, member,
            parameters.Select(FunctionSignatureIdentity.SignatureType).ToArray(), ret) },
    };

    static BirCallStatic SourceHelper(ReferenceMetadataIndex refs, Func<TypeNode, TypeNode> projectReferencedValueType,
        string name, TypeNode ret,
        TypeNode[] typeArgs, TypeNode[] sourceSignature, params IBirExpression[] args) =>
        SourceHelperOn(refs, projectReferencedValueType, Helpers, name, ret, typeArgs, sourceSignature, args);

    static BirCallStatic SourceHelperOn(ReferenceMetadataIndex refs, Func<TypeNode, TypeNode> projectReferencedValueType,
        string owner, string name, TypeNode ret,
        TypeNode[] typeArgs, TypeNode[] sourceSignature, params IBirExpression[] args)
    {
        var plan = PlanHelper(refs, owner, name, typeArgs, sourceSignature, projectReferencedValueType);
        return new() { Target = BirStaticTarget.Kotlin(plan.DeclarationId, owner: F(owner)), Method = name,
            TypeArgs = plan.TypeArguments.Select(SourceType).ToArray(), Sig = plan.Signature.Select(SourceType).ToArray(),
            Ret = SourceType(ret), Args = args };
    }

    static BirCallInstance ComparePairValue(ReferenceMetadataIndex refs, IBirExpression left, IBirExpression right)
    {
        const string name = "System.Collections.Generic.EqualityComparer`1";
        // Runtime metadata defines this in the core library; the targeting
        // pack exposes it from the System.Collections contract.
        var definition = refs.PlatformDefinition(name);
        var owner = refs.ScopedTypeNode(definition, [V]);
        const BindingFlags declared = BindingFlags.Public | BindingFlags.DeclaredOnly;
        var @default = definition.GetProperty("Default", declared | BindingFlags.Static).GetMethod;
        var slot = definition.GetGenericArguments().Single();
        var equals = definition.GetMethod("Equals", declared | BindingFlags.Instance, null, [slot, slot], null);
        // This body is born after source representation and result stamps
        // have been consumed. State the finished physical operand directly.
        var factory = ClrMemberReferences.MemberRefOf(refs, null, @default, MemberRefNode.Kinds.Method, definition, owner.Args);
        var comparer = new BirCallStatic {
            Target = BirStaticTarget.Lowered(ClrMemberResolution.ExactDeclaringOwner(factory)).Bound(BirMemberReference.FromPhysical(factory)),
            Method = factory.Name,
            Ret = ClrMemberResolution.ExactDeclaringOwner(factory), Sig = factory.ParameterTypes,
            Args = Array.Empty<IBirExpression>(),
        };
        var comparison = ClrMemberReferences.MemberRefOf(refs, null, equals, MemberRefNode.Kinds.Method, definition, owner.Args);
        return ClrMemberResolution.SelectedPhysicalInstanceCall(comparison, comparer, [left, right], SourceType(Bool));
    }

    static BirInterfaceDefinition CarrierSource(ReferenceMetadataIndex refs,
        Func<TypeNode, TypeNode> projectReferencedValueType, CurrentDeclarationBindings bindings = null,
        TypeNode iteratorCarrier = null, bool declarationOnly = false)
    {
        var pair = Platform(refs, "System.Collections.Generic.KeyValuePair", K, V);
        var dictionary = Platform(refs, Dictionary, K, V);
        var collection = Platform(refs, Collection, pair);
        var enumerable = Platform(refs, Enumerable, pair);
        var iterator = Platform(refs, "System.Collections.Generic.IEnumerator", pair);
        BirCallInstance Slot(string member, TypeNode ret, params IBirExpression[] args) =>
            CollectionBclSlotSynthesis.CollectionSlotCall(refs, bindings, KotlinCollectionSlotSynthesis.MapSlots, member,
                SourceCast(F(KotlinCollectionSlotSynthesis.MapSlots), SourceSelf()), SourceType(ret),
                args.Select(_ => SourceType(Any)).ToArray(), args);
        BirCallInstance Contains(BirParameter input) => Slot("dotktMapContainsKey", Bool, SourceCast(Any, SourceLocal(input)));
        BirCast Get(BirParameter input) => SourceCast(V, Slot("dotktMapGet", Any, SourceCast(Any, SourceLocal(input))));
        BirCallStatic NativeHelper(string name, TypeNode ret, params IBirExpression[] args) => SourceHelper(refs, projectReferencedValueType, name, ret,
            Array.Empty<TypeNode>(), new[] { new TypeNode.Fqn("kotlin.Any") }
                .Concat(args.Select(_ => (TypeNode)new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")))).ToArray(),
            new[] { (IBirExpression)SourceSelf() }.Concat(args).ToArray());
        BirNativeInstance PairPart(BirParameter input, string part, TypeNode type)
        {
            var definition = refs.CoreType("System.Collections.Generic.KeyValuePair`2")
                ?? throw new InvalidOperationException("The target framework has no KeyValuePair<K,V> declaration");
            var getter = definition.GetProperty(part, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly).GetMethod;
            var reference = ClrMemberReferences.MemberRefOf(refs, null, getter, MemberRefNode.Kinds.PropertyAccessor, definition, [K, V]);
            return new() { Type = ClrMemberResolution.ExactDeclaringOwner(reference), Method = reference.Name,
                Ret = SourceType(type), Recv = SourceLocal(input),
                Sig = reference.ParameterTypes, Args = Array.Empty<IBirExpression>(),
                Dispatch = "call", MemberRef = BirMemberReference.FromPhysical(reference),
                ResolvedMemberReturn = BirGraphValue.CopyType(reference.ReturnType) };
        }
        BirConditional PairMatches(BirParameter input)
        {
            var eq = ComparePairValue(refs, SourceCast(V, Slot("dotktMapGet", Any, SourceCast(Any, PairPart(input, "Key", K)))),
                PairPart(input, "Value", V));
            return SourceCondition(Slot("dotktMapContainsKey", Bool, SourceCast(Any, PairPart(input, "Key", K))), eq, SourceBool(false));
        }
        BirExpressionStatement Store(BirParameter target, IBirExpression value) => SourceExpr(new BirByRefStore {
            Ptr = SourceLocal(target), Elem = SourceType(V), Value = OptionalField<IBirExpression>.Of(value),
        });
        BirParameter[] KeyParams() => new[] { SourceParameter("key", K) };
        BirParameter[] PairParams() => new[] { SourceParameter("pair", pair) };
        BirFunctionDeclaration Define(TypeNode owner, string member, TypeNode ret, BirParameter[] parameters,
            Func<BirParameter[], IBirStatement[]> body) => SourceMethod(refs, owner, member, ret, parameters,
                declarationOnly ? new IBirStatement[] { SourceThrow(refs, "System.NotSupportedException") } : body(parameters));
        var methods = new List<BirFunctionDeclaration> {
            Define(dictionary, "get_Item", V, KeyParams(), p => new IBirStatement[] {
                SourceIf(Contains(p[0]), SourceReturn(Get(p[0]))), SourceThrow(refs, "System.Collections.Generic.KeyNotFoundException") }),
            Define(dictionary, "ContainsKey", Bool, KeyParams(), p => new IBirStatement[] { SourceReturn(Contains(p[0])) }),
            Define(dictionary, "set_Item", Void, new[] { SourceParameter("key", K), SourceParameter("value", V) },
                p => new IBirStatement[] { SourceExpr(NativeHelper("clrAuthoredMapSet", Void,
                    SourceCast(Any, SourceLocal(p[0])), SourceCast(Any, SourceLocal(p[1])))) }),
            Define(dictionary, "Add", Void, new[] { SourceParameter("key", K), SourceParameter("value", V) },
                p => new IBirStatement[] { SourceExpr(NativeHelper("clrAuthoredMapAdd", Void,
                    SourceCast(Any, SourceLocal(p[0])), SourceCast(Any, SourceLocal(p[1])))) }),
            Define(dictionary, "Remove", Bool, KeyParams(), p => new IBirStatement[] {
                SourceReturn(NativeHelper("clrAuthoredMapRemove", Bool, SourceCast(Any, SourceLocal(p[0])))) }),
            Define(dictionary, "TryGetValue", Bool, new[] { SourceParameter("key", K), SourceParameter("value", new TypeNode.ByRef(V)) },
                p => new IBirStatement[] { SourceIf(Contains(p[0]), Store(p[1], Get(p[0])), SourceReturn(SourceBool(true))),
                    Store(p[1], new BirDefaultValue { Type = SourceType(V) }), SourceReturn(SourceBool(false)) }),
            Define(collection, "get_Count", Int, Array.Empty<BirParameter>(), _ => new IBirStatement[] { SourceReturn(Slot("dotktMapSize", Int)) }),
            Define(collection, "get_IsReadOnly", Bool, Array.Empty<BirParameter>(), _ => new IBirStatement[] {
                SourceReturn(SourceNot(SourceIs(F(KotlinCollectionSlotSynthesis.MutableMapSlots), SourceSelf()))) }),
            Define(collection, "Add", Void, PairParams(), p => new IBirStatement[] {
                SourceExpr(NativeHelper("clrAuthoredMapAdd", Void, SourceCast(Any, PairPart(p[0], "Key", K)), SourceCast(Any, PairPart(p[0], "Value", V)))) }),
            Define(collection, "Clear", Void, Array.Empty<BirParameter>(), _ => new IBirStatement[] { SourceExpr(NativeHelper("clrAuthoredMapClear", Void)) }),
            Define(collection, "Contains", Bool, PairParams(), p => new IBirStatement[] { SourceReturn(PairMatches(p[0])) }),
            Define(collection, "Remove", Bool, PairParams(), p => new IBirStatement[] {
                SourceExpr(NativeHelper("clrAuthoredMapCheckMutable", Void)),
                SourceIf(PairMatches(p[0]), SourceReturn(NativeHelper("clrAuthoredMapRemove", Bool, SourceCast(Any, PairPart(p[0], "Key", K))))),
                SourceReturn(SourceBool(false)) }),
        };
        foreach (var (member, slot, element) in new[] { ("get_Keys", "dotktMapKeys", K), ("get_Values", "dotktMapValues", V) })
            methods.Add(Define(dictionary, member, Platform(refs, Collection, element), Array.Empty<BirParameter>(), _ => new IBirStatement[] {
                SourceReturn(SourceCast(Platform(refs, Collection, element), SourceHelper(refs, projectReferencedValueType, "clrAuthoredMapCollection", Any, new[] { element },
                    new TypeNode[] { new TypeNode.Fqn("kotlin.Any") }, Slot(slot, Any)))) }));
        methods.Add(Define(collection, "CopyTo", Void, CollectionBclSlotSynthesis.CopyToParameters(pair), p => [
            SourceIf(SourceBinary("==", SourceCast(Any, SourceLocal(p[0])), new BirConstant {
                Type = SourceType(Any), Value = new BirLiteral.NullLiteral() }), SourceThrow(refs, "System.ArgumentNullException")),
            SourceIf(SourceBinary("<", SourceLocal(p[1]), new BirConstant {
                Type = SourceType(Int), Value = new BirLiteral.IntegerLiteral(0) }), SourceThrow(refs, "System.ArgumentOutOfRangeException")),
            SourceIf(SourceBinary(">", Slot("dotktMapSize", Int), SourceBinary("-",
                ClrMemberResolution.CompilerCoreInstanceCall(refs, refs.ArrayStorageType, "get_Length",
                    SourceLocal(p[0]), [], []), SourceLocal(p[1]))),
                SourceThrow(refs, "System.ArgumentException")),
            ..CollectionBclSlotSynthesis.CopyToBody(refs, pair, p),
        ]));
        BirNew Enumerator() => new() { Type = F(EnumeratorName, pair), LocalCtorIndex = 0,
            ArgTypes = new[] { SourceType(iteratorCarrier) },
            Args = new IBirExpression[] { SourceCast(iteratorCarrier, SourceHelper(refs, projectReferencedValueType,
                "clrAuthoredMapIterator", Any, new[] { K, V }, new TypeNode[] { new TypeNode.Fqn("kotlin.Any") },
                Slot("dotktMapEntries", Any))) } };
        methods.Add(Define(enumerable, "GetEnumerator", iterator, Array.Empty<BirParameter>(), _ => new IBirStatement[] { SourceReturn(Enumerator()) }));
        methods.Add(Define(Platform(refs, RawEnumerable), "GetEnumerator", Platform(refs, "System.Collections.IEnumerator"),
            Array.Empty<BirParameter>(), _ => new IBirStatement[] { SourceReturn(Enumerator()) }));
        AppendNativeFacesSource(refs, projectReferencedValueType, declarationOnly, pair, methods, Slot);
        var carrier = new BirInterfaceDefinition { Name = CarrierName, Kind = "interface", Vis = "public", Generated = true,
            TypeParams = new[] { new BirTypeParameter { Name = "K" }, new BirTypeParameter { Name = "V" } },
            Base = OptionalField<TypeNode>.Null, Fields = Array.Empty<BirFieldDeclaration>(), Ctors = Array.Empty<BirConstructor>(),
            Methods = methods.ToArray(), Interfaces = new TypeNode[] { SourceType(dictionary),
                Platform(refs, "System.Collections.Generic.IReadOnlyDictionary", K, V),
                Platform(refs, "System.Collections.IDictionary"), F(KotlinCollectionSlotSynthesis.MapSlots) } };
        // Both images synthesize this public protocol after source classifiers are registered.
        RoundtripMetadata.RecordTypeDefinition(carrier, KotlinCollectionSlotSynthesis.MapSlots, "map-storage");
        return carrier;
    }
}
