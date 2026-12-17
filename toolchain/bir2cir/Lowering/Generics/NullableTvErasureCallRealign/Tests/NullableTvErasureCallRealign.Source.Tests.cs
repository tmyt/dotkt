using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class NullableTvErasureCallRealign
{
    static void SourceSnapshotSelfTest()
    {
        static TypeNode.Fqn Fqn(string name) => new(name);
        static BirFunctionDeclaration Method(string name, string id, TypeNode result, params BirParameter[] parameters)
            => new() { Name = name, DeclarationId = id, Ret = result, Params = parameters };
        static void Assert(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Nullable typed snapshot: " + message); }
        var args = new TypeNode[] { new TypeNode.Tv("type", 1) };
        var returnType = new TypeNode.Fqn("Box", args) {
            Classifier = new TypeNode.SourceClassifier("demo", new[] { "Owner" }, "Box"),
        };
        var property = Method("accessor", "property-id", returnType, new BirParameter { Type = returnType });
        property.PropertyName = "property";
        property.PropertyAccessor = "get";
        var scalarNullable = new TypeNode.Nullable(new TypeNode.Tv("method", 0));
        var transport = Method("transport", "transport-id", Fqn("object"), new BirParameter {
            Type = Fqn("object"), NullableGeneric = scalarNullable,
        });
        transport.RetKotlinType = new TypeNode.Tv("method", 0);
        transport.NullableGenericRet = scalarNullable;
        var owner = new BirClassDefinition { Name = "Owner", Kind = "class", Methods = new[] {
            Method("overload", "one", Fqn("First")), Method("overload", "two", Fqn("Second")),
            Method("untyped", "untyped", Fqn("First"), new BirParameter()), transport,
        }, Ctors = new[] {
            new BirConstructor { DeclarationId = "first-ctor", Params = new[] { new BirParameter { Type = Fqn("First") } } },
            new BirConstructor { DeclarationId = "second-ctor", Params = new[] { new BirParameter { Type = Fqn("Second") } } },
            new BirConstructor { Params = new[] { new BirParameter(), new BirParameter { Type = Fqn("First") } } },
        }, Fields = new[] { new BirFieldDeclaration { Name = "slot", Type = Fqn("First") } },
            Properties = new[] { new BirPropertyDeclaration { Name = "slot", Type = Fqn("Second") } } };
        var files = new[] { new BirFileDeclaration {
            FileClass = "Facade", Methods = new[] { property }, Fields = new[] {
                new BirFieldDeclaration { Name = "storage", Type = returnType },
            }, Types = new IBirTypeDeclaration[] { owner },
        }, new BirFileDeclaration { FileClass = "Other", Methods = new[] { Method("accessor", "other-id", Fqn("Other"),
            new BirParameter { Type = Fqn("Other") }) }, Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Name = "Owner", Kind = "class", Methods = new[] { Method("ignored", "ignored", Fqn("Other")) } },
        } } };
        var namedSlot = LocalFieldDefinitions.IdentityOf(owner.Fields.Value[0]);
        var facadeSlot = LocalFieldDefinitions.IdentityOf(files[0].Fields.Value[0]);
        var before = files.Select(file => file.DeepClone()).ToArray();
        var index = CollectDeclaredMemberRets(files);
        var signature = index.ByDeclarationOwner["Facade"]["property-id"];
        Assert(ReferenceEquals(signature, index.SelectedMethod(property.LocalMethodDefinition, Fqn("Facade")))
            && index.ByDeclarationOwner["Other"]["other-id"].Ret == Fqn("Other"),
            "same-named properties did not keep their selected declaration slots");
        Assert(index.ByDeclarationOwner["Owner"]["one"].Ret == Fqn("First")
            && index.ByDeclarationOwner["Owner"]["two"].Ret == Fqn("Second"), "overloads did not retain distinct slots");
        Assert(!index.ByDeclarationOwner["Owner"].ContainsKey("ignored") && !index.ByDeclarationOwner["Owner"].ContainsKey("untyped")
            && index.Ctors["Owner"] is [
                { Identity: "first-ctor", Parameters: [TypeNode.Fqn { Name: "First" }] },
                { Identity: "second-ctor", Parameters: [TypeNode.Fqn { Name: "Second" }] },
                { Parameters: null }],
            "first-owner or whole-vector constructor/parameter policy changed");
        Assert(index.FileClasses.SetEquals(new[] { "Facade", "Other" }) && index.FieldStorage(namedSlot) == Fqn("First")
            && index.FieldStorage(facadeSlot).Equals(returnType), "property spelling changed selected field storage");
        var transported = index.ByDeclarationOwner["Owner"]["transport-id"];
        Assert(transported.NullableErasureOwnershipKnown && transported.Ret.Equals(scalarNullable)
            && transported.Params[0].Equals(scalarNullable) && transported.ParamsRefused == null,
            "source-Tv object transport did not share nullable carrier selection");
        for (var position = 0; position < files.Length; position++)
            Assert(files[position].StructurallyEquals(before[position]), "capture changed an owning declaration");
        args[0] = Fqn("Changed");
        returnType.Classifier.OwnerPath[0] = "Changed";
        Assert(((TypeNode.Fqn)signature.Ret).Args[0] == new TypeNode.Tv("type", 1)
            && ((TypeNode.Fqn)signature.Params[0]).Classifier.OwnerPath[0] == "Owner"
            && ((TypeNode.Fqn)index.FieldStorage(facadeSlot)).Args[0] == new TypeNode.Tv("type", 1),
            "snapshot retained source-owned type vectors");

        // Real late synthetic admission keeps the same slot and ownership
        // authority as initial capture; it is not a second source oracle.
        var late = Method("late", "late-id", Fqn("object"), new BirParameter { Type = Fqn("object"), NullableGeneric = scalarNullable });
        late.Generated = true;
        late.NullableGenericRet = scalarNullable;
        late.NullableErasureOwnershipKnown = true;
        owner.Methods = owner.Methods.Value.Append(late).ToArray();
        CollectNewSyntheticMembers(files[0], index);
        var admitted = index.SelectedMethod(late.LocalMethodDefinition, Fqn("Owner"));
        Assert(admitted.NullableErasureOwnershipKnown && admitted.Ret.Equals(scalarNullable)
            && admitted.Params[0].Equals(scalarNullable), "late generated member used a different carrier policy");
        var holder = new BirClassDefinition { Name = "Holder", Kind = "class", Methods = new[] {
            Method("plain", "plain-id", Fqn("Plain")),
        } };
        files[0].Types = files[0].Types.Value.Append(holder).ToArray();
        CollectNewSyntheticTypes(files[0], index);
        Assert(index.ByDeclarationOwner["Holder"]["plain-id"].Ret == Fqn("Plain")
            && ReferenceEquals(index.SelectedMethod(late.LocalMethodDefinition, Fqn("Owner")), admitted),
            "late type admission rescanned an already-owned declaration");
        SyntheticClockSelfTest();
    }

    static void SyntheticClockSelfTest()
    {
        static TypeNode.Fqn Fqn(string name) => new(name);
        static void Check(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Nullable synthetic snapshot: " + message); }
        var existing = new BirClassDefinition { Kind = "class", Name = "Existing", Methods = new[] {
            new BirFunctionDeclaration { Name = "original", Ret = Fqn("Original"), Params = Array.Empty<BirParameter>() },
        } };
        var existingDefinition = RuntimeMethodDefinitions.IdentityOf(existing.Methods.Value[0]);
        DeclIndex Initial() => CollectDeclaredMemberRets(new[] { new BirFileDeclaration {
            Types = new IBirTypeDeclaration[] { (BirClassDefinition)existing.DeepClone() },
        } });
        var first = Initial();
        var oldSignature = first.SelectedMethod(existingDefinition, Fqn("Existing"));
        var arguments = new TypeNode[] { new TypeNode.Tv("type", 1) };
        var result = new TypeNode.Fqn("Box", arguments);
        var method = new BirFunctionDeclaration { Name = "read", DeclarationId = "synthetic-read", Ret = result,
            Params = new[] { new BirParameter { Type = result } } };
        var inner = new BirClassDefinition { Name = "Outer.Inner", Kind = "class", Mods = new BirModifiers { Inner = true },
            OuterTypeParamCount = 1, SemanticOwner = "Outer", Methods = new[] { method },
            TypeParams = new[] { new BirTypeParameter { Name = "Own" } }, CapturedTypeParams = new[] { new BirTypeParameter { Name = "Enclosing" } },
            Fields = new[] { new BirFieldDeclaration { Name = "storage", Type = result } },
            Ctors = new[] { new BirConstructor { Params = new[] { new BirParameter { Type = result } } } } };
        var function = new TypeNode.Fn(false, Fqn("kotlin.Int"), Array.Empty<TypeNode>());
        var make = new BirFunctionDeclaration { Name = "make", Ret = function, Body = new IBirStatement[] {
            new BirReturn { Value = new BirNew { Type = Fqn("Property"), PropertyFunction = new BirPropertyFunction {
                Iface = new TypeNode.Fqn("kotlin.reflect.KProperty0", new TypeNode[] { Fqn("kotlin.Int") }),
            } } },
        } };
        var file = new BirFileDeclaration { FileClass = "Delayed", Methods = new[] { make },
            Types = new IBirTypeDeclaration[] { (BirClassDefinition)existing.DeepClone(), inner } };
        var innerField = LocalFieldDefinitions.IdentityOf(inner.Fields.Value[0]);
        var before = first.BindSourceVisibility();
        var pending = CaptureNewSyntheticTypes(file, first);
        Check(first.Ctors.Count == 1 && first.ByDeclarationOwner.Count == 0 && first.MethodSlots.Count == 1,
            "capture must not admit any owner or exact method identity");
        Check(pending.Types.Length == 1, "already-owned declarations must not allocate another recipe");
        PropertyReferenceFunctionLowering.Apply(file, PropertyReferenceFunctionLowering.CollectFieldSlots(new[] { file }),
            localInvokeSlots: new Dictionary<string, BirFunctionDeclaration> { ["kotlin.reflect.KProperty0"] = new() { Name = "invoke" } });
        Check(file.Types.Value.Length == 3, "fixture must really append a property-function adapter after capture");
        arguments[0] = Fqn("Changed");
        inner.Mods.Value.Inner = false;
        method.Name = "later-name";
        ApplyNewSyntheticTypes(pending, first);
        Check(first.Ctors.Count == 2 && ReferenceEquals(first.SelectedMethod(existingDefinition, Fqn("Existing")), oldSignature)
            && !first.Ctors.ContainsKey(file.Types.Value[2].Name.Value), "admission uses saved owners and preserves existing entries");
        var saved = first.SelectedMethod(method.LocalMethodDefinition, Fqn("Outer.Inner"));
        Check(ReferenceEquals(saved, first.ByDeclarationOwner["Outer.Inner"]["synthetic-read"])
            && ((TypeNode.Fqn)saved.Ret).Args[0] == new TypeNode.Tv("type", 1)
            && ((TypeNode.Fqn)first.Ctors["Outer.Inner"][0].Parameters[0]).Args[0] == new TypeNode.Tv("type", 1)
            && ((TypeNode.Fqn)first.FieldStorage(innerField)).Args[0] == new TypeNode.Tv("type", 1)
            && before.FieldStorage(innerField) == null,
            "delayed signatures, constructors and slots own their pre-adaptation type vectors");
        var ownFirst = new TypeNode.Fqn("Outer.Inner", new TypeNode[] { Fqn("Own"), Fqn("Enclosing") });
        Check(first.SourceApplicationOrder.DeclarationArguments(ownFirst).SequenceEqual(new[] { Fqn("Enclosing"), Fqn("Own") }),
            "inner application order uses the captured explicit owner facts");
        ((TypeNode.Fqn)saved.Ret).Args[0] = Fqn("IndexMutation");
        var second = Initial();
        ApplyNewSyntheticTypes(pending, second);
        Check(((TypeNode.Fqn)second.SelectedMethod(method.LocalMethodDefinition, Fqn("Outer.Inner")).Ret).Args[0] == new TypeNode.Tv("type", 1),
            "separate continuing indexes must not share mutable snapshot vectors");
        ApplyNewSyntheticTypes(pending, first);
        Check(ReferenceEquals(first.SelectedMethod(method.LocalMethodDefinition, Fqn("Outer.Inner")), saved),
            "repeated add-only admission must not replace an existing signature");
    }
}
