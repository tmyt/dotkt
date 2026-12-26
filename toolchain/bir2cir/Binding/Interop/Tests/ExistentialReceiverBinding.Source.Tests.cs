using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ExistentialReceiverBinding
{
    internal static void SourceSelfTest()
    {
        static void Need(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Source existential receiver: " + message); }
        static OptionalField<IBirExpression> E(IBirExpression value) => OptionalField<IBirExpression>.Of(value);
        var refs = ReferenceMetadataIndex.Build(Array.Empty<string>());
        var any = new TypeNode.Fqn("kotlin.Any"); var text = new TypeNode.Fqn("kotlin.String");
        var parentType = new TypeNode.Fqn("ParentCarrier"); var childType = new TypeNode.Fqn("ChildCarrier");
        var identity = FBoundStarProjectionErasure.ExistentialSlotIdentity("source-id", "SourceOwner");
        BirFunctionDeclaration Slot(string name, string role, TypeNode[] parameters, TypeNode returned) => new() {
            Name = name, ExistentialSourceMember = role == null ? "sourceMember" : default,
            DeclarationId = role == null ? identity : FBoundStarProjectionErasure.ExistentialSlotIdentity("item-" + role, "SourceOwner"),
            PropertyName = role == null ? default : OptionalField<string>.Of("item"),
            PropertyAccessor = role == null ? default : OptionalField<string>.Of(role),
            Params = parameters.Select((type, at) => new BirParameter { Name = "value" + at, Type = type }).ToArray(),
            Ret = returned, Abstract = true,
        };
        var member = Slot("$star$selected", null, new TypeNode[] { any }, any);
        var getter = Slot("$star$read", "get", Array.Empty<TypeNode>(), any);
        var setter = Slot("$star$write", "set", new TypeNode[] { any }, new TypeNode.Fqn("void"));
        var parent = new BirInterfaceDefinition { Name = "ParentCarrier", Kind = "interface", Generated = true,
            KotlinType = new TypeNode.Fqn("SourceOwner", new TypeNode[] { new TypeNode.Star() }),
            Methods = new[] { member, getter, setter } };
        var child = new BirInterfaceDefinition { Name = "ChildCarrier", Kind = "interface", Generated = true,
            KotlinType = new TypeNode.Fqn("ChildOwner", new TypeNode[] { new TypeNode.Star() }),
            Interfaces = new TypeNode[] { parentType }, Methods = Array.Empty<BirFunctionDeclaration>() };
        var declaration = new BirFunctionDeclaration { Name = "nested", DeclarationId = "nested-setter",
            Params = Array.Empty<BirParameter>(), Body = Array.Empty<IBirStatement>() };
        var nested = new BirLocalFunction { Id = "nested-setter", Decl = declaration };
        var receiver = new BirParameter { Name = "receiver", Type = childType };
        var data = new BirParameter { Name = "value", Type = text };
        var operand = new BirValueBlock { Type = text, Stmts = new IBirStatement[] { nested },
            Result = E(new BirLocal { Binding = data.Binding, Sty = text }) };
        var setReceiver = new BirLocal { Binding = receiver.Binding };
        var set = new BirPropertySet { Type = new TypeNode.Fqn("SourceOwner"), Name = "item",
            PropertyName = "item", PropertyAccessor = "set", DeclarationId = "item-set", Recv = E(setReceiver), Value = E(operand) };
        var getReceiver = new BirLocal { Binding = receiver.Binding };
        var get = new BirPropertyGet { Type = new TypeNode.Fqn("SourceOwner"), Name = "item",
            PropertyName = "item", PropertyAccessor = "get", DeclarationId = "item-get", Recv = E(getReceiver) };
        var argument = new BirLocal { Binding = data.Binding };
        var directReceiver = new BirLocal { Binding = receiver.Binding, Sty = new TypeNode.Fqn("SourceOwner") };
        var direct = new BirCallInstance { Target = BirInstanceTarget.Kotlin(childType, "source-id"), Method = "sourceNameAlreadyChanged",
            Sig = new TypeNode[] { text }, Args = new IBirExpression[] { argument },
            Recv = E(directReceiver), Ret = text, MemberVisibility = "public",
            MemberOwnerTypeParams = new[] { new BirTypeParameter { Name = "T" } } };
        var method = new BirFunctionDeclaration { Name = "use", Ret = text,
            Params = new[] { receiver, data },
            Body = new IBirStatement[] { new BirExpressionStatement { Expr = E(set) },
                new BirExpressionStatement { Expr = E(direct) }, new BirReturn { Value = E(new BirValueBlock {
                    Type = text, Result = E(new BirConditional { Type = text,
                        Cond = E(new BirConstant { Type = new TypeNode.Fqn("kotlin.Boolean"), Value = new BirLiteral.BooleanLiteral(true) }),
                        Then = E(get), Else = E(new BirLocal { Binding = data.Binding, Sty = text }) }),
                }) } }, InlineBir = new byte[] { 0x80 } };
        var fieldType = new TypeNode.Fqn("Holder", new TypeNode[] { childType });
        var holderField = new BirFieldDeclaration { Name = "storage", Type = new TypeNode.Tv("type", 0) };
        var holder = new BirClassDefinition { Name = "Holder", Kind = "class", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Fields = new[] { holderField } };
        var file = new BirFileDeclaration { FileClass = "CarrierUses", Types = new IBirTypeDeclaration[] { parent, child, holder },
            Methods = new[] { method } };
        var sourceMap = new Dictionary<string, string> { [identity] = "source-id",
            [getter.DeclarationId.Value] = "item-get", [setter.DeclarationId.Value] = "item-set" };
        var selectedField = LocalFieldDefinitions.Select(new BirFieldGet { OwnerType = fieldType, Name = "renamed" }, holderField);
        var external = new BirFieldGet { OwnerType = fieldType with { Assembly = "Other" }, Name = "storage", Sty = text };
        var index = Collect(new[] { file }, sourceMap);
        Need(ReferenceEquals(index.SourceDeclarations, sourceMap) && index.Members["ParentCarrier"][0].SourceDeclarationId == "source-id"
            && SourceReceiverType(selectedField, new Dictionary<BirLocalBinding, TypeNode>(), index) == childType
            && SourceReceiverType(external, new Dictionary<BirLocalBinding, TypeNode>(), index) == text, "snapshot relation/closed field receiver changed");
        member.Params.Value[0].Type = text;
        Need(index.Members["ParentCarrier"][0].Parameters[0] == any, "current method mutation changed the earlier scalar slot snapshot");
        Apply(file, index, refs);
        Need(method.Body.Value[0] is BirExpressionStatement { Expr.Value: BirCallInstance write }
            && write.OwnerType.Value == parentType && write.Method.Value == "$star$write"
            && write.LocalMethodDefinition != null && write.LocalMethodDefinition == setter.LocalMethodDefinition
            && ReferenceEquals(write.Recv.Value, setReceiver) && ReferenceEquals(write.Args.Value.Single(), operand)
            && ReferenceEquals(operand.Stmts.Value.Single(), nested) && ReferenceEquals(nested.Decl.Value, declaration)
            && !set.Recv.IsPresent && !set.Value.IsPresent,
            "inherited property setter lost its exact slot or cloned its owning receiver/value forest");
        Need(direct.OwnerType.Value == parentType && direct.Method.Value == "$star$selected" && direct.DeclarationId.Value == identity
            && direct.Sig.Value.Single() == any && direct.CalleeParams.Value.Single() == any && direct.Virtual.Value
            && !direct.MemberVisibility.IsPresent && !direct.MemberOwnerTypeParams.IsPresent
            && ReferenceEquals(direct.Recv.Value, directReceiver) && ReferenceEquals(direct.Args.Value.Single(), argument)
            && method.Body.Value[1] is BirExpressionStatement { Expr.Value: BirCast { E.Value: BirCallInstance retained } }
            && ReferenceEquals(retained, direct), "selected ID did not outrank stale name/signature or original call was cloned");
        var result = (BirValueBlock)((BirReturn)method.Body.Value[2]).Value.Value;
        var branch = (BirConditional)result.Result.Value;
        Need(branch.Then.Value is BirCast { Type.Value: TypeNode.Fqn { Name: "kotlin.String" }, E.Value: BirCallInstance read }
            && read.Method.Value == "$star$read" && read.Ret.Value == any && read.Sty.Value == any
            && read.PropertyName.Value == "item" && read.PropertyAccessor.Value == "get"
            && ReferenceEquals(read.Recv.Value, getReceiver) && !get.Recv.IsPresent,
            "return/valueBlock/conditional expected result or physical getter association changed");
        static bool Throws(Action action) { try { action(); return false; } catch (InvalidOperationException) { return true; } }
        var ambiguous = new Index();
        ambiguous.Members["Ambiguous"] = new() {
            new("first", "same", null, Array.Empty<TypeNode>(), any, 0, "same-id"),
            new("second", "same", null, Array.Empty<TypeNode>(), text, 0, "same-id"),
        };
        Need(Throws(() => SelectSlot(ambiguous, refs, new TypeNode.Fqn("Ambiguous"), null, "same", null, 0, 0, "same-id", null)),
            "a selected declaration reaching two physical contracts was guessed or collapsed by return-insensitive identity");
        Need(Throws(() => SelectSlot(ambiguous, refs, new TypeNode.Fqn("Ambiguous"), null, "same", null, 0, 0, null, null)),
            "an existential receiver use without a selected declaration was searched by name");
        var clr = new Index();
        using var clrRefs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location]);
        var face = clrRefs.ResolveRefTypeIn(typeof(IReadOnlyCollection<>).FullName, typeof(object).Assembly.GetName().Name);
        var count = face.GetProperty("Count").GetMethod;
        ReferenceMetadataIndex.MetadataMethodSlot CountOn(string argument) =>
            new(clrRefs.MetadataInterfaceRoot(face, [new TypeNode.Fqn(argument)]), count);
        var textCount = CountOn("System.String");
        var intCount = CountOn("System.Int32");
        var selectedCount = new MethodDefinitionIdentity();
        clr.Members["ClrCarrier"] = new() {
            new("$star$get_count$0", "count", "get", [], any, 0, LocalDefinition: selectedCount, NativeAccessors: [textCount]),
            new("$star$get_count$1", "count", "get", [], any, 0, LocalDefinition: new MethodDefinitionIdentity(), NativeAccessors: [intCount]),
        };
        clr.SemanticOwnerByPhysical["ClrCarrier"] = new TypeNode.Fqn("ClrSource");
        var carrier = new BirLocalBinding();
        var linked = new BirPropertyGet { Name = "count", PropertyName = "count", PropertyAccessor = "get",
            Recv = new BirLocal { Binding = carrier } };
        ClrMemberResolution.LinkSelectedNativeProperty(clrRefs, linked, clrRefs.ScopedTypeNode(face, [new TypeNode.Fqn("System.String")]), count);
        var countCall = BindSourceCall(linked, new Dictionary<BirLocalBinding, TypeNode> { [carrier] = new TypeNode.Fqn("ClrCarrier") },
            clr, clrRefs, null) as BirCallInstance;
        Need(countCall?.LocalMethodDefinition == selectedCount && countCall.Method.Value == "$star$get_count$0"
            && !countCall.MemberRef.IsPresent && !linked.Recv.IsPresent
            && SelectSlot(clr, clrRefs, new TypeNode.Fqn("ClrCarrier"), null, "count", "get", 0, 0, null,
                selectedNativeAccessor: CountOn("System.Object")) == null,
            "a substituted CLR accessor was reselected on a different constructed declaring type");
        var exact = RuntimeMethodDefinitions.IdentityOf(getter);
        var previous = index.Members["ParentCarrier"][1];
        index.Members["ParentCarrier"].Insert(0, previous with { LocalDefinition = new MethodDefinitionIdentity() });
        Need(Throws(() => SelectSlot(index, refs, parentType, parentType, "item", "get", 0, 0, "item-get", null))
            && SelectSlot(index, refs, parentType, parentType, "ignored", null, 0, 0, null, exact)?.Slot.LocalDefinition == exact,
            "distinct local definitions were merged by descriptor, or a selected definition was re-searched by source name");
        index.Members["ParentCarrier"].RemoveAt(0);
        var once = file.DeepClone(); Apply(file, index, refs);
        Need(file.StructurallyEquals(once) && ReferenceEquals(file.Methods.Value.Single(), method), "physical slot use was rebound repeatedly");
        Console.WriteLine("[source existential receiver] self-test OK (same scalar snapshot, exact ID/inheritance/property slots, MOVE/result contexts, field frames and ambiguity)");
    }
}
