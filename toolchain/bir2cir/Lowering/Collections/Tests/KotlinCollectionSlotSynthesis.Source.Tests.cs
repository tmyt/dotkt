using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using ForwardingTarget = KotlinOverrideSlotBridge.ForwardingTarget;
using SelectedMethodHeader = KotlinOverrideSlotBridge.SelectedMethodHeader;

static partial class KotlinCollectionSlotSynthesis
{
    internal static void SelfTestSource()
    {
        var slotInterfaces = Slots.Select(slot => slot.SlotInterface).ToHashSet(StringComparer.Ordinal);
        static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Owning collection slots: " + message); }
        static TypeNode T(string name) => new TypeNode.Fqn(name);
        static BirFunctionDeclaration Method(string owner, string member, string name, string kind, TypeNode result, params BirParameter[] parameters) => new() {
            Name = name, DeclarationId = "declaration:" + name, Ret = result, Params = parameters, Body = Array.Empty<IBirStatement>(),
            Overrides = new[] { FixtureProtocolEdge(owner, member, kind, parameters.Length) },
        };
        static BirParameter Parameter(TypeNode type, TypeNode source = null) => new() { Name = "value", Type = type,
            KotlinType = source == null ? default : OptionalField<TypeNode>.Of(source) };
        static BirFunctionDeclaration Bridge(IBirTypeDeclaration owner, string name) => owner.Methods.Value.Single(method => method.Name.OrDefault() == name);
        static BirCallInstance Forward(BirFunctionDeclaration bridge)
        {
            BirCallInstance result = null;
            bridge.Visit(node => { if (node is BirCallInstance call) result = call; });
            return result ?? throw new InvalidOperationException("Collection bridge has no forwarding call");
        }
        var any = T("kotlin.Any");
        var boolean = T("kotlin.Boolean");
        var integer = T("System.Int32");
        var text = T("System.String");
        var variable = new TypeNode.Tv("type", 1);
        var contains = Method(Collection, "contains", "selectedContains", "method", boolean, Parameter(integer));
        contains.ExplicitClrName = "physicalContains";
        var collection = new TypeNode.Fqn(Collection, new TypeNode[] { variable });
        var all = Method(Collection, "containsAll", "selectedContainsAll", "method", boolean, Parameter(any, collection));
        var indexed = Method(MutableList, "addAll", "selectedIndexed", "method", boolean, Parameter(integer), Parameter(any, collection));
        var queryOwner = new BirClassDefinition { Name = "Queries", Kind = "class",
            CapturedTypeParams = new[] { new BirTypeParameter { Name = "Outer" } },
            TypeParams = new[] { new BirTypeParameter { Name = "Element" } }, Methods = new[] { contains, all, indexed,
                new BirFunctionDeclaration { Name = "dotkt$slot$contains", Ret = boolean,
                    Params = new[] { Parameter(any) }, Body = Array.Empty<IBirStatement>() } } };
        contains.Overrides.Value[0].Member = "notTheDeclarationName";
        var originals = queryOwner.Methods.Value;
        var omitted = new BirClassDefinition { Name = "NoMethods", Kind = "class", Methods = OptionalField<BirFunctionDeclaration[]>.Null };
        static string SlotId(string owner, string member) => owner + ":" + member;
        BirFunctionDeclaration SlotMethod(string owner, string member, TypeNode result) => new() {
            Name = member, DeclarationId = SlotId(owner, member), Ret = result, Abstract = true,
            Params = Enumerable.Range(0, Slots.Single(slot => slot.SlotInterface == owner && slot.SlotMember == member).Arity)
                .Select(_ => Parameter(any)).ToArray(),
        };
        BirInterfaceDefinition Carrier(string owner, TypeNode result, params string[] members) => new() {
            Name = owner, Kind = "interface", Methods = members.Select(member => SlotMethod(owner, member, result)).ToArray() };
        using var refs = FixtureProtocols(Slots.GroupBy(slot => slot.SlotInterface).Select(group => (IBirTypeDeclaration)
            Carrier(group.Key, any, group.Select(slot => slot.SlotMember).ToArray())).ToArray());
        refs.SetLocalEmittedTypes(slotInterfaces);
        var collectionCarrier = Carrier(CollectionDefaultSlots, boolean, "dotktContains", "dotktContainsAll");
        var file = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { queryOwner, omitted, collectionCarrier,
            Carrier(ListSlots, boolean, "dotktAddAllAt") } };
        var types = file.Types.Value;
        var publications = 0;
        ApplyAll(new[] { file }, refs, _ => false, null, (owner, appended) => {
            publications++;
            Require(ReferenceEquals(owner, queryOwner) && appended.Count == 3
                && owner.Methods.Value.Skip(originals.Length).SequenceEqual(appended, ReferenceEqualityComparer.Instance),
                "append callback did not receive the attached method occurrences");
        });
        var queryBridge = queryOwner.Methods.Value.Single(method => method.ClrInterfaceImpls.OrEmpty()
            .Any(slot => slot.LocalOverrideTarget == SlotId(CollectionDefaultSlots, "dotktContains")));
        Require(queryBridge.DeclarationId.HasValue && queryBridge.GeneratedNameCanMove,
            "slot bridge must participate in final name allocation");
        var query = (BirConditional)((BirReturn)queryBridge.Body.Value[0]).Value.Value;
        var guard = (BirConditional)query.Cond.Value;
        var target = Forward(queryBridge);
        Require(guard.Then.Value is BirConstant { Value.Value: BirLiteral.BooleanLiteral { Value: false } }
            && guard.Else.Value is BirIsInstance { Type.Value: TypeNode.Fqn { Name: "System.Int32" } }
            && query.Else.Value is BirConstant { Value.Value: BirLiteral.BooleanLiteral { Value: false } }
            && target.Args.Value.Single() is BirCast { Type.Value: TypeNode.Fqn { Name: "System.Int32" }, E.Value: BirLocal queryInput }
            && queryInput.Binding.Value == queryBridge.Params.Value[0].Binding.Value,
            "query compatibility must precede the typed argument cast and return the declared miss value");
        Require(target.Method.Value == "physicalContains" && target.DeclarationId.Value == contains.DeclarationId.Value
            && target.LocalMethodDefinition != null && ReferenceEquals(target.LocalMethodDefinition, contains.LocalMethodDefinition)
            && target.OwnerType.Value is TypeNode.Fqn { Name: "Queries", Args: [TypeNode.Tv { I: 0 }, TypeNode.Tv { I: 1 }] }
            && target.Virtual.Value && target.ClrOwnerResolved.Value && target.Sig.Value.Single() == integer
            && queryBridge.PhysicalSlotBridge.Value && queryBridge.Params.Value.Single().Type.Value == any
            && queryBridge.ClrInterfaceImpls.Value.Single().Member.Value == "dotktContains"
            && queryBridge.ClrInterfaceImpls.Value.Single().LocalOverrideTarget == SlotId(CollectionDefaultSlots, "dotktContains"),
            "selected identity, complete captured/own frame or exact descriptor changed");
        var indexedBridge = Bridge(queryOwner, "dotkt$slot$addAllAt");
        var allBridge = Bridge(queryOwner, "dotkt$slot$containsAll");
        Require(Forward(allBridge).Args.Value.Single() is BirLocal allInput && allInput.Binding.Value == allBridge.Params.Value[0].Binding.Value
            && indexedBridge.Params.Value[0].Type.Value == integer && indexedBridge.Params.Value[1].Type.Value == any
            && Forward(indexedBridge).Args.Value is [BirLocal firstInput, BirLocal secondInput]
            && firstInput.Binding.Value == indexedBridge.Params.Value[0].Binding.Value
            && secondInput.Binding.Value == indexedBridge.Params.Value[1].Binding.Value,
            "opaque collection values or the exact leading index acquired an unnecessary cast");
        var methods = queryOwner.Methods.Value;
        queryBridge.Name = "allocatedQueryBridge";
        ApplyAll(new[] { file }, refs, _ => false, null, (_, _) => publications++);
        Require(publications == 1 && ReferenceEquals(queryOwner.Methods.Value, methods) && ReferenceEquals(file.Types.Value, types)
            && queryOwner.Methods.Value.Take(originals.Length).SequenceEqual(originals, ReferenceEqualityComparer.Instance)
            && omitted.Methods.IsNull && queryOwner.Interfaces.Value.Length == 2,
            "repeated execution replaced declarations, changed absence or duplicated interface obligations");

        var never = new BirClassDefinition { Name = "NeverIndex", Kind = "class", Methods = new[] {
            Method(List, "indexOf", "indexOf", "method", T("kotlin.Nothing"), Parameter(text)) } };
        ApplyAll(new[] { new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
            never, Carrier(ListDefaultSlots, integer, "dotktIndexOf") } } }, refs, _ => false, null);
        var index = Bridge(never, "dotkt$slot$indexOf");
        Require(index.Ret.Value == integer && index.ClrInterfaceImpls.Value.Single().Ret.Value == integer
            && index.Body.Value is [BirReturn { Value.Value: BirConditional {
                Then.Value: BirThrowExpression, Else.Value: BirConstant { Value.Value: BirLiteral.IntegerLiteral { Value: -1 } } } }],
            "the local slot declares Int, the selected Nothing arm terminates, and a query miss returns -1");

        var optionalAny = new TypeNode.Nullable(any);
        var remapping = new TypeNode.Fn(false, optionalAny, new TypeNode[] { optionalAny, optionalAny });
        var merge = Method(MutableMap, "merge", "selectedMerge", "method", optionalAny,
            Parameter(text), Parameter(integer), Parameter(remapping));
        var getter = Method(Map, "entries", "allocatedEntriesGetter", "getter", any);
        getter.PropertyName = "entries"; getter.PropertyAccessor = "get";
        var get = Method(Map, "get", "selectedGet", "method", text, Parameter(text));
        var getDefault = Method(Map, "getOrDefault", "selectedDefault", "method", text, Parameter(text), Parameter(text));
        var maps = new BirInterfaceDefinition { Name = "MapDefaults", Kind = "interface", Methods = new[] { merge, getter, get, getDefault } };
        ApplyAll(new[] { new BirFileDeclaration { Types = new IBirTypeDeclaration[] { maps } } }, refs, _ => false, null);
        var mergeBridge = Bridge(maps, "dotkt$slot$dotktMapMerge");
        Require(mergeBridge.ClrInterfaceSlotBridge.Value && TypeNodeDataEquality.Equal(mergeBridge.Params.Value[2].FunctionSignatureType.Value, remapping)
            && mergeBridge.ClrInterfaceImpls.Value.Single().Params.Value[2] is TypeNode.Mod { Req: false }
            && Forward(mergeBridge).Args.Value[2] is BirCast { E.Value: BirLocal mergeInput }
            && mergeInput.Binding.Value == mergeBridge.Params.Value[2].Binding.Value,
            "map remapping lost its callable discriminator or declaration-owned input cast");
        var getterCall = Forward(Bridge(maps, "dotkt$slot$dotktMapEntries"));
        Require(getterCall.Method.Value == "entries" && getterCall.Prop.Value == "get"
            && getterCall.PropertyName.Value == "entries" && getterCall.PropertyAccessor.Value == "get",
            "map accessor forwarding lost its semantic property identity");
        var defaultBridge = Bridge(maps, "dotkt$slot$dotktMapGetOrDefault");
        Require(((BirConditional)((BirReturn)Bridge(maps, "dotkt$slot$dotktMapGet").Body.Value[0]).Value.Value).Else.Value
                is BirConstant { Value.Value: BirLiteral.NullLiteral }
            && ((BirConditional)((BirReturn)defaultBridge.Body.Value[0]).Value.Value).Else.Value is BirLocal defaultInput
            && defaultInput.Binding.Value == defaultBridge.Params.Value[1].Binding.Value, "map query miss values lost null/default operand selection");

        var sourceSize = Method(List, "size", "allocatedSize", "getter", integer);
        sourceSize.PropertyName = "size"; sourceSize.PropertyAccessor = "get";
        sourceSize.Abstract = true; sourceSize.FakeOverride = true;
        sourceSize.Body = default;
        var sourceIterator = Method(List, "iterator", "allocatedIterator", "method", T("kotlin.collections.Iterator"));
        var iteratorEdge = sourceIterator.Overrides.Value.Single();
        sourceIterator.Overrides = new[] { new BirOverride { Owner = T("InheritedReadView"),
            Member = "iterator", Kind = "method", Arity = 0, InheritedTargets = new[] { new BirInheritedOverrideTarget {
                Owner = iteratorEdge.Owner, DeclarationId = iteratorEdge.DeclarationId, Indirect = true,
            } } } };
        sourceIterator.Abstract = true; sourceIterator.FakeOverride = true; sourceIterator.Body = default;
        var sourceReads = new BirClassDefinition { Name = "SourceReads", Kind = "class", Methods = new[] { sourceSize, sourceIterator } };
        var sameNames = new BirClassDefinition { Name = "UnrelatedReads", Kind = "class", Methods = new[] {
            new BirFunctionDeclaration { Name = "size", Ret = integer, Overrides = new[] {
                FixtureProtocolEdge(List, "size", "getter", 0) with { DeclarationId = "different-declaration" } } },
            new BirFunctionDeclaration { Name = "iterator", Ret = any, Overrides = new[] {
                FixtureProtocolEdge(List, "iterator", "method", 0) with {
                    Owner = new TypeNode.Fqn(List) { KotlinAssembly = "Foreign" } } } } } };
        ApplyAll(new[] { new BirFileDeclaration { Types = new IBirTypeDeclaration[] { sourceReads, sameNames,
            new BirInterfaceDefinition { Name = "DotKt.Runtime.CompilerServices.KotlinListReadSlots", Kind = "interface", Methods = new[] {
                SlotMethod("DotKt.Runtime.CompilerServices.KotlinListReadSlots", "dotktSourceSize", integer),
                SlotMethod("DotKt.Runtime.CompilerServices.KotlinListReadSlots", "dotktSourceIterator", any) } } } } }, refs, _ => false, null);
        var sizeCall = Forward(Bridge(sourceReads, "dotkt$slot$sourceSize"));
        var iteratorCall = Forward(Bridge(sourceReads, "dotkt$slot$sourceIterator"));
        Require(sizeCall.PropertyName.Value == "size" && sizeCall.Prop.Value == "get"
            && sizeCall.DeclarationId.Value == sourceSize.DeclarationId.Value && sizeCall.Virtual.Value
            && sizeCall.LocalMethodDefinition != null && ReferenceEquals(sizeCall.LocalMethodDefinition, sourceSize.LocalMethodDefinition)
            && iteratorCall.DeclarationId.Value == sourceIterator.DeclarationId.Value
            && iteratorCall.LocalMethodDefinition != null && ReferenceEquals(iteratorCall.LocalMethodDefinition, sourceIterator.LocalMethodDefinition)
            && iteratorCall.Method.Value == "allocatedIterator" && iteratorCall.Virtual.Value
            && refs.CollectionProtocols.Reached(sourceSize.Overrides.Value).Single().Role.SourceRead
            && refs.CollectionProtocols.Reached(sourceIterator.Overrides.Value).Single().Role.SourceRead
            && sameNames.Methods.Value.Length == 2,
            "source read slots must use selected Kotlin declarations, not native faces or matching member names");

        var inheritedReads = new SourceDefinition(sameNames);
        var inheritedIterator = Method(List, "iterator", "inheritedIterator", "method", any);
        inheritedIterator.Overrides = inheritedIterator.Overrides.Value.Append(
            FixtureProtocolEdge(MutableIterable, "iterator", "method", 0)).ToArray();
        var selectedReads = new[] { new SourceTarget(
            ForwardingTarget.Local(new TypeNode.Fqn("SelectedBase"), inheritedIterator, inheritedIterator.Name.Value),
            SelectedMethodHeader.FromSource(inheritedIterator), true, inheritedIterator.Overrides.Value) };
        var noDefinitions = new Dictionary<string, SourceDefinition>();
        Require(TryResolveSourceImplementation(inheritedReads, Slots.Single(slot => slot.SlotMember == "dotktSourceIterator"),
                noDefinitions, selectedReads, refs, out _, null)
            && !TryResolveSourceImplementation(inheritedReads, Slots.Single(slot => slot.SlotMember == "dotktIterator"),
                noDefinitions, selectedReads, refs, out _, null),
            "a source-read-only inherited fact must not authorize unrelated mutable iterator dispatch");

        var inheritedSizeHeader = SelectedMethodHeader.FromSource(sourceSize);
        inheritedSizeHeader.ExplicitClrName = inheritedSizeHeader.Name;
        var inheritedSize = new SourceTarget(
            ForwardingTarget.Local(new TypeNode.Fqn("SelectedBase"), sourceSize, inheritedSizeHeader.Name.Value),
            inheritedSizeHeader, true, sourceSize.Overrides.Value, Array.Empty<TypeNode>());
        BirFunctionDeclaration BuildBridge(SourceDefinition owner, string member, SourceTarget target, IBirTypeDeclaration carrier)
        {
            var slot = Slots.Single(role => role.SlotMember == member);
            return SourceBridge(owner, slot, target, new Dictionary<string, SourceDefinition> {
                [slot.SlotInterface] = new(carrier) },
                refs.CompilerRuntimeInstanceSlot(slot.SlotInterface, slot.SlotMember, slot.Arity), refs, null);
        }
        BirCallInstance SizeCall(SourceTarget target) => Forward(BuildBridge(inheritedReads, "dotktSourceSize", target,
            Carrier("DotKt.Runtime.CompilerServices.KotlinListReadSlots", integer, "dotktSourceSize")));
        var inheritedSizeCall = SizeCall(inheritedSize);
        Require(inheritedSizeCall.OwnerType.Value is TypeNode.Fqn { Name: "SelectedBase" }
            && inheritedSizeCall.PropertyName.Value == "size" && inheritedSizeCall.Prop.Value == "get"
            && inheritedSizeCall.DeclarationId.Value == sourceSize.DeclarationId.Value && inheritedSizeCall.Virtual.Value
            && ReferenceEquals(inheritedSizeCall.LocalMethodDefinition, RuntimeMethodDefinitions.IdentityOf(sourceSize)),
            "the closed inherited size getter lost its selected declaration, accessor or virtual dispatch");

        var count = refs.CoreType("System.Collections.ICollection").GetProperty("Count").GetMethod;
        var exact = ClrMemberReferences.MemberRefOf(refs, slotInterfaces, count, MemberRefNode.Kinds.Method, count.DeclaringType, []);
        var getterHeader = inheritedSizeHeader.Copy();
        getterHeader.ExplicitClrName = count.Name;
        var getterTarget = SizeCall(inheritedSize with { Forward = new ForwardingTarget.Exact(exact), Method = getterHeader });
        Require(refs.ResolveSelectedMethod(getterTarget.MemberRef.Value) == count && getterTarget.Method.Value == count.Name && getterTarget.Virtual.Value
            && !getterTarget.DeclarationId.HasValue && getterTarget.LocalMethodDefinition == null,
            "collection getter lost its selected native accessor");

        var inheritedMethod = Method(Collection, "contains", "baseContains", "method", boolean, Parameter(variable));
        var baseType = new BirClassDefinition { Name = "Parent", Kind = "class", TypeParams = new[] {
                new BirTypeParameter { Name = "Outer" }, new BirTypeParameter { Name = "Element" } }, Methods = new[] { inheritedMethod } };
        var child = new BirClassDefinition { Name = "Child", Kind = "class", Base = new TypeNode.Fqn("Parent", new[] { text, integer }),
            Methods = Array.Empty<BirFunctionDeclaration>() };
        ApplyAll(new[] { new BirFileDeclaration { Types = new IBirTypeDeclaration[] { child, baseType, collectionCarrier } } }, refs, _ => false, null);
        Require(child.Methods.Value.Length == 0 && baseType.Methods.Value.Length == 2,
            "a not-yet-visited local base no longer supplies its exact inherited slot");

        var objectResult = T("System.Object");
        var selected = Method(Collection, "contains", "selectedReference", "method", objectResult, Parameter(any));
        selected.RetKotlinType = T("kotlin.Nothing");
        var row = new SourceTarget(new ForwardingTarget.Kotlin(new TypeNode.Fqn("ReferenceOwner", new[] { text }),
            selected.Name.Value, "reference-exact-id"), SelectedMethodHeader.FromSource(selected), true,
            selected.Overrides.Value, new TypeNode[] { new TypeNode.Tv("type", 0) }, new TypeNode[] { new TypeNode.Nullable(text) });
        BirFunctionDeclaration ContainsBridge(SourceTarget target) =>
            BuildBridge(new SourceDefinition(queryOwner), "dotktContains", target, collectionCarrier);
        var closedBridge = ContainsBridge(row);
        var closedCall = Forward(closedBridge);
        var closedGuard = (BirConditional)((BirConditional)((BirReturn)closedBridge.Body.Value[0]).Value.Value).Cond.Value;
        Require(closedCall.CalleeParams.Value.Single() == new TypeNode.Tv("type", 0) && closedCall.DynRet.Value == objectResult
            && closedBridge.Ret.Value == boolean
            && closedBridge.Body.Value is [BirReturn { Value.Value: BirConditional { Then.Value: BirThrowExpression } }]
            && closedCall.DeclarationId.Value == "reference-exact-id" && closedCall.LocalMethodDefinition == null
            && closedGuard.Then.Value is BirConstant { Value.Value: BirLiteral.BooleanLiteral { Value: true } }
            && closedGuard.Else.Value is BirIsInstance { Type.Value: TypeNode.Nullable { Of: TypeNode.Fqn { Name: "System.String" } } },
            "closed selected-header signature, identity or query source bound was reconstructed from physical slots");
        var native = refs.CoreType("System.Collections.IList").GetMethod("Contains");
        var nativeOwner = new TypeNode.Fqn(native.DeclaringType.FullName) { Assembly = native.DeclaringType.Assembly.GetName().Name };
        var key = refs.NativeMethodKeyOf(native);
        var nativeCall = Forward(ContainsBridge(row with {
            Forward = new ForwardingTarget.Native(nativeOwner, native.Name, key),
            Method = SelectedMethodHeader.FromSource(Method(Collection, "contains", native.Name, "method", boolean, Parameter(any))),
            DeclarationSignature = [objectResult],
        }));
        Require(nativeCall.NativeMethodKey.Value == key && nativeCall.OwnerType.Value == nativeOwner && nativeCall.Virtual.Value
            && !nativeCall.DeclarationId.HasValue && nativeCall.LocalMethodDefinition == null,
            "collection method lost its selected native key");
        Console.WriteLine("[owning collection slots] self-test OK (selected declarations, query barriers, captured frames, opaque arguments, map callbacks, inherited slots, exact metadata)");
    }
}
