using System.Reflection.Metadata;
using System.Text;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DeclarationRename
{
    internal static void SourceSelfTest()
    {
        var refs = ReferenceMetadataIndex.DeclarationRenameTestIndex();
        var text = new TypeNode.Fqn("System.String");
        BirOverride Marker(string owner, string member, string kind = "method", int arity = 1, TypeNode[] arguments = null,
            string selected = null)
        {
            // Fixture declarations belong to the "declaration-rename" reference; the BCL owner belongs to the platform.
            var scoped = owner.StartsWith("System.", StringComparison.Ordinal)
                ? refs.PlatformTypeNode(owner, arguments) : new TypeNode.Fqn(owner, arguments) { KotlinAssembly = "declaration-rename" };
            var marker = new BirOverride { Owner = scoped, Member = member, Kind = kind, Arity = arity };
            if (selected != null) marker.DeclarationId = selected;
            return marker;
        }
        // A CLR property override names its selected accessor MethodDef; nothing is re-selected by member name.
        using var corelib = new System.Reflection.PortableExecutable.PEReader(System.IO.File.OpenRead(typeof(object).Assembly.Location));
        BirOverride NativeMarker(System.Reflection.MethodInfo accessor) => new() {
            Owner = new TypeNode.Fqn(accessor.DeclaringType!.FullName!) { Assembly = accessor.Module.Assembly.GetName().Name },
            Member = "message", Kind = "getter", Arity = 0,
            NativeMethodKey = DotKt.Toolchain.RawSignatureTypeProvider<object>.MethodKey(corelib.GetMetadataReader(),
                (System.Reflection.Metadata.MethodDefinitionHandle)System.Reflection.Metadata.Ecma335.MetadataTokens.Handle(accessor.MetadataToken)),
        };
        BirFunctionDeclaration Method(string name) => new() {
            Name = name, Ret = text, Params = new[] { new BirParameter { Name = "p", Type = text } },
            TypeParams = Array.Empty<BirTypeParameter>(), Overrides = new[] { Marker("Slots", "source", selected: "bound-slot") },
            Override = false, Vis = "protected", DeclarationId = "source-id",
        };
        var ordinary = Method("source");
        ordinary.KotlinSourceMember = "original-source";
        var parameters = ordinary.Params.Value;
        var marker = ordinary.Overrides.Value[0];
        var call = new BirCallInstance { Method = "source", Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("Slots") { KotlinAssembly = "declaration-rename" }, "source-id", overrides: ordinary.Overrides),
            Sig = new TypeNode[] { text }, Args = new IBirExpression[] { new BirLocal { Binding = ordinary.Params.Value[0].Binding } },
             };
        var arguments = call.Args.Value;
        var propertyCall = (BirCallInstance)call.DeepClone();
        propertyCall.PropertyName = "value"; propertyCall.PropertyAccessor = "get";
        var aliasCall = (BirCallInstance)call.DeepClone(); aliasCall.Target = aliasCall.Target.WithOwnerType(new TypeNode.Fqn("AliasClass") { KotlinAssembly = "declaration-rename" });
        // The same spelling on the alias owner is a different declaration: only the selected rule-3 one keeps its name.
        var homonymAliasCall = (BirCallInstance)aliasCall.DeepClone();
        aliasCall.Target = aliasCall.Target.WithDeclarationId("AliasClass-rule3");
        var interfaceCall = (BirCallInstance)aliasCall.DeepClone(); interfaceCall.Target = interfaceCall.Target.WithOwnerType(new TypeNode.Fqn("AliasInterface") { KotlinAssembly = "declaration-rename" });
        interfaceCall.Target = interfaceCall.Target.WithDeclarationId("AliasInterface-rule3");
        ordinary.Body = new IBirStatement[] {
            new BirExpressionStatement { Expr = call }, new BirExpressionStatement { Expr = propertyCall },
            new BirExpressionStatement { Expr = aliasCall }, new BirExpressionStatement { Expr = interfaceCall },
            new BirExpressionStatement { Expr = homonymAliasCall },
        };
        var interfaceMethod = Method("source");
        var missingFlags = Method("source"); missingFlags.Override = default; missingFlags.Vis = default;
        var emptyOverride = Method("untouched"); emptyOverride.Overrides = Array.Empty<BirOverride>();
        var unbound = Method("source"); unbound.Overrides.Value[0].DeclarationId = "unbound-slot";
        var property = new BirFunctionDeclaration { Name = KotlinPropertyAccessors.PhysicalName("message", "get"),
            PropertyName = "message", PropertyAccessor = "get", PropertyAssociation = "property-id", Ret = text,
            Params = Array.Empty<BirParameter>(), TypeParams = Array.Empty<BirTypeParameter>(),
            Overrides = new[] { NativeMarker(typeof(Exception).GetProperty("Message")!.GetGetMethod()!) }, Override = false, Vis = "protected" };
        var unreached = (BirFunctionDeclaration)property.DeepClone();
        unreached.Overrides.Value[0].NativeMethodKey = default;
        var propertyRow = new BirPropertyDeclaration { Name = "message", KotlinAccessors = new[] { "get" },
            Overrides = property.Overrides, PropertyAssociation = "property-id" };
        var eventRead = new BirEventGet { Name = "message", Type = new TypeNode.Fqn("Owner"), Overrides = property.Overrides };
        property.Body = new IBirStatement[] { new BirExpressionStatement { Expr = eventRead } };
        var frame = new NullableRepresentationFrame(1, Array.Empty<int>(), storageIndices: new[] { 0 });
        var source = new TypeNode.Tv("type", 0);
        var storage = frame.Variable(source, NullableRepresentationFrame.Role.Storage);
        var scalar = frame.Variable(source, NullableRepresentationFrame.Role.Ordinary);
        var framed = new BirFunctionDeclaration { Name = "source", Ret = text,
            Params = new[] { new BirParameter { Name = "p", Type = storage, NullableGeneric = source } },
            Overrides = new[] { Marker("FrameSlots", "source", arguments: new TypeNode[] { scalar }, selected: "frame-slot") } };
        var selectedCall = new BirCallInstance { Method = "source", Sig = new TypeNode[] { storage },
            Target = BirInstanceTarget.Inherited(default, framed.Overrides) };
        var unselectedCall = (BirCallInstance)selectedCall.DeepClone(); unselectedCall.Overrides.Value[0].DeclarationId = default;
        var framedOwner = new BirClassDefinition { Name = "Framed", Kind = "class",
            KotlinSupertypesPre = SourceTypeFacts.Empty.MergeNullableFrame(frame), Methods = new[] { framed },
            Fields = new[] { new BirFieldDeclaration { Name = "selected", Init = selectedCall },
                new BirFieldDeclaration { Name = "unselected", Init = unselectedCall } } };
        var owner = new BirClassDefinition { Name = "Owner", Kind = "class",
            Methods = new[] { ordinary, missingFlags, emptyOverride, unbound, property }, Properties = new[] { propertyRow } };
        var unreachedOwner = new BirClassDefinition { Name = "UnreachedOwner", Kind = "class", Methods = new[] { unreached } };
        var file = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { owner, unreachedOwner,
            new BirInterfaceDefinition { Name = "Interface", Kind = "interface", Methods = new[] { interfaceMethod } }, framedOwner } };
        var owners = file.Types.Value; var methods = owner.Methods.Value;
        Apply(file, refs);
        Check(unbound.Name.Value == "source", "an unbound selected override must not borrow another declaration's CLR name");
        Check(ReferenceEquals(file.Types.Value, owners) && ReferenceEquals(owner.Methods.Value, methods)
            && ReferenceEquals(owner.Methods.Value[0], ordinary) && ReferenceEquals(ordinary.Params.Value, parameters)
            && ReferenceEquals(ordinary.Overrides.Value[0], marker) && ReferenceEquals(call.Args.Value, arguments)
            && ordinary.Name.Value == "Physical" && ordinary.DeclarationId.Value == "source-id"
            && ordinary.KotlinSourceMember.Value == "original-source" && !ordinary.Override.Value && ordinary.Vis.Value == "public",
            "physical allocation must continue actual declarations and keep exact source identity/overrides");
        Check(ordinary.RoundtripMemberOrigin.OrDefault() is { Name.Value: "source", SourceDeclaration.HasValue: false },
            "renaming must retain the selected source spelling without inferring it from the new name");
        Check(call.Method.Value == "Physical" && propertyCall.Method.Value == "source" && aliasCall.Method.Value == "source"
            && homonymAliasCall.Method.Value == "Physical"
            && interfaceCall.Method.Value == "Physical" && interfaceMethod.Name.Value == "Physical"
            && !interfaceMethod.Override.Value && interfaceMethod.Vis.Value == "protected"
            && !missingFlags.Override.IsPresent && !missingFlags.Vis.IsPresent
            && emptyOverride.Name.Value == "untouched",
            "semantic property calls, rule-3 aliases, interface scope and explicit generic/flag presence must stay distinct");
        Check(property.Name.Value == "get_Message" && property.Override.Value
            && property.Vis.Value == "protected" && propertyRow.Name.Value == "message" && !property.KotlinSourceMember.IsPresent
            && property.PendingOverrideOwner.Value == property.Overrides.Value[0].Owner.Value && eventRead.Name.Value == "message"
            && property.PendingOverrideNativeKey.Value == property.Overrides.Value[0].NativeMethodKey.Value,
            "the override must take the native accessor name without changing the Kotlin property identity");
        Check(unreached.Name.Value == KotlinPropertyAccessors.PhysicalName("message", "get"),
            "an edge without a declaration or a reached declaration must not select a slot by owner and member name");
        Check(framed.Name.Value == "FramePhysical" && selectedCall.Method.Value == "FramePhysical" && unselectedCall.Method.Value == "source"
            && ReferenceEquals(framedOwner.KotlinSupertypesPre.Value.NullableFrame, frame)
            && framed.Params.Value[0].Type.Value == storage,
            "declaration nullable companions and selected call descriptors must share slot selection without rewriting storage");
        var before = ordinary.RoundtripMemberOrigin.Value;
        Apply(file, refs);
        Check(ReferenceEquals(before, ordinary.RoundtripMemberOrigin.Value), "stable physical allocation must not duplicate the origin");
        Console.WriteLine("[typed declaration rename] self-test OK (owning identity, exact slots, properties, aliases, nullable frames)");
    }

    static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException("Typed declaration rename: " + message); }
}

sealed partial class ReferenceMetadataIndex
{
    internal static ReferenceMetadataIndex DeclarationRenameTestIndex()
    {
        var index = Build(new[] { typeof(object).Assembly.Location });
        var text = new TypeNode.Fqn("System.String");
        var logical = new TypeNode.Tv("type", 0);
        var catalog = new ReferenceDotKtMetadata()
            .Declare("Slots", kotlin: true)
            .Member("Slots", new("Slots", "source", 1, "Physical", true, false, ParamTypeNodes: new TypeNode[] { text }))
            .Declare("FrameSlots", kotlin: true)
            .Member("FrameSlots", new("FrameSlots", "source", 1, "FramePhysical", true, false, ParamTypeNodes: new TypeNode[] { logical }));
        foreach (var owner in new[] { "AliasClass", "AliasInterface" })
            catalog.Declare(owner, kind: owner == "AliasInterface" ? "interface" : "class", kotlin: true, alias: "System.String")
                .Member(owner, new(owner, "source", 1, null, false, false, ParamTypeNodes: new TypeNode[] { text }, DeclarationId: owner + "-rule3"));
        index.WithFixtureReference("declaration-rename", catalog);
        var slots = catalog.MemberBindings.Single(member => member.Owner == "Slots");
        index._snapshot.DeclarationById["bound-slot"] = slots;
        index._snapshot.DeclarationById["unbound-slot"] = slots with { Intrinsic = null };
        index._snapshot.DeclarationById["frame-slot"] = catalog.MemberBindings.Single(member => member.Owner == "FrameSlots");
        foreach (var helper in catalog.MemberBindings.Where(member => member.DeclarationId != null))
            index._snapshot.DeclarationById.Add(helper.DeclarationId, helper);
        // The scanned System.Exception.get_Message row, carrying the Kotlin property association of its source surface.
        var message = index.SemanticMembersOf(index.TypeKeyOf(typeof(Exception)).Value)
            .Single(member => member.Name == "get_Message");
        index.ReplaceFixtureMember(message, message with { SourcePropertyName = "message", AccessorKind = "get",
            AssociatedPropertyName = "Message" });
        return index;
    }
}
