using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class NullableTvErasureCallRealign
{
    internal static void SelfTestInheritedSource()
    {
        static void Need(bool value, string message)
        { if (!value) throw new InvalidOperationException("Nullable inherited source: " + message); }
        static OptionalField<IBirExpression> E(IBirExpression value) => OptionalField<IBirExpression>.Of(value);
        var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        var text = new TypeNode.Fqn("kotlin.String");
        var erased = new TypeNode.Fqn("object");
        var ownerVariable = new TypeNode.Tv("type", 0);
        var sourceResult = new TypeNode.Array(new TypeNode.Nullable(ownerVariable));
        var physicalResult = new TypeNode.Array(erased);
        var semanticResult = new TypeNode.Array(new TypeNode.Nullable(text));
        var declaration = new BirFunctionDeclaration { Name = "array", DeclarationId = "inherited-array",
            Params = Array.Empty<BirParameter>(), Ret = sourceResult, Abstract = true, Virtual = true };
        var parent = new BirClassDefinition { Name = "ArrayBase", Kind = "class", Abstract = true,
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = new[] { declaration } };
        var derived = new BirClassDefinition { Name = "ArrayDerived", Kind = "class", Abstract = true,
            Base = new TypeNode.Fqn("ArrayBase", new[] { text }), Methods = Array.Empty<BirFunctionDeclaration>() };
        var source = new BirParameter { Name = "receiver", Type = new TypeNode.Fqn("ArrayDerived") };
        var receiver = new BirLocal { Binding = source.Binding, Sty = source.Type };
        var call = new BirCallInstance { Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("ArrayDerived"), "inherited-array"), Method = "array",
            Recv = E(receiver), Args = Array.Empty<IBirExpression>(),
            Sig = Array.Empty<TypeNode>(), Ret = semanticResult, Sty = semanticResult };
        var variable = new BirVariable { Name = "values", Type = semanticResult, Init = E(call) };
        var method = new BirFunctionDeclaration { Name = "use", Params = new[] { source },
            Ret = new TypeNode.Fqn("kotlin.Unit"), Body = new IBirStatement[] { variable } };
        var file = new BirFileDeclaration { FileClass = "ArrayUses", Methods = new[] { method },
            Types = new IBirTypeDeclaration[] { parent, derived } };
        var index = CollectDeclaredMemberRets(new[] { file }, refs);
        var row = index.ByDeclarationOwner["ArrayBase"]["inherited-array"];
        var declarations = index.ByDeclarationOwner;
        var rows = index.MethodSlots;
        var originalOrder = index.SourceApplicationOrder;
        // The canonical capture precedes declaration erasure. Continue that
        // SAME row after live declarations acquire their physical return.
        declaration.NullableGenericRet = sourceResult;
        declaration.Ret = physicalResult;
        ProjectDeclarationApplications(index);
        var frozenRowReturn = BirGraphValue.CopyType(row.Ret);
        var originalDeclaration = declaration.DeepClone();
        InheritedMemberOwnerBinding.ApplyAll(new[] { file }, refs);
        Need(call.OwnerType.Value == new TypeNode.Fqn("ArrayBase", new[] { text })
            && ReferenceEquals(call.Recv.Value, receiver), "actual inherited binding did not select the constructed base");
        // Earlier source flow may have left this ambient reader installed.
        // The new capability must explicitly enter the canonical physical mode.
        _sourceApplicationOrder = originalOrder;
        ApplyAfterInheritedOwnerBinding(file, index, _ => false, refs);
        Need(variable.Init.Value is BirCast projected && projected.Type.Value == semanticResult
            && ReferenceEquals(projected.E.Value, call) && call.Ret.Value == physicalResult && call.Sty.Value == physicalResult,
            "physical object[] result and checked string[] consumer view were not represented explicitly");
        Need(ReferenceEquals(call.Recv.Value, receiver) && ReferenceEquals(file.Methods.Value[0], method)
            && ReferenceEquals(parent.Methods.Value[0], declaration) && declaration.StructurallyEquals(originalDeclaration)
            && ReferenceEquals(index.ByDeclarationOwner, declarations) && ReferenceEquals(index.MethodSlots, rows)
            && ReferenceEquals(index.ByDeclarationOwner["ArrayBase"]["inherited-array"], row)
            && row.Ret == frozenRowReturn && index.SourceApplicationOrder == null && _sourceApplicationOrder == null,
            "reflow recaptured declarations, changed a source record/index row, or restored source argument order");
        var once = file.DeepClone();
        ApplyAfterInheritedOwnerBinding(file, index, _ => false, refs);
        Need(file.StructurallyEquals(once) && variable.Init.Value is BirCast second && ReferenceEquals(second.E.Value, call),
            "inherited reflow repeated a completed conversion");

        var integer = new TypeNode.Fqn("kotlin.Int");
        bool IsValue(TypeNode.Fqn type) => type.Name == integer.Name;
        var nested = new BirFunctionDeclaration { Name = "nested", DeclarationId = "nested-coercion",
            Params = Array.Empty<BirParameter>(), Ret = integer, Body = new IBirStatement[] {
                new BirReturn { Value = E(new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(1) }) } } };
        var actual = new BirValueBlock { Type = erased, Stmts = new IBirStatement[] {
            new BirLocalFunction { Id = "nested-coercion", Decl = nested } },
            Result = E(new BirLocal { Binding = new BirLocalBinding(), Sty = erased }) };
        var narrow = CastForErasedObjectSlot(actual, erased, integer, IsValue);
        Need(narrow is BirCast cast && cast.Type.Value == integer && ReferenceEquals(cast.E.Value, actual)
            && ReferenceEquals(((BirLocalFunction)actual.Stmts.Value[0]).Decl.Value, nested),
            "object narrowing cloned an actual operand or registered descendant");
        var value = new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(2) };
        Need(CastForErasedObjectSlot(value, integer, erased, IsValue) is BirCast boxed
            && boxed.Type.Value == erased && ReferenceEquals(boxed.E.Value, value), "value widening did not move its operand");
        Need(CastForErasedObjectSlot(actual, text, erased, IsValue) == null
            && CastForErasedObjectSlot(actual, erased, new TypeNode.ByRef(integer), IsValue) == null
            && CastForErasedObjectSlot(actual, new TypeNode.ByRef(integer), erased, IsValue) == null
            && CastForErasedObjectSlot(narrow, erased, integer, IsValue) == null
            && CastForErasedObjectSlot(actual, integer, integer, IsValue) == null,
            "reference/byref/equal slots acquired a conversion or a completed cast was wrapped twice");
        SourceUseCurrentLocalSlotsSelfTest(refs);
        Console.WriteLine("[nullable inherited source] self-test OK (canonical physical index, exact inherited array projection, stable declarations, MOVE coercions and idempotence)");
    }

    static void SourceUseCurrentLocalSlotsSelfTest(ReferenceMetadataIndex refs)
    {
        var projected = new TypeNode.Fqn("Slot", [new TypeNode.Star()]);
        var physical = new TypeNode.Fqn("object");
        var currentCarrier = new TypeNode.Fqn("CurrentCarrier");
        var semanticObject = new TypeNode.Fqn("kotlin.Any");
        var none = new TypeNode.Fqn("void");
        var owner = new TypeNode.Fqn("Consumer");
        var facade = new TypeNode.Fqn("Calls");
        BirFunctionDeclaration Setter(string identity, bool isStatic) => new() {
            Name = "set_value", PropertyName = "value", PropertyAccessor = "set", Static = isStatic,
            DeclarationId = identity, Params = new[] { new BirParameter { Name = "value", Type = projected } }, Ret = none,
        };
        var instanceSetter = Setter("instance-setter", false);
        var staticSetter = Setter("static-setter", true);
        var input = new BirParameter { Name = "value", Type = semanticObject };
        var receiverParameter = new BirParameter { Name = "receiver", Type = owner };
        var local = new BirLocal { Binding = input.Binding, Sty = semanticObject };
        var instance = new BirCallInstance { Method = "set_value", Target = BirInstanceTarget.Kotlin(owner, instanceSetter.DeclarationId),
            PropertyName = "value", PropertyAccessor = "set", Sig = new TypeNode[] { physical },
            Recv = new BirLocal { Binding = receiverParameter.Binding, Sty = owner }, Args = new IBirExpression[] { local }, Ret = none };
        var staticLocal = new BirLocal { Binding = input.Binding, Sty = semanticObject };
        var call = new BirCallStatic { Method = "set_value", Target = BirStaticTarget.Kotlin(staticSetter.DeclarationId, ownerType: facade),
            PropertyName = "value", PropertyAccessor = "set", Sig = new TypeNode[] { currentCarrier },
            Args = new IBirExpression[] { staticLocal }, Ret = none };
        var host = new BirClassDefinition { Name = owner.Name, Kind = "class", Methods = new[] { instanceSetter } };
        var file = new BirFileDeclaration { FileClass = facade.Name, Types = new IBirTypeDeclaration[] { host },
            Methods = new[] { staticSetter, new BirFunctionDeclaration { Name = "use", Ret = none, Params = new[] { input, receiverParameter },
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = instance }, new BirExpressionStatement { Expr = call } } } } };
        var index = CollectDeclaredMemberRets([file], refs);
        ProjectDeclarationApplications(index);
        instanceSetter.Params.Value[0].Type = physical;
        staticSetter.Params.Value[0].Type = currentCarrier;
        ApplyAfterInheritedOwnerBinding(file, index, _ => false, refs);
        ApplyAfterUnsafeAccessorSynthesis(file, index, _ => false, refs);
        if (!ReferenceEquals(instance.Args.Value[0], local)
            || call.Args.Value[0] is not BirCast { Type.Value: var target, E.Value: var operand }
            || target != currentCarrier || !ReferenceEquals(operand, staticLocal))
            throw new InvalidOperationException("Late nullable call flow must use the selected physical slot instead of the prior source slot");
    }
}
