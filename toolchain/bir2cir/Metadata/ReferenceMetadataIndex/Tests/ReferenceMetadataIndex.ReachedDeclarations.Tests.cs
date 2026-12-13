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
            index._declarationById[id] = new MemberBinding(physicalOwner, name, 0, null, true, false,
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
                out var declared, out _, out _, out var selected) && selected != null ? declared : null;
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
        // An override edge to a fake override selects its inherited declarations; the override-slot reader names the
        // one the queried owner reaches first, with its MethodDef identity.
        string Override(params string[] declarations) =>
            index.TrySelectedNullableGenericSlot(leaf, false, 0, 0, [], null, out _, out _, out _,
                out var physical, out _, out _, out _, out var method, reachedDeclarations: declarations)
                ? physical + "/" + method?.DeclarationId : null;
        if (Override("base-read") != "Read/base-read" || Override("base-read", "mid-read") != "Read/mid-read"
            || Override("mid-read", "other-read") != null)
            throw new InvalidOperationException("The override-slot reader did not select the reached declaration");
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
        index._publishedMethodById[projectionId] = new() { [new DeclaringReference("Probe", viewName, Guid.Empty)] = projection };
        var viewLeaf = new TypeNode.Fqn(viewLeafName);
        if (!TypeNodeDataEquality.Equal(Read(viewLeaf, null, "base-read"), new TypeNode.Nullable(text)))
            throw new InvalidOperationException("A published inherited projection was passed over for its source declaration");
        if (!index.TrySelectedNullableGenericSlot(viewLeaf, false, 0, 0, [], null, out _, out _, out _,
                out _, out _, out _, out _, out var projected, reachedDeclarations: ["base-read"])
            || projected.PublishedPhysicalId != projectionId)
            throw new InvalidOperationException("The override-slot reader did not select the published inherited projection");
        if (!TypeNodeDataEquality.Equal(Read(viewLeaf, null, "base-read", "other-read"), new TypeNode.Nullable(Box(text))))
            throw new InvalidOperationException("A projection published for one selection answered for another");
        // Suspend lowering gives a declaration and each published projection of it a cold MethodDef, identified by
        // the Task entry's identity plus `|cold`. A cold selection reaches exactly those; the Task entry with the same
        // source declaration is not its slot, and a cold selection never falls back to it.
        Declare(baseName, "base-run", "Run");
        Declare(baseName, "base-run|cold", "Run$dotkt_suspend");
        Declare(baseName, "base-await", "Await");
        MemberBinding Projection(string id, string name)
        {
            var binding = new MemberBinding(viewName, name, 0, null, true, false,
                ParamTypeNodes: [], ReturnTypeNode: owner0, NullableGenericRet: new TypeNode.Nullable(owner0),
                DeclarationPhysicalOwner: viewName, IsVirtual: true)
                { SignatureParameters = [], PublishedPhysicalId = id };
            index._publishedMethodById[id] = new() { [new DeclaringReference("Probe", viewName, Guid.Empty)] = binding };
            return binding;
        }
        var runProjection = DeclarationIdentityBinding.InheritedProjectionId(viewName, ["base-run"]);
        Projection(runProjection, "Run");
        Projection(runProjection + "|cold", "Run$dotkt_suspend");
        string Entry(TypeNode.Fqn queried, bool cold, params string[] declarations) =>
            index.TrySelectedNullableGenericSlot(queried, false, 0, 0, [], null, out _, out _, out _,
                out _, out _, out _, out _, out var method, reachedDeclarations: declarations,
                coldReachedDeclarations: cold)
                ? method.PublishedPhysicalId ?? method.DeclarationId : null;
        if (Entry(viewLeaf, cold: true, "base-run") != runProjection + "|cold"
            || Entry(viewLeaf, cold: false, "base-run") != runProjection)
            throw new InvalidOperationException("A suspend entry reached the other entry's published projection");
        if (Entry(leaf, cold: true, "base-run") != "base-run|cold" || Entry(leaf, cold: false, "base-run") != "base-run")
            throw new InvalidOperationException("A suspend entry reached the other entry of its source declaration");
        if (Entry(leaf, cold: true, "base-await") != null)
            throw new InvalidOperationException("A cold selection fell back to a declaration without a cold entry");
        try
        {
            Override();
            throw new InvalidOperationException("An override edge naming no selected declaration was answered");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("has no selected declaration")) { }
        try
        {
            index.FindReachedDeclaration(leaf, Array.Empty<string>(), out _);
            throw new InvalidOperationException("A lookup naming no selected declaration was answered");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("names no selected declaration")) { }
        Console.WriteLine("[reached declarations] self-test OK (frame composition, override dominance, conflicts, role, namesake, override slot, published projection, cold entries, missing identity)");
    }
}
