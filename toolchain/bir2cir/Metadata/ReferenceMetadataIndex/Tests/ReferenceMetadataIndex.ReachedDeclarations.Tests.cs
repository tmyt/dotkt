using System;
using System.Linq;
using DotKt.Bir;

sealed partial class ReferenceMetadataIndex
{
    // A use or edge names its selected declaration; the reader locates that declaration's TypeDef from the queried
    // owner and states its slots in the queried owner's own frame. Nothing is selected by member name: a namesake
    // declared nearer than the selected declaration is not an answer.
    static void SelfTestReachedDeclarations()
    {
        var index = Build(Array.Empty<string>());
        TypeNode owner0 = new TypeNode.Tv("type", 0);
        var text = new TypeNode.Fqn("System.String");
        TypeNode Box(TypeNode argument) => new TypeNode.Fqn("probe.Box`1", [argument]);
        const string baseName = "probe.Base`1", midName = "probe.Mid`1", leafName = "probe.Leaf";
        const string otherName = "probe.Other`1", splitName = "probe.Split";
        var catalog = new ReferenceDotKtMetadata();
        void Shape(string name, int arity, string kind, params TypeNode.Fqn[] interfaces) =>
            catalog.Declare(name, arity: arity, kind: kind, shape: new(arity, kind, null, interfaces));
        // Reflection lists interfaces transitively, so Leaf reaches Base both through Mid and directly.
        Shape(baseName, 1, "interface");
        Shape(otherName, 1, "interface");
        Shape(midName, 1, "interface", new TypeNode.Fqn(baseName, [Box(owner0)]));
        Shape(leafName, 0, "class", new TypeNode.Fqn(midName, [text]), new TypeNode.Fqn(baseName, [Box(text)]),
            new TypeNode.Fqn(otherName, [text]));
        Shape(splitName, 0, "class", new TypeNode.Fqn(midName, [text]), new TypeNode.Fqn(baseName, [text]));
        index.WithFixtureReference("Probe", catalog).AsFixtureCompileStdlib("Probe");
        MemberBinding Declare(string physicalOwner, string id, string name, string accessor = null) =>
            index._snapshot.DeclarationById[id] = new MemberBinding(physicalOwner, name, 0, null, true, false,
                ParamTypeNodes: [], ReturnTypeNode: owner0, NullableGenericRet: new TypeNode.Nullable(owner0),
                AccessorKind: accessor, DeclarationId: id, DeclarationPhysicalOwner: physicalOwner, IsVirtual: true)
                { SignatureParameters = [] };
        Declare(baseName, "base-read", "Read");
        Declare(midName, "mid-read", "Read");
        Declare(otherName, "other-read", "Read");
        Declare(baseName, "base-value", "get_value", "get");
        var leaf = new TypeNode.Fqn(leafName);

        TypeNode Read(TypeNode.Fqn queried, string accessor, params string[] declarations) =>
            index.TryNullableSlotsOfReachedDeclaration(queried, declarations, accessor, false, 0, 0, true, false,
                out var declared, out _, out _, out var selected) && declared != null
                ? SupertypeGraph.SubstOwnerTvs(declared, selected.AppliedArguments(queried.Args) ?? []) : null;
        if (!TypeNodeDataEquality.Equal(Read(leaf, null, "base-read"), new TypeNode.Nullable(Box(text))))
            throw new InvalidOperationException("Reached declaration lost the frame composed along its supertype path");
        if (!TypeNodeDataEquality.Equal(Read(new TypeNode.Fqn(midName, [owner0]), null, "base-read"),
                new TypeNode.Nullable(Box(owner0))))
            throw new InvalidOperationException("Reached declaration was not stated in the queried owner's own frame");
        if (!TypeNodeDataEquality.Equal(Read(leaf, null, "base-read", "mid-read"), new TypeNode.Nullable(text)))
            throw new InvalidOperationException("An overridden declaration met on a transitive interface path displaced its override");
        if (Read(leaf, null, "mid-read", "other-read") != null)
            throw new InvalidOperationException("Two unrelated selected declarations were reconciled instead of refused");
        if (Read(new TypeNode.Fqn(splitName), null, "base-read") != null)
            throw new InvalidOperationException("Paths reaching one declaration in different frames were reconciled instead of refused");
        if (Read(leaf, "get", "base-read") != null || Read(leaf, "set", "base-value") != null
            || Read(leaf, "get", "base-value") == null)
            throw new InvalidOperationException("A reached declaration answered for a different accessor role");
        // A namesake on the queried owner itself is not the selected declaration.
        Declare(leafName, "leaf-read", "Read");
        if (!TypeNodeDataEquality.Equal(Read(leaf, null, "base-read"), new TypeNode.Nullable(Box(text))))
            throw new InvalidOperationException("A nearer namesake answered for the selected declaration");
        if (Read(leaf, null, "unknown-declaration") != null)
            throw new InvalidOperationException("An unindexed declaration was answered");
        var integer = new TypeNode.Fqn("kotlin.Int");
        const string closedName = "probe.ClosedIntView";
        Shape(closedName, 0, "interface", new TypeNode.Fqn(baseName, [integer]));
        const string exchangeId = "base-exchange";
        index._snapshot.DeclarationById[exchangeId] = new MemberBinding(baseName, "Exchange", 1, null, true, false,
            ParamTypeNodes: [owner0], ReturnTypeNode: owner0, NullableGenericRet: new TypeNode.Nullable(owner0),
            NullableGenericParams: [new TypeNode.Nullable(owner0)], DeclarationId: exchangeId, DeclarationPhysicalOwner: baseName);
        index.ReindexFixtureReference("Probe");
        if (!index.TryNullableSlotsOfReachedDeclaration(new TypeNode.Fqn(closedName), [exchangeId], null, false,
                1, 0, false, true, out var exchangeReturn, out var exchangeParameters, out _, out var exchangeOwner)
            || exchangeReturn != new TypeNode.Nullable(owner0)
            || exchangeParameters is not [TypeNode.Nullable { Of: TypeNode.Tv { Scope: "type", I: 0 } }]
            || exchangeOwner.AppliedArguments([]) is not [TypeNode.Fqn { Name: "kotlin.Int" }])
            throw new InvalidOperationException("A reached nullable slot was closed before erasure in its declaring frame");
        // A Kotlin TypeDef that owns a physical MethodDef for a declaration it only inherits publishes it under the
        // projection identity of that selection on that owner. The walk reaches it before the source declaration.
        const string viewName = "probe.View`1", viewLeafName = "probe.ViewLeaf";
        Shape(viewName, 1, "interface", new TypeNode.Fqn(baseName, [Box(owner0)]));
        Shape(viewLeafName, 0, "class", new TypeNode.Fqn(viewName, [text]), new TypeNode.Fqn(baseName, [Box(text)]));
        index.ReindexFixtureReference("Probe");
        var projectionId = DeclarationIdentityBinding.InheritedProjectionId(viewName, ["base-read"]);
        var projection = new MemberBinding(viewName, "Read", 0, null, true, false,
            ParamTypeNodes: [], ReturnTypeNode: owner0, NullableGenericRet: new TypeNode.Nullable(owner0),
            DeclarationPhysicalOwner: viewName, IsVirtual: true)
            { SignatureParameters = [], PublishedPhysicalId = projectionId };
        index._snapshot.PublishedMethodById[projectionId] = new() { [new DeclaringReference("Probe", viewName, Guid.Empty)] = projection };
        var viewLeaf = new TypeNode.Fqn(viewLeafName);
        if (!TypeNodeDataEquality.Equal(Read(viewLeaf, null, "base-read"), new TypeNode.Nullable(text)))
            throw new InvalidOperationException("A published inherited projection was passed over for its source declaration");
        if (!TypeNodeDataEquality.Equal(Read(viewLeaf, null, "base-read", "other-read"), new TypeNode.Nullable(Box(text))))
            throw new InvalidOperationException("A projection published for one selection answered for another");
        var stdlibView = new DeclaringReference("Probe", viewName, Guid.Empty);
        var decoyView = new DeclaringReference("DecoyProbe", viewName, Guid.Empty);
        var namesake = new ReferenceDotKtMetadata();
        const string relocated = "probe.Container.View";
        namesake.Declare(viewName, arity: 1, kind: "interface", kotlin: true, sourceName: relocated,
            shape: new(1, "interface", null, []));
        index.WithFixtureReference("DecoyProbe", namesake);
        var stdlibProjection = projection with { DeclaringReference = stdlibView };
        var decoyProjection = projection with { DeclaringReference = decoyView, Name = "NamesakeRead" };
        index._snapshot.PublishedMethodById[projectionId][stdlibView] = stdlibProjection;
        index._snapshot.PublishedMethodById[projectionId][decoyView] = decoyProjection;
        var vocabularyView = new TypeNode.Fqn(viewName, [text]);
        if (index.FindReachedDeclaration(vocabularyView, ["base-read"], out var vocabularySlot) != SlotLookup.Declared
            || !ReferenceEquals(vocabularySlot.Declaration, stdlibProjection))
            throw new InvalidOperationException("A namesake assembly displaced the selected stdlib's inherited projection");
        if (index.InheritedProjectionsOn(vocabularyView with { KotlinAssembly = "DecoyProbe" }, ["base-read"])
                is not [var decoySlot] || !ReferenceEquals(decoySlot, decoyProjection))
            throw new InvalidOperationException("A scoped view could not read its own published projection");
        var kotlinView = new TypeNode.Fqn(relocated, [text]) { KotlinAssembly = "DecoyProbe" };
        if (index.InheritedMethodIdentity(kotlinView, ["base-read"]) != projectionId
            || index.InheritedProjectionsOn(kotlinView, ["base-read"]) is not [var relocatedSlot]
            || !ReferenceEquals(relocatedSlot, decoyProjection))
            throw new InvalidOperationException("A relocated Kotlin view lost its TypeDef's inherited projection");
        try
        {
            index.FindReachedDeclaration(leaf, Array.Empty<string>(), out _);
            throw new InvalidOperationException("A lookup naming no selected declaration was answered");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("names no selected declaration")) { }
        Console.WriteLine("[reached declarations] self-test OK (frame composition, override dominance, conflicts, role, namesake, scoped published projection, missing identity)");
    }
}
