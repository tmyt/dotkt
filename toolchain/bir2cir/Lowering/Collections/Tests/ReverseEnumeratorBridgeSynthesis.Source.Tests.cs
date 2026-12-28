using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ReverseEnumeratorBridgeSynthesis
{
    internal static void SourceSelfTest()
    {
        static void Need(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Owning reverse iterator: " + message); }
        var refs = ReferenceMetadataIndex.CreateIteratorProtocolSourceTestIndex();
        var erasedSlotSource = new BirFunctionDeclaration { Name = "dotktCurrentValue", DeclarationId = "erased-current",
            Params = Array.Empty<BirParameter>(), Ret = new TypeNode.Fqn("System.Object") };
        var erasedFace = new BirInterfaceDefinition { Name = ErasedEnumerator, Kind = "interface",
            Methods = new[] { erasedSlotSource } };
        refs.WithFixtureLocalAliases(erasedFace);
        var currentDeclarations = new CurrentDeclarationBindings([new BirFileDeclaration { FileClass = "RuntimeSlots",
            Types = new IBirTypeDeclaration[] { erasedFace } }]);
        var iteratorType = new BirInterfaceDefinition { Name = KotlinIterator, Methods = new[] {
            ProtocolMethod("hasNext", "hasNext"), ProtocolMethod("next", "next"),
        } };
        var localCarrier = new BirInterfaceDefinition { Name = "test.CurrentIterator", Methods = new[] {
            ProtocolMethod("physicalHasNext", "hasNext", localSlot: true), ProtocolMethod("physicalNext", "next", localSlot: true),
        } };
        BirFunctionDeclaration ProtocolMethod(string name, string source, bool localSlot = false) => new() {
            Name = name, DeclarationSourceName = source, Params = Array.Empty<BirParameter>(),
            DeclarationId = localSlot ? FBoundStarProjectionErasure.ExistentialSlotIdentity("iterator-" + source, KotlinIterator) : "iterator-" + source,
            Ret = new TypeNode.Fqn(source == "hasNext" ? "System.Boolean" : "System.Object"),
        };
        var protocol = KotlinIteratorPhysicalProtocol.Prepare(refs,
            [new BirFileDeclaration { Types = new IBirTypeDeclaration[] { iteratorType, localCarrier } }],
            new Dictionary<string, string> { [KotlinIterator] = localCarrier.Name.Value });
        var carrier = protocol.Value.Carrier;
        Need(carrier == new TypeNode.Fqn(localCarrier.Name.Value),
            "local iterator ABI was replaced by the reference twin's carrier");
        var integer = new TypeNode.Fqn("System.Int32"); var text = new TypeNode.Fqn("System.String");
        var ownerT = new TypeNode.Tv("type", 0); var ownerU = new TypeNode.Tv("type", 1);
        BirFunctionDeclaration Iterator(string name, TypeNode semantic, bool abstractMethod = false) => new() {
            Name = name, DeclarationSourceName = IteratorMember, DeclarationId = "iterator-declaration-" + name,
            Static = false, Params = Array.Empty<BirParameter>(),
            Ret = BirGraphValue.CopyType(carrier), RetKotlinType = semantic, Vis = "public", Abstract = abstractMethod,
            Body = abstractMethod ? default : OptionalField<IBirStatement[]>.Of(Array.Empty<IBirStatement>()),
        };
        // kotc's frontend selection of a class's iterator() implementation, named by declaration identity.
        BirInheritedImplementation Selects(string owner, BirFunctionDeclaration method) => new() {
            Owner = new TypeNode.Fqn(owner), Member = IteratorMember, Kind = "method", Arity = 0,
            TypeParams = Array.Empty<BirTypeParameter>(), DeclarationId = method.DeclarationId.Value };
        var cursor = new BirClassDefinition { Kind = "class", Name = "Cursor",
            TypeParams = new[] { new BirTypeParameter { Name = "Unrelated" }, new BirTypeParameter { Name = "Element" } },
            Interfaces = new TypeNode[] { Constructed(KotlinIterator, ownerU) }, Methods = Array.Empty<BirFunctionDeclaration>() };
        var empty = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { cursor } };
        var selectedIterator = Iterator("physicalIterator", new TypeNode.Fqn("Cursor", new TypeNode[] { ownerT, ownerU }));
        var occupied = new BirFunctionDeclaration { Name = GetEnumeratorName, Ret = integer, Params = Array.Empty<BirParameter>(),
            Body = Array.Empty<IBirStatement>(), Vis = "public" };
        var bag = new BirClassDefinition { Kind = "class", Name = "Bag", CapturedTypeParams = new[] { new BirTypeParameter { Name = "Outer" } },
            TypeParams = new[] { new BirTypeParameter { Name = "Own" } },
            Interfaces = new TypeNode[] { Constructed(IEnumerableT, ownerU), new TypeNode.Fqn(KotlinCollectionIdentitySynthesis.IterableIdentity) }, Methods = new[] { selectedIterator, occupied },
            IteratorImplementation = Selects("Bag", selectedIterator) };
        var defaultIterator = Iterator("defaultIterator", Constructed(KotlinIterator, ownerT));
        var defaultOwner = new BirInterfaceDefinition { Kind = "interface", Name = "IteratorDefault",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = new[] { defaultIterator } };
        var fromDefault = new BirClassDefinition { Kind = "class", Name = "DefaultBag",
            Interfaces = new TypeNode[] { Constructed("IteratorDefault", text), Constructed(IEnumerableT, text), new TypeNode.Fqn(KotlinCollectionIdentitySynthesis.IterableIdentity) },
            Methods = Array.Empty<BirFunctionDeclaration>(), IteratorImplementation = Selects("IteratorDefault", defaultIterator) };
        var firstBridge = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { defaultOwner, bag } };
        var laterBridge = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { fromDefault } };
        var roots = new[] { empty, firstBridge, laterBridge };
        var originalMethods = bag.Methods.Value;
        var notifications = new List<string>();
        void Methods(BirFileDeclaration file, IBirTypeDeclaration owner, IReadOnlyList<BirFunctionDeclaration> appended)
        {
            Need(file.Types.Value.Any(type => ReferenceEquals(type, owner))
                && appended.Count == 2 && owner.Methods.Value.TakeLast(2).Zip(appended).All(pair => ReferenceEquals(pair.First, pair.Second))
                && !roots.SelectMany(root => root.Types.OrEmpty()).Any(type => type.Name.OrDefault() == AdapterName),
                "method publication preceded attachment or adapter birth preceded the complete method pass");
            notifications.Add(owner.Name.Value);
        }
        void Types(BirFileDeclaration file, IReadOnlyList<IBirTypeDeclaration> appended)
        {
            Need(ReferenceEquals(file, firstBridge) && appended.Count == 1 && ReferenceEquals(file.Types.Value.Last(), appended[0])
                && notifications.SequenceEqual(new[] { "Bag", "DefaultBag" }),
                "adapter was published before attachment or outside the first file actually owing a bridge");
            notifications.Add("adapter");
        }
        var emitted = ApplyAll(roots, refs, Methods, Types, protocol, currentDeclarations);
        Need(emitted.Count == 1 && ReferenceEquals(firstBridge.Types.Value.Last(), emitted[0])
            && empty.Types.Value.Length == 1 && laterBridge.Types.Value.Length == 1,
            "adapter publication/return did not report the actual sole attached type");
        Need(bag.Methods.Value.Take(2).Zip(originalMethods).All(pair => ReferenceEquals(pair.First, pair.Second))
            && ReferenceEquals(bag.Methods.Value[0], selectedIterator) && selectedIterator.RetKotlinType.Value is TypeNode.Fqn { Name: "Cursor" },
            "synthesis replaced original declarations or confused logical iterator ancestry with its carrier return");
        var generic = bag.Methods.Value[2]; var raw = bag.Methods.Value[3];
        var rawCursor = ReferenceMetadataIndex.ClrDefinitionType(refs.CoreType(IEnumerator));
        TypeNode.Fqn TypedCursor(TypeNode element) =>
            ReferenceMetadataIndex.ClrDefinitionType(refs.CoreType(IEnumeratorT + "`1")) with { Args = new[] { element } };
        Need(generic.Name.Value == AliasGetEnumeratorName && generic.Vis.Value == "private" && generic.Generated.Value
            && raw.Name.Value == NonGenericBridgeName && raw.Generated.Value
            && generic.ClrInterfaceImpls.Value.Single().Owner.Value is TypeNode.Fqn { Args: [var argument], DeclarationAssembly: not null }
            && argument == ownerU
            && generic.Ret.Value == TypedCursor(ownerU) && raw.Ret.Value == rawCursor
            && generic.ClrInterfaceImpls.Value.Single().Ret.Value == generic.Ret.Value
            && raw.ClrInterfaceImpls.Value.Single().Ret.Value == raw.Ret.Value
            && generic.ClrInterfaceImpls.Value.Single().SelectedReferenceMethod?.DeclaringType == refs.CoreType(IEnumerableT + "`1")
            && raw.ClrInterfaceImpls.Value.Single().SelectedReferenceMethod?.DeclaringType == refs.CoreType(IEnumerable),
            "nullary physical name collision or generic/non-generic MethodImpl append order changed");
        var construction = (BirNew)((BirReturn)generic.Body.Value.Single()).Value.Value;
        var iteratorCall = (BirCallInstance)construction.Args.Value.Single();
        Need(construction.LocalCtorIndex.Value == 0 && construction.Type.Value == Constructed(AdapterName, ownerU)
            && construction.ArgTypes.Value.Single() == carrier && iteratorCall.Method.Value == "physicalIterator"
            && iteratorCall.LocalMethodDefinition != null
            && ReferenceEquals(iteratorCall.LocalMethodDefinition, selectedIterator.LocalMethodDefinition)
            && iteratorCall.Ret.Value == carrier && iteratorCall.OwnerType.Value is TypeNode.Fqn { Args.Length: 2 },
            "iterator's unrelated first generic argument replaced its selected element or declared physical call return");
        var rawCall = (BirCallInstance)((BirReturn)raw.Body.Value.Single()).Value.Value;
        Need(rawCall.OwnerType.Value == new TypeNode.Fqn("Bag", new TypeNode[] { ownerT, ownerU })
            && rawCall.Ret.Value == generic.Ret.Value
            && rawCall.Method.Value == AliasGetEnumeratorName
            && generic.LocalMethodDefinition != null && ReferenceEquals(rawCall.LocalMethodDefinition, generic.LocalMethodDefinition)
            && ((BirCallInstance)((BirNew)((BirReturn)fromDefault.Methods.Value[0].Body.Value.Single()).Value.Value).Args.Value.Single())
                .OwnerType.Value == Constructed("IteratorDefault", text),
            "complete captured+own self frame or exact selected default-provider owner was lost");

        var adapter = emitted[0];
        var disposable = ReferenceMetadataIndex.ClrDefinitionType(refs.CoreType(IDisposable));
        Need(adapter.Interfaces.Value.SequenceEqual(new TypeNode[] { TypedCursor(ownerT),
                rawCursor, disposable, new TypeNode.Fqn(ErasedEnumerator) })
            && adapter.Fields.Value.Select(field => field.Name.Value).SequenceEqual(new[] { "_it", "_cur" })
            && adapter.Fields.Value[0].Type.Value == carrier && adapter.Fields.Value[0].InitOnly.Value
            && adapter.Ctors.Value.Single().BaseArgs.IsNull && adapter.Ctors.Value.Single().ThisArgs.IsNull
            && adapter.Methods.Value.Select(method => method.Name.Value).SequenceEqual(new[] {
                "MoveNext", "get_Current", NonGenericCurrentName, "dotktCurrentValue", "Reset", "Dispose" })
            && !adapter.Methods.Value.Last().BodyTerminates.IsPresent,
            "adapter's native layout, construction ABI or descriptor order changed");
        var cleanup = (BirIf)adapter.Methods.Value.Last().Body.Value.Single();
        Need(((BirExpressionStatement)cleanup.Branches.Value.Single().Body.Value.Single()).Expr.Value is
                BirCallInstance { MemberRef.Value: { Name.Value: "Dispose", Assembly.Value: var scope } }
            && scope == disposable.Assembly, "adapter disposal must call the exact CLR interface declaration");
        var native = NativeCursorType(refs);
        Need(native.Interfaces.Value.SequenceEqual(new TypeNode[] { TypedCursor(ownerT), rawCursor, disposable })
            && native.Fields.Value.Single().Type.Value == rawCursor
            && native.Methods.Value.Last().ClrInterfaceImpls.Value.Single().MemberRef.Value.Assembly.Value == disposable.Assembly,
            "native cursor republished a scoped framework declaration without its identity");
        var erasedCurrent = adapter.Methods.Value[3];
        Need(erasedCurrent.ClrInterfaceImpls.Value.Single().Owner.Value == new TypeNode.Fqn(ErasedEnumerator)
            && erasedCurrent.ClrInterfaceImpls.Value.Single().Member.Value == "dotktCurrentValue"
            && erasedCurrent.ClrInterfaceImpls.Value.Single().LocalMethodDefinition is { } selectedErased
            && ReferenceEquals(selectedErased, erasedSlotSource.LocalMethodDefinition)
            && erasedCurrent.Ret.Value == new TypeNode.Fqn("System.Object")
            && erasedCurrent.Body.Value is [BirReturn { Value.Value: BirFieldGet { Name.Value: "_cur" } }],
            "erased Current capability advanced the cursor, cast its payload, or selected a native Current slot");
        var branch = ((BirIf)adapter.Methods.Value[0].Body.Value[0]).Branches.Value.Single();
        Need(branch.Cond.Value is BirCallInstance hasNext && hasNext.Method.Value == "physicalHasNext"
            && hasNext.OwnerType.Value == carrier
            && hasNext.LocalMethodDefinition != null && ReferenceEquals(hasNext.LocalMethodDefinition, localCarrier.Methods.Value[0].LocalMethodDefinition)
            && branch.Body.Value[0] is BirSetField { Value.Value: BirCallStatic { Method.Value: "kotlinFunctionObject",
                Args.Value: [BirCallInstance next] } } && next.Method.Value == "physicalNext"
            && next.OwnerType.Value == carrier && next.Ret.Value == new TypeNode.Fqn("System.Object") && !next.MemberRef.IsPresent
            && next.LocalMethodDefinition != null && ReferenceEquals(next.LocalMethodDefinition, localCarrier.Methods.Value[1].LocalMethodDefinition),
            "iterator protocol bypassed its selected physical slot/result or bound MemberRef before the genuine binder");
        var independent = AdapterSource(refs, "IndependentAdapter", protocol.Value, currentDeclarations, externalFunctionRuntime: true);
        Need(!ReferenceEquals(independent, adapter) && !ReferenceEquals(independent.Fields.Value[0], adapter.Fields.Value[0])
            && !roots.SelectMany(root => root.Types.OrEmpty()).Any(type => ReferenceEquals(type, independent)),
            "AdapterSource reused an attached declaration/template instead of returning fresh unattached output");

        var receiver = new BirCallStatic {
            Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Producer")),
            Method = "NextReceiver",
            Ret = carrier, Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>() };
        var projected = (BirCast)protocol.Value.Next(receiver, text);
        Need(ReferenceEquals(((BirCallInstance)projected.E.Value).Recv.Value, receiver)
            && projected.Type.Value == text && !((BirCallInstance)projected.E.Value).MemberRef.IsPresent,
            "result adaptation cloned its actual receiver or guessed an early member reference");

        // The reservation and renderer share the same most-specific provider
        // authority: abstract redeclarations and unrelated defaults suppress it.
        var abstractOwner = new BirInterfaceDefinition { Kind = "interface", Name = "AbstractIterator",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Interfaces = new TypeNode[] { Constructed("IteratorDefault", ownerT) },
            Methods = new[] { Iterator("abstractIterator", Constructed(KotlinIterator, ownerT), true) } };
        var abstractIterator = abstractOwner.Methods.Value.Single();
        var secondDefault = new BirInterfaceDefinition { Kind = "interface", Name = "SecondDefault",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = new[] { Iterator("otherIterator", Constructed(KotlinIterator, ownerT)) } };
        BirClassDefinition NoProvider(string name, params TypeNode[] interfaces) => new() {
            Kind = "class", Name = name, Methods = Array.Empty<BirFunctionDeclaration>(),
            Interfaces = interfaces.Append(Constructed(IEnumerableT, text)).ToArray(),
        };
        // A most-specific abstract redeclaration is the frontend's selection and provides no body; conflicting
        // unrelated defaults are a frontend error, so that class carries no selection at all.
        var abstractBag = NoProvider("AbstractBag", Constructed("AbstractIterator", text));
        abstractBag.IteratorImplementation = Selects("AbstractIterator", abstractIterator);
        var ambiguousBag = NoProvider("AmbiguousBag", Constructed("IteratorDefault", text), Constructed("SecondDefault", text));
        var refusedRoot = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { defaultOwner, abstractOwner, secondDefault, abstractBag, ambiguousBag } };
        var definitions = SupertypeGraph.CollectSource(new[] { refusedRoot });
        var declarations = refusedRoot.Types.Value.ToDictionary(type => type.Name.Value);
        Need(ReserveSlots(definitions["AbstractBag"], definitions, refs, declarations) == null
            && ReserveSlots(definitions["AmbiguousBag"], definitions, refs, declarations) == null,
            "abstract suppression or unrelated-default ambiguity diverged from early slot reservation");
        var genericDefault = Iterator("genericIterator", ownerT);
        var genericOwner = new BirInterfaceDefinition { Kind = "interface", Name = "GenericIteratorDefault",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = new[] { genericDefault } };
        var cursorType = Constructed(KotlinIterator, text);
        var selectedFace = Constructed(genericOwner.Name.Value, cursorType);
        var repeated = NoProvider("RepeatedBag", Constructed(genericOwner.Name.Value, text), selectedFace);
        repeated.Interfaces = repeated.Interfaces.OrEmpty().Append(new TypeNode.Fqn(KotlinCollectionIdentitySynthesis.IterableIdentity)).ToArray();
        repeated.IteratorImplementation = Selects(genericOwner.Name.Value, genericDefault);
        var repeatedRoot = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { genericOwner, repeated } };
        var repeatedSlots = new Dictionary<string, SlotReservation>();
        var repeatedGraph = SupertypeGraph.CollectSource(new[] { repeatedRoot });
        Need(ReserveSlots(repeatedGraph["RepeatedBag"], repeatedGraph, refs,
            repeatedRoot.Types.Value.ToDictionary(type => type.Name.Value), repeatedSlots)?.Elements.Single() == text,
            "a second construction displaced the iteration provider");
        ApplyAll(new[] { repeatedRoot }, refs, (_, _, _) => {}, (_, _) => {}, protocol, currentDeclarations, repeatedSlots);
        var selectedCall = (BirCallInstance)((BirNew)((BirReturn)repeated.Methods.Value[0].Body.Value.Single()).Value.Value).Args.Value.Single();
        Need(selectedCall.OwnerType.Value == selectedFace
            && ReferenceEquals(selectedCall.LocalMethodDefinition, genericDefault.LocalMethodDefinition),
            "physical completion chose a different application of the selected declaring interface");
        var bottomMethod = Iterator("never", new TypeNode.Fqn("kotlin.Nothing"));
        var mixed = NoProvider("Mixed", Constructed(IEnumerableT, integer), Constructed("kotlin.collections.Iterable", text));
        mixed.Methods = new[] { bottomMethod };
        mixed.IteratorImplementation = Selects("Mixed", bottomMethod);
        var bottomRoot = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { mixed } };
        var bottomRoots = new[] { bottomRoot };
        var slots = new Dictionary<string, SlotReservation>();
        Need(ReserveSlots(SupertypeGraph.CollectSource(bottomRoots)["Mixed"], SupertypeGraph.CollectSource(bottomRoots),
            refs, bottomRoot.Types.Value.ToDictionary(t => t.Name.Value), slots)?.Elements.Single() == text,
            "bottom override reserved the delegated native element instead of the Kotlin iterable element");
        bottomMethod.Name = "relocated";
        var namesake = Iterator("never", new TypeNode.Fqn("kotlin.Nothing"));
        namesake.DeclarationId = "iterator-declaration-namesake";
        mixed.Methods = new[] { namesake, bottomMethod };
        bottomMethod.RetKotlinType = default;
        var noAdapter = ApplyAll(bottomRoots, refs, (_, _, _) => {}, (_, _) => {}, protocol, currentDeclarations, slots);
        Need(noAdapter.Count == 0 && bottomRoot.Types.Value.Length == 1
            && mixed.Methods.Value[2].Body.Value.Single() is BirReturn { Value.Value: BirThrowExpression { Value.Value: BirCallInstance call } }
            && call.Method.Value == bottomMethod.Name.Value && call.LocalMethodDefinition != null
            && ReferenceEquals(call.LocalMethodDefinition, bottomMethod.LocalMethodDefinition)
            && namesake.LocalMethodDefinition == null,
            "bottom-only module emitted an adapter or lost the non-returning call during physical binding");
        Console.WriteLine("[owning reverse enumerator] shared selection, frames, ordered actual births, protocol MOVE and native adapter: OK");
    }
}

sealed partial class ReferenceMetadataIndex
{
    // Test-only trusted metadata catalog, using the same validated constructor
    // shape as existing source ABI tests. No fake reflection MethodDef or runtime
    // testing mode: actual producer/ref coverage belongs to the grouped focus.
    internal static ReferenceMetadataIndex CreateIteratorProtocolSourceTestIndex()
    {
        var metadata = new ReferenceDotKtMetadata();
        const string semantic = "kotlin.collections.Iterator", physical = "test.IteratorPhysical";
        metadata.ExistentialPhysicalBySemanticOwner.Add(semantic, physical);
        metadata.Declare(semantic, kind: "interface", kotlin: true).Declare(physical, kind: "interface", kotlin: true);
        foreach (var (source, target, logical, result) in new[] {
            ("hasNext", "physicalHasNext", (TypeNode)new TypeNode.Fqn("System.Boolean"), (TypeNode)new TypeNode.Fqn("System.Boolean")),
            ("next", "physicalNext", (TypeNode)new TypeNode.Tv("type", 0), (TypeNode)new TypeNode.Fqn("System.Object")),
        })
        {
            var identity = "iterator-" + source;
            metadata.Member(semantic, new MemberBinding(semantic, source, 0, null, true, false,
                ParamTypeNodes: Array.Empty<TypeNode>(), ReturnTypeNode: logical, DeclarationId: identity));
            metadata.Member(physical, new MemberBinding(physical, target, 0, null, true, false,
                ParamTypeNodes: Array.Empty<TypeNode>(), ReturnTypeNode: result) { SourceMethodDeclaration = identity });
        }
        return new ReferenceMetadataIndex(new List<ReferenceAssembly> {
            new("iterator-protocol-source-test", "iterator-protocol-source-test", "1", metadata),
        }, Build(new[] { typeof(object).Assembly.Location })._snapshot.CompileRefs).AsFixtureCompileStdlib("iterator-protocol-source-test");
    }
}
