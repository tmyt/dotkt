using System;
using System.Linq;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;

sealed partial class ReferenceMetadataIndex
{
    static void SelfTestSourceHierarchyFrames()
    {
        var catalog = new ReferenceDotKtMetadata();
        // The catalog plays the compile stdlib: these unscoped spellings are compiler vocabulary.
        var index = Build(Array.Empty<string>()).WithFixtureReference("probe", catalog).AsFixtureCompileStdlib("probe");
        var physicalOf = new Dictionary<string, string>(StringComparer.Ordinal);
        void Declare(string semantic, string physical, int arity, string owner = null, int captured = 0)
        {
            physicalOf[semantic] = physical;
            catalog.Declare(physical, arity: arity, kotlin: true, sourceName: semantic);
            if (owner != null)
            {
                catalog.InnerCapturedCount[physical] = captured;
                catalog.InnerSemanticOwner[physical] = physicalOf[owner];
            }
            index.ReindexFixtureReference("probe");
        }
        Declare("probe.Outer", "probe.Outer`1", 1);
        Declare("probe.Outer.Middle", "probe.Outer`1+Middle`1", 2, "probe.Outer", 1);
        Declare("probe.Outer.Middle.Inner", "probe.Outer`1+Middle`1+Inner`1", 3, "probe.Outer.Middle", 2);
        Declare("probe.Outer.Captured", "probe.Outer`1+Captured", 1, "probe.Outer", 1);
        var middle = index.SourceHierarchyFrame("probe.Outer.Middle");
        var inner = index.SourceHierarchyFrame("probe.Outer`1+Middle`1+Inner`1");
        if (!middle.PhysicalOrder.SequenceEqual(new[] { 1, 0 })
            || !inner.PhysicalOrder.SequenceEqual(new[] { 2, 1, 0 })
            || !index.SourceHierarchyFrame("probe.Outer.Captured").PhysicalOrder.SequenceEqual(new[] { 0 }))
            throw new InvalidOperationException("Source hierarchy lost declared inner capture ordering");
        const string innerName = "probe.Outer`1+Middle`1+Inner`1";
        var variables = Enumerable.Range(0, 3).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray();
        var expectedBase = new TypeNode.Fqn("probe.Holder`1", new TypeNode[] {
            new TypeNode.Fqn(innerName, variables),
        });
        catalog.PhysicalTypeShapes[innerName] = new ReferenceTypeShape(
            3, "class", expectedBase, Array.Empty<TypeNode.Fqn>());
        if (!index.TryReferenceSourceTypeShape(new TypeNode.Fqn(innerName), out var arity,
                out var restoredBase, out _) || arity != 3 || restoredBase != expectedBase)
            throw new InvalidOperationException("Source hierarchy lost nested constructed argument restoration");
        var sourceBase = new TypeNode.Fqn("probe.Holder`1", new TypeNode[] {
            new TypeNode.Fqn("probe.Outer.Middle.Inner", variables.Reverse().ToArray()),
        });
        catalog.PhysicalTypeShapes[innerName] = new ReferenceTypeShape(
            3, "class", expectedBase, Array.Empty<TypeNode.Fqn>(),
            new TypeHierarchyMetadata(Base: sourceBase));
        if (!index.TryReferenceSourceTypeShape(new TypeNode.Fqn(innerName), out _, out restoredBase, out _)
            || restoredBase != expectedBase)
            throw new InvalidOperationException("Source hierarchy reordered an already-source carrier edge");
        Declare("probe.Wide", "probe.Wide`2", 2);
        Declare("probe.Wide.Middle", "probe.Wide`2+Middle`2", 4, "probe.Wide", 2);
        Declare("probe.Wide.Middle.Inner", "probe.Wide`2+Middle`2+Inner`2", 6, "probe.Wide.Middle", 4);
        if (!index.SourceHierarchyFrame("probe.Wide.Middle.Inner").PhysicalOrder
                .SequenceEqual(new[] { 4, 5, 2, 3, 0, 1 }))
            throw new InvalidOperationException("Source hierarchy reversed parameters within an enclosing owner");
        var wideArguments = Enumerable.Range(0, 6).Select(i => (TypeNode)new TypeNode.Fqn("Argument" + i)).ToArray();
        var declarationArguments = index.SourceDeclarationArguments(TypeJson.Write(
            new TypeNode.Fqn("probe.Wide.Middle.Inner", wideArguments)));
        if (!declarationArguments.Select(TypeJson.Read).SequenceEqual(
                new[] { 4, 5, 2, 3, 0, 1 }.Select(i => wideArguments[i])))
            throw new InvalidOperationException("Default carrier lost declaration argument ordering within nested groups");
        // Same path and flattened width, different enclosing groups in the selected producer.
        var selected = new ReferenceDotKtMetadata()
            .Declare("probe.Wide`1", arity: 1, kotlin: true, sourceName: "probe.Wide")
            .Declare("probe.Wide`1+Middle`2", arity: 3, kotlin: true, sourceName: "probe.Wide.Middle")
            .Declare("probe.Wide`1+Middle`2+Inner`3", arity: 6, kotlin: true, sourceName: "probe.Wide.Middle.Inner");
        selected.InnerCapturedCount["probe.Wide`1+Middle`2+Inner`3"] = 3;
        selected.InnerSemanticOwner["probe.Wide`1+Middle`2+Inner`3"] = "probe.Wide`1+Middle`2";
        selected.InnerCapturedCount["probe.Wide`1+Middle`2"] = 1;
        selected.InnerSemanticOwner["probe.Wide`1+Middle`2"] = "probe.Wide`1";
        index._assembliesByName.Add("Selected", new ReferenceAssembly(null, "Selected", "1.0", selected));
        var scoped = new TypeNode.Fqn("probe.Wide`1+Middle`2+Inner`3", wideArguments) { KotlinAssembly = "Selected" };
        var local = new TypeNode.Fqn("probe.Wide.Middle.Inner", [wideArguments[0]]);
        var order = new InnerApplicationOrder(new[] { new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Name = local.Name, Kind = "class", TypeParams = new[] { new BirTypeParameter { Name = "T" } } },
        } } }, index);
        if (!order.DeclarationArguments(scoped).SequenceEqual(new[] { 5, 3, 4, 0, 1, 2 }.Select(i => wideArguments[i]))
            || !order.DeclarationArguments(scoped with { KotlinAssembly = null, Assembly = "Selected" }).SequenceEqual(wideArguments))
            throw new InvalidOperationException("Inner application used a namesake's enclosing frame or reordered a CLR TypeSpec");
        if (!order.DeclarationArguments(local).SequenceEqual(local.Args))
            throw new InvalidOperationException("A local nested declaration acquired the enclosing frame of a referenced namesake");
        selected.PhysicalTypeShapes[scoped.Name] = new(6, "class", null, []);
        selected.NullableFrames[scoped.Name] = new(6, []);
        selected.NullableFrames["probe.Wide`1+Middle`2"] = new(3, []);
        selected.NullableFrames["probe.Wide`1"] = new(1, []);
        var captureTypes = index.CaptureParameterTypes(new MemberBinding("Producer", "Capture", 1, null, false, true),
            new Dictionary<string, NullableRepresentationFrame>());
        var witnessArguments = ((TypeNode.Fqn)captureTypes.Slot(scoped)).Args;
        if (!witnessArguments.SequenceEqual(order.DeclarationArguments(scoped)))
            throw new InvalidOperationException("Captured parameter type is not in the selected TypeDef's declaration order");
        Declare("probe.NullableOuter", "probe.NullableOuter`1", 1);
        Declare("probe.NullableOuter.Inner", "probe.NullableOuter`1+Inner`2", 3, "probe.NullableOuter", 1);
        const string nullableName = "probe.NullableOuter`1+Inner`2";
        catalog.NullableFrames[nullableName] = new NullableRepresentationFrame(2, new[] { 1 });
        index.ReindexFixtureReference("probe");
        var application = index.SourceHierarchyFrame(nullableName);
        var sourceUse = new TypeNode.Fqn(nullableName, new TypeNode[] {
            new TypeNode.Tv("method", 1), new TypeNode.Tv("method", 0),
        });
        var physicalUse = new TypeNode.Fqn("probe.NullableOuter.Inner", new TypeNode[] {
            new TypeNode.Tv("method", 0), new TypeNode.Tv("method", 1), new TypeNode.Tv("method", 2),
        });
        if (!index.SemanticDeclarationDescribesCall(sourceUse, physicalUse))
            throw new InvalidOperationException("Declaration validation lost nested source/application correspondence");
        if (!index.SourceArgumentsOfPhysicalOwner(physicalUse).SequenceEqual(sourceUse.Args))
            throw new InvalidOperationException("Late source hierarchy retained nullable companion arguments");
        if (!index.SemanticDeclarationDescribesCall(sourceUse,
                new TypeNode.Fqn("probe.NullableOuter.Inner", sourceUse.Args))
            || index.SemanticDeclarationDescribesCall(sourceUse,
                new TypeNode.Fqn(physicalUse.Name, new TypeNode[] {
                    new TypeNode.Tv("method", 0), new TypeNode.Tv("method", 3), new TypeNode.Tv("method", 2),
                })))
            throw new InvalidOperationException("Declaration validation confused a classifier spelling with a different argument");
        if (application.SemanticVariable(new TypeNode.Tv("type", 1)) != new TypeNode.Tv("type", 0)
            || application.SemanticVariable(new TypeNode.Tv("type", 2)) != new TypeNode.Nullable(new TypeNode.Tv("type", 0)))
            throw new InvalidOperationException("Source hierarchy lost explicit frame roles in application order");
        if (!index.SourceDeclarationArguments(TypeJson.Write(sourceUse)).Select(TypeJson.Read)
                .SequenceEqual(sourceUse.Args.Reverse()))
            throw new InvalidOperationException("Default carrier treated nullable companions as source arguments");
        const string storageName = "probe.StorageOuter`2+Inner`2";
        Declare("probe.StorageOuter", "probe.StorageOuter`2", 2);
        Declare("probe.StorageOuter.Inner", storageName, 4, "probe.StorageOuter", 1);
        catalog.NullableFrames["probe.StorageOuter`2"] =
            new NullableRepresentationFrame(1, Array.Empty<int>(), storageIndices: new[] { 0 });
        catalog.NullableFrames[storageName] =
            new NullableRepresentationFrame(2, new[] { 1 }, new[] { 0, 3, 1, 2 }, storageIndices: new[] { 0 });
        index.ReindexFixtureReference("probe");
        if (!index.SourceDeclarationArguments(TypeJson.Write(new TypeNode.Fqn(storageName, sourceUse.Args)))
                .Select(TypeJson.Read).SequenceEqual(sourceUse.Args.Reverse()))
            throw new InvalidOperationException("Default carrier lost ordinary slots among reordered storage companions");
        var carrierBase = new TypeNode.Fqn("probe.Holder`1", new TypeNode[] {
            new TypeNode.Nullable(new TypeNode.Tv("type", 1)),
        });
        catalog.PhysicalTypeShapes[nullableName] = new ReferenceTypeShape(
            3, "class", null, Array.Empty<TypeNode.Fqn>(), new TypeHierarchyMetadata(Base: carrierBase));
        if (!index.TryReferenceSourceTypeShape(new TypeNode.Fqn(nullableName), out var sourceArity, out var nullableBase, out _)
            || sourceArity != 2 || nullableBase != new TypeNode.Fqn("probe.Holder`1", new TypeNode[] {
                new TypeNode.Nullable(new TypeNode.Tv("type", 0)),
            }))
            throw new InvalidOperationException("Source carrier retained declaration order instead of application order");

        const string inheritedOwner = "probe.InheritedSlots";
        const string slotOwner = "probe.Slots`1";
        var closed = new TypeNode.Fqn("System.String");
        var methodVariable = new TypeNode.Tv("method", 0);
        var nominal = new TypeNode.Fqn("probe.Box`2", [new TypeNode.Tv("type", 0), methodVariable]);
        var parameter = TypeNode.Array.General(nominal with { Assembly = "ClrOwner" }, 2);
        var result = TypeNode.Array.General(nominal with { KotlinAssembly = "KotlinOwner" }, 2);
        var sourceReturn = new TypeNode.Fqn("probe.Box`2", [nominal, result]) { KotlinAssembly = "Producer" };
        index._declarationById["producer-return"] = new(slotOwner, "Read", 0, null, false, true,
            DeclarationSemanticReturn: sourceReturn) {
            DeclaringReference = new("Producer", slotOwner, Guid.Empty),
        };
        if (!TypeNodeDataEquality.Equal(index.DeclarationSourceReturn("producer-return"), sourceReturn))
            throw new InvalidOperationException("Imported source return changed the resolved semantic signature");
        catalog.Declare(inheritedOwner, shape: new(0, "class", new TypeNode.Fqn(slotOwner, [closed]), []))
            .Declare(slotOwner, arity: 1);
        index.ReindexFixtureReference("probe");
        index._declarationById["slots-read"] = new(slotOwner, "Read", 1, null, false, false, MethodArity: 1,
            ParamTypeNodes: [parameter], ReturnTypeNode: result, DeclarationId: "slots-read", DeclarationPhysicalOwner: slotOwner)
            { SignatureParameters = [parameter] };
        if (!index.TryNullableSlotsOfReachedDeclaration(new TypeNode.Fqn(inheritedOwner), ["slots-read"], null, false, 1, 1,
                includeClosedPropertyReturn: false, includeUnchanged: true, out var returned, out var parameters, out var refusals, out var slot)
            || !TypeNodeDataEquality.Equal(SupertypeGraph.SubstOwnerTvs(returned, slot.AppliedArguments([])),
                TypeNode.Array.General(nominal with { KotlinAssembly = "KotlinOwner", Args = [closed, methodVariable] }, 2))
            || parameters is not [var input]
            || !TypeNodeDataEquality.Equal(SupertypeGraph.SubstOwnerTvs(input, slot.AppliedArguments([])),
                TypeNode.Array.General(nominal with { Assembly = "ClrOwner", Args = [closed, methodVariable] }, 2))
            || refusals is not [false])
            throw new InvalidOperationException("Inheritance substitution lost declaration scope, array shape or the method frame");
        var reflective = new TypeNode.Fn(false, new TypeNode.Tv("type", 0), [methodVariable]) { Reflective = true };
        if (!TypeNodeDataEquality.Equal(SupertypeGraph.SubstOwnerTvs(reflective, [closed]), reflective with { Ret = closed }))
            throw new InvalidOperationException("Owner substitution lost reflective function identity");
    }
}
