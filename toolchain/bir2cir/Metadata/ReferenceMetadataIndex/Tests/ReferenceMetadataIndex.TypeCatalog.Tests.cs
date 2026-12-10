using DotKt.Bir;
using DotKt.Bir.Lowering;

sealed partial class ReferenceMetadataIndex
{
    // Every reference-metadata fact about a type is keyed by its declaring assembly plus exact metadata name. A
    // spelling that cannot name the assembly either answers for every TypeDef it can name alike, or fails.
    static void TypeCatalogIdentitySelfTest()
    {
        static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Exact reference type identity: " + message); }
        static bool Fails(Action action)
        {
            try { action(); return false; }
            catch (InvalidOperationException error) when (error.Message.Contains("the consumer must carry the declaration's assembly")) { return true; }
        }

        // Two references each define N.Foo with a different alias, kind and member surface.
        var left = new ReferenceDotKtMetadata()
            .Declare("N.Foo", kind: "class", kotlin: true, alias: "System.Text.StringBuilder")
            .Member("N.Foo", new MemberBinding("N.Foo", "left", 0, null, false, false, ParamTypeNodes: []));
        var right = new ReferenceDotKtMetadata()
            .Declare("N.Foo", kind: "struct")
            .Member("N.Foo", new MemberBinding("N.Foo", "right", 0, null, false, false, ParamTypeNodes: []));
        using (var index = CatalogTestIndex(("Left", left), ("Right", right)))
        {
            var unscoped = new TypeNode.Fqn("N.Foo");
            Require(Fails(() => index.Unscoped.Type("N.Foo")), "an unscoped spelling picked one of two TypeDefs");
            Require(Fails(() => index.TryResolveClrOwner("N.Foo", out _, out _)), "an alias was read from one of two TypeDefs");
            Require(Fails(() => _ = index.Unscoped.Aliases.ContainsKey("N.Foo")), "an ambiguous alias spelling read as absent");
            Require(Fails(() => index.IsValueType(unscoped)), "a value-type question was answered from one of two TypeDefs");
            Require(Fails(() => index.IsRule3Member("N.Foo", "left")), "member rows of two TypeDefs were merged");
            var selectedLeft = index.SelectedTypeKey(unscoped with { KotlinAssembly = "Left" }).Value;
            var selectedRight = index.SelectedTypeKey(unscoped with { KotlinAssembly = "Right" }).Value;
            Require(selectedLeft == new ReferenceTypeKey("Left", "N.Foo") && selectedRight == new ReferenceTypeKey("Right", "N.Foo"),
                "a scoped owner did not select its own TypeDef");
            Require(index.ClrAliasOf(selectedLeft) == "System.Text.StringBuilder" && index.ClrAliasOf(selectedRight) == null
                && index.TypeKindOf(selectedLeft) == "class" && index.TypeKindOf(selectedRight) == "struct",
                "a scoped fact crossed into the other reference");
            Require(index.SemanticMembersOf(selectedLeft).Single().Name == "left"
                && index.SemanticMembersOf(selectedRight).Single().Name == "right", "scoped member rows were merged");
        }

        // A fact every candidate agrees on is still answerable without the assembly; a disagreeing one is not.
        var first = new ReferenceDotKtMetadata().Declare("N.Shared", kind: "interface");
        var second = new ReferenceDotKtMetadata().Declare("N.Shared", kind: "interface", kotlin: true);
        using (var index = CatalogTestIndex(("First", first), ("Second", second)))
        {
            Require(index.IsInterfaceType(new TypeNode.Fqn("N.Shared")), "an agreeing kind fact was refused");
            // A DotKt library and a C# library sharing an FQN: whether it is a Kotlin declaration depends on which.
            Require(Fails(() => index.HasDotKtOwner("N.Shared")), "Kotlin ownership was unioned across two TypeDefs");
            Require(!index.IsKotlinAbiType(new ReferenceTypeKey("First", "N.Shared"))
                && index.IsKotlinAbiType(new ReferenceTypeKey("Second", "N.Shared")), "Kotlin ownership crossed references");
        }

        // Foo and Foo`1 are different TypeDefs; arity selects, and an arity-free spelling names both.
        var arity = new ReferenceDotKtMetadata()
            .Declare("N.Box", kind: "class")
            .Declare("N.Box`1", kind: "interface", arity: 1, typeParameters: [new BirTypeParameter { Name = "T" }]);
        using (var index = CatalogTestIndex(("Arity", arity)))
        {
            Require(index.Unscoped.Type("N.Box", 0) == new ReferenceTypeKey("Arity", "N.Box")
                && index.Unscoped.Type("N.Box", 1) == new ReferenceTypeKey("Arity", "N.Box`1")
                && index.Unscoped.Type("N.Box`1") == new ReferenceTypeKey("Arity", "N.Box`1"),
                "arity did not select between arity siblings");
            Require(!index.IsInterfaceType(new TypeNode.Fqn("N.Box"))
                && index.IsInterfaceType(new TypeNode.Fqn("N.Box", [new TypeNode.Fqn("System.String")])),
                "an arity-stripped kind leaked between arity siblings");
            Require(Fails(() => index.OwnerArity("N.Box")) && Fails(() => index.Unscoped.Type("N.Box")),
                "an arity-free spelling chose one arity sibling");
            Require(index.OwnerTypeParametersInPhysicalFrame(new TypeNode.Fqn("N.Box`1"))?.Single().Name.Value == "T",
                "exact type parameter rows were lost");
        }

        // The same holds for real framework arity siblings, and for signature keys.
        using (var framework = Build([typeof(object).Assembly.Location]))
        {
            var core = typeof(object).Assembly.GetName().Name;
            Require(framework.Unscoped.Type("System.Action", 0) == new ReferenceTypeKey(core, "System.Action")
                && framework.Unscoped.Type("System.Action", 1) == new ReferenceTypeKey(core, "System.Action`1"),
                "System.Action and System.Action`1 were not distinct");
            Require(Fails(() => framework.OwnerArity("System.Action")), "an arity-free System.Action chose a sibling");
        }
        var plain = ReferenceMetadataReader.ParamKey(new TypeNode.Fqn("System.Action"));
        var generic = ReferenceMetadataReader.ParamKey(new TypeNode.Fqn("System.Action`1"));
        var constructed = ReferenceMetadataReader.ParamKey(new TypeNode.Fqn("System.Action", [new TypeNode.Fqn("System.String")]));
        // Reflected delegates key as Function; Tuple/Tuple`1 exercise the reflected nominal side.
        Require(plain != generic && generic == constructed
            && ReferenceMetadataReader.ParamKey(new TypeNode.Fqn("System.Tuple")) == ReferenceMetadataReader.ParamKey(typeof(Tuple))
            && ReferenceMetadataReader.ParamKey(new TypeNode.Fqn("System.Tuple", [new TypeNode.Fqn("System.String")]))
                == ReferenceMetadataReader.ParamKey(typeof(Tuple<string>))
            && ReferenceMetadataReader.ParamKey(typeof(Tuple)) != ReferenceMetadataReader.ParamKey(typeof(Tuple<string>)),
            "a signature key dropped generic arity");
        Require(!DeclarationDescribesCall(new TypeNode.Fqn("System.Action"), new TypeNode.Fqn("System.Action`1")),
            "a declaration of Action described a call of Action<T>");
        Console.WriteLine("[exact reference type identity] self-test OK (assembly-scoped facts, agreeing/failing unscoped spellings, arity siblings, signature keys)");
    }
}
