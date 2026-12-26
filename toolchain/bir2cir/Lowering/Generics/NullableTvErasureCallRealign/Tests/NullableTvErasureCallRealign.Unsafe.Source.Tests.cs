using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class NullableTvErasureCallRealign
{
    static void UnsafeSourceSelfTest()
    {
        static void Need(bool value, string reason)
        { if (!value) throw new InvalidOperationException("Post-Unsafe nullable flow: " + reason); }
        var erased = new TypeNode.Fqn("object");
        var integer = new TypeNode.Fqn("kotlin.Int");
        var nullable = new TypeNode.Nullable(integer);
        var variable = new TypeNode.Tv("method", 0);
        var nullableVariable = new TypeNode.Nullable(variable);
        BirFunctionDeclaration Entry(string name, TypeNode result, bool generated = true) => new() {
            Name = name, Ret = result, Params = Array.Empty<BirParameter>(), Generated = generated,
            TypeParams = new[] { new BirTypeParameter { Name = "M" } },
        };
        var original = Entry("original", integer, false); original.DeclarationId = "original-id";
        var owner = new BirClassDefinition { Kind = "class", Name = "Host", Methods = new[] { original } };
        var lifted = Entry("moved", nullableVariable); lifted.SemanticOwner = "Host"; lifted.DeclarationId = "lifted-id";
        var file = new BirFileDeclaration { FileClass = "Facade", Types = new IBirTypeDeclaration[] { owner }, Methods = new[] { lifted } };
        var index = CollectDeclaredMemberRets(new[] { file });
        var originalSnapshot = index.ByDeclarationOwner["Host"]["original-id"];
        var liftedSnapshot = index.SelectedMethod(lifted.LocalMethodDefinition, new TypeNode.Fqn("Facade"));
        ProjectDeclarationApplications(index);
        original.Ret = new TypeNode.Fqn("ChangedPhysicalResult");
        lifted.Ret = erased;
        TypeOwnershipLowering.ApplyAll([file], index.MoveMethods);
        Need(liftedSnapshot?.Ret == nullableVariable && index.SelectedMethod(lifted.LocalMethodDefinition, new TypeNode.Fqn("Facade")) == null
            && LookupDeclarationIdentity("lifted-id", new TypeNode.Fqn("Facade"), index) == null
            && ReferenceEquals(index.SelectedMethod(lifted.LocalMethodDefinition, new TypeNode.Fqn("Host")), liftedSnapshot)
            && ReferenceEquals(LookupDeclarationIdentity("lifted-id", new TypeNode.Fqn("Host"), index), liftedSnapshot),
            "physical owner placement did not move the same captured MethodDef slot");
        var local = Entry("access", erased); local.DeclarationId = "generated-id";
        local.TypeParams = new[] { new BirTypeParameter { Name = "M" } };
        local.NullableGenericRet = nullableVariable; local.NullableErasureOwnershipKnown = true;
        local.Params = new[] { new BirParameter { Name = "value", Type = erased, NullableGeneric = nullableVariable } };
        var independentAbi = Entry("independentAbi", erased); independentAbi.NullableErasureOwnershipKnown = true;
        independentAbi.RetKotlinType = variable;
        var external = Entry("external", erased); external.NullableGenericRet = nullableVariable;
        var constructed = Entry("constructed", new TypeNode.Fqn("Box", new TypeNode[] { variable }));
        constructed.NullableErasureOwnershipKnown = true;
        constructed.NullableGenericRet = new TypeNode.Fqn("Box", new TypeNode[] { nullableVariable });
        var notGenerated = Entry("notGenerated", integer, false);
        var sameName = Entry("access", new TypeNode.Fqn("kotlin.String"));
        sameName.Params = local.Params;
        owner.Methods = owner.Methods.Value.Concat(new[] { local, independentAbi, external, constructed, notGenerated, sameName }).ToArray();
        var holderEntry = Entry("holderEntry", erased); holderEntry.NullableErasureOwnershipKnown = true;
        holderEntry.NullableGenericRet = nullableVariable; holderEntry.DeclarationId = "holder-id";
        var holder = new BirClassDefinition { Kind = "class", Name = "Holder", Methods = new[] { holderEntry } };
        file.Types = new IBirTypeDeclaration[] { owner, holder };
        var top = Entry("top", erased); top.NullableErasureOwnershipKnown = true; top.NullableGenericRet = nullableVariable;
        file.Methods = new[] { top };
        var beforeGenerated = index.BindSourceVisibility();
        CollectNewSyntheticTypes(file, index);
        CollectNewSyntheticMembers(file, index);
        var host = new TypeNode.Fqn("Host");
        var definition = RuntimeMethodDefinitions.IdentityOf(local);
        DeclSig InsideHost(BirFunctionDeclaration entry) => index.SelectedMethod(RuntimeMethodDefinitions.IdentityOf(entry), host);
        var selected = InsideHost(local);
        Need(selected != null && beforeGenerated.SelectedMethod(definition, host) == null
            && index.SelectedMethod(definition, new TypeNode.Fqn("Holder")) == null
            && ReferenceEquals(index.SelectedMethod(RuntimeMethodDefinitions.IdentityOf(original), host), originalSnapshot),
            "late MethodDef admission leaked or recaptured a declaration");
        Need(ReferenceEquals(originalSnapshot, index.ByDeclarationOwner["Host"]["original-id"])
            && originalSnapshot.Ret == integer && !index.ByDeclarationOwner["Host"].ContainsKey("generated-id")
            && InsideHost(notGenerated) == null && InsideHost(sameName)?.Ret == sameName.Ret.Value,
            "new MethodDefs shared a name entry or changed source declaration eligibility");
        Need(selected.NullableErasureOwnershipKnown && selected.Ret == nullableVariable && selected.Params[0] == nullableVariable
            && InsideHost(external).Ret == erased && !InsideHost(external).NullableErasureOwnershipKnown
            && InsideHost(independentAbi).NullableErasureOwnershipKnown
            && InsideHost(independentAbi).Ret == erased && InsideHost(constructed).Ret == constructed.Ret.Value,
            "selected local nullable ownership, independent scalar ABI or materialized companion selection changed");
        var held = index.SelectedMethod(holderEntry.LocalMethodDefinition, new TypeNode.Fqn("Holder"));
        Need(ReferenceEquals(index.ByDeclarationOwner["Holder"]["holder-id"], held) && held.NullableErasureOwnershipKnown
            && index.SelectedMethod(RuntimeMethodDefinitions.IdentityOf(top), new TypeNode.Fqn("Facade")).NullableErasureOwnershipKnown
            && holderEntry.NullableErasureOwnershipKnown.Value,
            "new-type/member admission did not share the same pre-consumption ownership facts");

        var nested = new BirInlineLambda { Params = Array.Empty<BirLambdaParameter>(), Body = Array.Empty<IBirStatement>(),
            Result = OptionalField<IBirExpression>.Of(new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(7) }) };
        var argument = new BirValueBlock { Stmts = new IBirStatement[] { new BirVariable { Name = "callback",
            Type = new TypeNode.Fn(false, integer, Array.Empty<TypeNode>()), Init = OptionalField<IBirExpression>.Of(nested) } },
            Result = OptionalField<IBirExpression>.Of(new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(4) }) };
        var call = new BirCallInstance { Target = BirInstanceTarget.Lowered(host), Method = "access", Ret = nullable, Sty = nullable,
            LocalMethodDefinition = definition, Sig = new TypeNode[] { erased },
            TypeArgs = new TypeNode[] { integer }, Args = new IBirExpression[] { argument } };
        var hostParameter = new BirParameter { Name = "host", Type = host };
        var receiver = new BirLocal { Binding = hostParameter.Binding, Sty = hostParameter.Type };
        call.Recv = OptionalField<IBirExpression>.Of(receiver);
        var value = new BirVariable { Name = "result", Type = nullable, Init = OptionalField<IBirExpression>.Of(call) };
        var caller = Entry("caller", erased, false);
        caller.Params = new[] { hostParameter };
        caller.Body = new IBirStatement[] { value };
        file.Methods = file.Methods.Value.Append(caller).ToArray();
        ApplyAfterUnsafeAccessorSynthesis(file, index, type => type.Name == "kotlin.Int", null);
        Need(value.Init.Value is BirCast { Type.Value: var target, E.Value: var inner } && target == nullable && ReferenceEquals(inner, call)
            && call.Ret.Value == erased && call.Sty.Value == erased && ReferenceEquals(call.Recv.Value, receiver)
            && call.Args.Value[0] is BirCast { Type.Value: var argumentTarget, E.Value: var actualArgument }
            && argumentTarget == erased && ReferenceEquals(actualArgument, argument)
            && argument.Stmts.Value[0] is BirVariable { Init.Value: var actualNested } && ReferenceEquals(actualNested, nested),
            "reflow did not move the exact call/argument/registered callable through the physical object seam");
        var once = file.DeepClone();
        ApplyAfterUnsafeAccessorSynthesis(file, index, type => type.Name == "kotlin.Int", null);
        Need(file.StructurallyEquals(once), "post-Unsafe body flow is not idempotent");
        ConsumeNullableErasureOwnership(file);
        Need(!local.NullableErasureOwnershipKnown.IsPresent && !holderEntry.NullableErasureOwnershipKnown.IsPresent
            && !top.NullableErasureOwnershipKnown.IsPresent && selected.NullableErasureOwnershipKnown
            && index.SourceApplicationOrder == null && _sourceApplicationOrder == null,
            "ownership consumption changed snapshot facts or revived source application order");

        var sourceField = new TypeNode.Fqn("Box", new TypeNode[] { new TypeNode.Nullable(new TypeNode.Tv("type", 0)) });
        var storage = new BirFieldDeclaration { Name = "value", Type = sourceField, _nativeLocation = true };
        var collision = new BirFieldDeclaration { Name = "collision", Type = integer };
        var fields = new BirClassDefinition { Kind = "class", Name = "Fields", Fields = new[] { storage, collision }, Properties = new[] {
            new BirPropertyDeclaration { Name = "value", Type = sourceField, IndexParameters = Array.Empty<TypeNode>() },
            new BirPropertyDeclaration { Name = "collision", Type = erased, IndexParameters = Array.Empty<TypeNode>() },
        } };
        fields.TypeParams = new[] { new BirTypeParameter { Name = "T" } };
        var fieldFile = new BirFileDeclaration { FileClass = "FieldsFile", Types = new IBirTypeDeclaration[] { fields } };
        var read = LocalFieldDefinitions.Select(new BirFieldGet { Name = "collision" }, collision);
        var write = LocalFieldDefinitions.Select(new BirSetField { Name = "value" }, storage);
        var fieldIndex = CollectDeclaredMemberRets(new[] { fieldFile });
        ProjectDeclarationApplications(fieldIndex);
        var old = fieldIndex.FieldStorage(storage.LocalFieldDefinition);
        storage.Type = erased;
        BackingFieldRename.ApplyAll(new[] { fieldFile });
        var fieldOwner = new TypeNode.Fqn("Fields", [integer]);
        Need(fieldIndex.FieldStorage(write.LocalFieldDefinition) == old && storage.Name.Value == BackingFieldRename.Mangle("value")
            && collision.Name.Value == BackingFieldRename.Mangle("collision")
            && SelectFieldSlot(read, fieldOwner, fieldIndex) == integer
            && SelectFieldSlot(new BirFieldGet { Name = "collision" }, fieldOwner, fieldIndex) == null
            && storage._nativeLocation.Value, "field rename or property shadowing changed the selected storage snapshot");
        var born = new BirFieldDeclaration { Name = "born", Type = integer };
        fields.Fields = fields.Fields.Value.Append(born).ToArray();
        CollectNewSyntheticTypes(fieldFile, fieldIndex);
        Need(fieldIndex.FieldStorage(born.LocalFieldDefinition) == null
            && fieldIndex.FieldStorage(storage.LocalFieldDefinition) == old, "admission changed a captured field");
        var bornId = LocalFieldDefinitions.IdentityOf(born);
        var beforeBirth = fieldIndex.BindSourceVisibility();
        CollectNewSyntheticTypes(fieldFile, fieldIndex);
        Need(beforeBirth.FieldStorage(bornId) == null, "late FieldDef admission changed an earlier visibility view");
        Need(fieldIndex.FieldStorage(bornId) == integer && fieldIndex.FieldStorage(storage.LocalFieldDefinition) == old,
            "a newly admitted field did not retain its exact type or replaced a captured field");
        var nestedStorage = new BirFieldDeclaration { Name = "slot", Type = new TypeNode.Tv("type", 0) };
        var nestedOwner = new BirClassDefinition { Name = "Outer.Inner", Kind = "class", SemanticOwner = "Outer",
            Mods = new BirModifiers { Inner = true }, OuterTypeParamCount = 1,
            TypeParams = new[] { new BirTypeParameter { Name = "Own" } },
            CapturedTypeParams = new[] { new BirTypeParameter { Name = "Enclosing" } },
            Fields = new[] { nestedStorage } };
        var nullableInt = new TypeNode.Nullable(integer);
        var input = new BirParameter { Name = "input", Type = integer };
        var operand = new BirLocal { Binding = input.Binding, Sty = integer };
        var nestedStore = LocalFieldDefinitions.Select(new BirSetField {
            Name = "display-only", OwnerType = new TypeNode.Fqn("Outer.Inner", [new TypeNode.Fqn("kotlin.String"), nullableInt]),
            Recv = new BirLocal { Binding = new BirLocalBinding() }, Value = operand,
        }, nestedStorage);
        var nestedFile = new BirFileDeclaration { FileClass = "NestedStorage", Types = new IBirTypeDeclaration[] { nestedOwner }, Methods = new[] {
            new BirFunctionDeclaration { Name = "store", Ret = new TypeNode.Fqn("void"),
                Params = new[] { input }, Body = new IBirStatement[] { nestedStore } },
        } };
        var nestedIndex = CollectDeclaredMemberRets([nestedFile]);
        TypeOwnershipLowering.ProjectInnerApplications([nestedFile], null);
        ProjectDeclarationApplications(nestedIndex);
        ApplyAfterUnsafeAccessorSynthesis(nestedFile, nestedIndex, type => type == integer, null);
        Need(nestedStore.OwnerType.Value is TypeNode.Fqn { Args: [var enclosing, var own] }
            && enclosing == nullableInt && own == new TypeNode.Fqn("kotlin.String")
            && nestedStore.Value.Value is BirNullableWrap { Elem.Value: var element, E.Value: var stored }
            && element == integer && ReferenceEquals(stored, operand),
            "the selected field store did not use the placed declaring-type frame");
        Console.WriteLine("[source post-Unsafe nullable] canonical admission, physical flow, ownership and field transitions: OK");
    }
}
