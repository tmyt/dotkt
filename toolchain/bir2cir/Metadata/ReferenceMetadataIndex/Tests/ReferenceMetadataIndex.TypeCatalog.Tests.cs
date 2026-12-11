using DotKt.Bir;
using DotKt.Bir.Lowering;

sealed partial class ReferenceMetadataIndex
{
    // Every reference-metadata fact about a type is keyed by its declaring assembly plus exact metadata name. A
    // spelling without an assembly names a local declaration or compiler vocabulary (the compile stdlib or the
    // platform); a spelling only another reference declares lost its scope and fails.
    static void TypeCatalogIdentitySelfTest()
    {
        static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Exact reference type identity: " + message); }
        static bool FailsWith(Action action, string reason)
        {
            try { action(); return false; }
            catch (InvalidOperationException error) when (error.Message.Contains(reason)) { return true; }
        }
        static bool Dropped(Action action) => FailsWith(action, "the producer dropped its assembly scope");
        static bool Ambiguous(Action action) => FailsWith(action, "the consumer must carry the declaration's assembly");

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
            Require(Dropped(() => index.Vocabulary.Type("N.Foo")), "an unscoped spelling picked one of two TypeDefs");
            Require(Dropped(() => index.TryResolveClrOwner("N.Foo", out _, out _)), "an alias was read from one of two TypeDefs");
            Require(Dropped(() => _ = index.Vocabulary.Aliases.ContainsKey("N.Foo")), "a dropped alias spelling read as absent");
            Require(Dropped(() => index.IsValueType(unscoped)), "a value-type question was answered from one of two TypeDefs");
            Require(Dropped(() => index.IsRule3Member("N.Foo", "left")), "member rows of two TypeDefs were merged");
            var scopedLeft = unscoped with { KotlinAssembly = "Left" };
            var scopedRight = unscoped with { KotlinAssembly = "Right" };
            var selectedLeft = index.SelectedTypeKey(scopedLeft).Value;
            var selectedRight = index.SelectedTypeKey(scopedRight).Value;
            Require(selectedLeft == new ReferenceTypeKey("Left", "N.Foo") && selectedRight == new ReferenceTypeKey("Right", "N.Foo"),
                "a scoped owner did not select its own TypeDef");
            Require(index.ClrAliasOf(selectedLeft) == new ClrAliasBinding("System.Text.StringBuilder") && index.ClrAliasOf(selectedRight) == null
                && index.TypeKindOf(selectedLeft) == "class" && index.TypeKindOf(selectedRight) == "struct",
                "a scoped fact crossed into the other reference");
            Require(index.Vocabulary.Aliases.GetOwnerOrDefault(scopedLeft) == "System.Text.StringBuilder"
                && !index.Vocabulary.Aliases.ContainsOwner(scopedRight),
                "a spelling-keyed fact view did not answer a scoped node from its selected TypeDef");
            Require(index.SemanticMembersOf(selectedLeft).Single().Name == "left"
                && index.SemanticMembersOf(selectedRight).Single().Name == "right", "scoped member rows were merged");
        }

        // When one of them is the compile stdlib, the unscoped spelling is its vocabulary and names only its TypeDef.
        using (var index = CatalogTestIndex(("Left", left), ("Right", right)).AsFixtureCompileStdlib("Left"))
        {
            Require(index.Vocabulary.Type("N.Foo") == new ReferenceTypeKey("Left", "N.Foo")
                && index.Vocabulary.Aliases["N.Foo"] == "System.Text.StringBuilder"
                && !index.IsValueType(new TypeNode.Fqn("N.Foo")),
                "compiler vocabulary was not read from the compile stdlib alone");
        }

        // A DotKt library and a C# library sharing an FQN: whether it is a Kotlin declaration depends on which.
        var first = new ReferenceDotKtMetadata().Declare("N.Shared", kind: "interface");
        var second = new ReferenceDotKtMetadata().Declare("N.Shared", kind: "interface", kotlin: true);
        first.AliasesByTypeDef["N.Shared"] = new("N.ClrFace", "NativeOne");
        second.AliasesByTypeDef["N.Shared"] = new("N.ClrFace", "NativeTwo");
        using (var index = CatalogTestIndex(("First", first), ("Second", second)))
        {
            Require(Dropped(() => index.IsInterfaceType(new TypeNode.Fqn("N.Shared"))),
                "an unscoped spelling of other references was answered although every candidate agrees");
            Require(Dropped(() => index.HasDotKtOwner("N.Shared")), "Kotlin ownership was unioned across two TypeDefs");
            Require(Dropped(() => _ = index.Vocabulary.Aliases.ContainsKey("N.Shared"))
                && Dropped(() => index.TryResolveClrOwner("N.Shared", out _, out _))
                && index.ClrAliasOf(new ReferenceTypeKey("First", "N.Shared")) != index.ClrAliasOf(new ReferenceTypeKey("Second", "N.Shared")),
                "different alias providers agreed merely because their CLR type names matched");
            // These catalog-only rows have no TypeDef, so the scoped node is read through its selected key.
            Require(index.SelectedTypeKey(new TypeNode.Fqn("N.Shared") { KotlinAssembly = "Second" }) is { } selected
                && selected == new ReferenceTypeKey("Second", "N.Shared") && index.TypeKindOf(selected) == "interface"
                && !index.IsKotlinAbiType(new ReferenceTypeKey("First", "N.Shared"))
                && index.IsKotlinAbiType(new ReferenceTypeKey("Second", "N.Shared")), "Kotlin ownership crossed references");
        }

        // A local declaration, or a helper each module synthesizes for itself, is the authority for its spelling:
        // two references' namesakes are neither consulted for it nor a reason to fail.
        var producerA = new ReferenceDotKtMetadata().Declare("N.Local", kind: "interface").Declare("dotkt$Helper", kind: "class");
        var producerB = new ReferenceDotKtMetadata().Declare("N.Local", kind: "class").Declare("dotkt$Helper", kind: "class");
        using (var index = CatalogTestIndex(("ProducerA", producerA), ("ProducerB", producerB)))
        {
            Require(Dropped(() => index.Vocabulary.Type("N.Local")) && Dropped(() => index.Vocabulary.Type("dotkt$Helper")),
                "reference namesakes were readable without a scope before shadowing");
            index.SetLocalEmittedTypes(new HashSet<string>(["N.Local"], StringComparer.Ordinal));
            index.SetModulePrivateTypes(["dotkt$Helper"]);
            Require(index.Vocabulary.Type("N.Local") == null && index.Vocabulary.Type("dotkt$Helper") == null
                && !index.IsInterfaceType(new TypeNode.Fqn("N.Local")),
                "a local or module-private spelling named a reference namesake");
            Require(index.TypeKindOf(new ReferenceTypeKey("ProducerA", "N.Local")) == "interface"
                && index.SelectedTypeKey(new TypeNode.Fqn("N.Local") { KotlinAssembly = "ProducerA" })
                    == new ReferenceTypeKey("ProducerA", "N.Local"),
                "shadowing hid the scoped reference TypeDef");
        }

        // Foo and Foo`1 are different TypeDefs; arity selects. An arity-free spelling denotes the family's
        // non-generic member (generic members are spelled Foo`1); a family without one stays ambiguous.
        var arity = new ReferenceDotKtMetadata()
            .Declare("N.Box", kind: "class")
            .Declare("N.Box`1", kind: "interface", arity: 1, typeParameters: [new BirTypeParameter { Name = "T" }])
            .Declare("N.Pair`1", arity: 1)
            .Declare("N.Pair`2", arity: 2);
        using (var index = CatalogTestIndex(("Arity", arity)).AsFixtureCompileStdlib("Arity"))
        {
            Require(index.Vocabulary.Type("N.Box", 0) == new ReferenceTypeKey("Arity", "N.Box")
                && index.Vocabulary.Type("N.Box", 1) == new ReferenceTypeKey("Arity", "N.Box`1")
                && index.Vocabulary.Type("N.Box`1") == new ReferenceTypeKey("Arity", "N.Box`1")
                && index.Vocabulary.Type("N.Box") == new ReferenceTypeKey("Arity", "N.Box")
                && index.OwnerArity("N.Box") == 0 && index.OwnerArity("N.Box`1") == 1,
                "arity did not select between arity siblings");
            Require(!index.IsInterfaceType(new TypeNode.Fqn("N.Box"))
                && index.IsInterfaceType(new TypeNode.Fqn("N.Box", [new TypeNode.Fqn("System.String")])),
                "an arity-stripped kind leaked between arity siblings");
            Require(Ambiguous(() => index.OwnerArity("N.Pair")) && Ambiguous(() => index.Vocabulary.Type("N.Pair"))
                && index.Vocabulary.Type("N.Pair", 2) == new ReferenceTypeKey("Arity", "N.Pair`2"),
                "an arity-free spelling chose one generic arity sibling");
            Require(index.OwnerTypeParametersInPhysicalFrame(new TypeNode.Fqn("N.Box`1"))?.Single().Name.Value == "T",
                "exact type parameter rows were lost");
        }

        var semantic = new ReferenceDotKtMetadata()
            .Declare("N.SharedBox`1", arity: 1, kotlin: true, sourceName: "N.SharedBox");
        var nativePlain = new ReferenceDotKtMetadata().Declare("N.SharedBox");
        using (var index = CatalogTestIndex(("Semantic", semantic), ("Native", nativePlain)))
        {
            Require(Dropped(() => index.Vocabulary.Type("N.SharedBox"))
                && Dropped(() => index.Vocabulary.SemanticTypeDefs.TryGetValue("N.SharedBox", out _))
                && index.HasDotKtOwner(new TypeNode.Fqn("N.SharedBox", [new TypeNode.Fqn("System.String")]) { KotlinAssembly = "Semantic" })
                && !index.HasDotKtOwner(new TypeNode.Fqn("N.SharedBox") { Assembly = "Native" }),
                "CLR arity-family syntax selected a different producer for a Kotlin spelling");
        }
        using (var index = CatalogTestIndex(("First", semantic), ("Second", semantic)))
            Require(Dropped(() => index.Vocabulary.SemanticTypeDefs.TryGetValue("N.SharedBox", out _)),
                "a shared metadata spelling was treated as a shared declaration identity");
        semantic.Declare("N.SharedBox");
        using (var index = CatalogTestIndex(("Semantic", semantic)))
        {
            var applied = new TypeNode.Fqn("N.SharedBox", [new TypeNode.Fqn("System.String")]) { KotlinAssembly = "Semantic" };
            Require(index.SelectedTypeKey(applied) == new ReferenceTypeKey("Semantic", "N.SharedBox`1"),
                "a scoped generic application selected its non-generic CLR namesake");
        }
        const string reserved = "DotKt.Runtime.CompilerServices.ThirdParty";
        var thirdParty = new ReferenceDotKtMetadata().Declare(reserved, kotlin: true);
        thirdParty.KotlinConstructorOwnerFrames[reserved] = new(0, []);
        using (var index = CatalogTestIndex(("ThirdParty", thirdParty)))
            // A third-party namesake in the compiler runtime namespace is not compiler vocabulary: its unscoped
            // spelling names no declaration the vocabulary admits, so reading it is a dropped scope, not a fact.
            Require(Dropped(() => _ = index.Vocabulary.ConstructorFrames.ContainsKey(reserved)),
                "an excluded compiler runtime namesake became a constructor fact");

        // The same holds for real framework arity siblings, and for signature keys.
        using (var framework = Build([typeof(object).Assembly.Location]))
        {
            var core = typeof(object).Assembly.GetName().Name;
            Require(framework.Vocabulary.Type("System.Action", 0) == new ReferenceTypeKey(core, "System.Action")
                && framework.Vocabulary.Type("System.Action", 1) == new ReferenceTypeKey(core, "System.Action`1")
                && framework.OwnerArity("System.Action") == 0,
                "System.Action and System.Action`1 were not distinct");
            Require(Ambiguous(() => framework.OwnerArity("System.Func")), "an arity-free System.Func chose a generic sibling");
            Require(framework.IsByRefLikeFqn(new TypeNode.Fqn("System.Span`1"))
                && framework.IsValueType(new TypeNode.Fqn("System.Span`1"))
                && framework.IsInterfaceType(new TypeNode.Fqn("System.Collections.Generic.IEnumerable`1")),
                "an exact open CLR TypeDef was incorrectly filtered as arity zero");
            var text = new TypeNode.Fqn("kotlin.String");
            Require(framework.DeclaredAndAliasedTypes(text).Single() == new ReferenceTypeKey(core, "System.String")
                && !framework.DeclaredAndAliasedTypes(text with { KotlinAssembly = "MissingProducer" }).Any(),
                "a scoped reference with no declaration fell back to unscoped Kotlin vocabulary");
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
        Console.WriteLine("[exact reference type identity] self-test OK (assembly-scoped facts, vocabulary-only unscoped spellings, arity siblings, signature keys)");
    }
}
