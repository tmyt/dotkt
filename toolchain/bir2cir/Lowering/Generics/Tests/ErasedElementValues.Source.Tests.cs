using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ErasedElementValues
{
    static void SourceScalarSelfTest()
    {
        var variable = new TypeNode.Tv("method", 0);
        var refs = ReferenceMetadataIndex.Build(Array.Empty<string>());
        var projection = new KotlinGenericScalarSlots.Projection(new(), new(StringComparer.Ordinal) { "scalar" },
            null, new(StringComparer.Ordinal), refs);
        BirCallStatic Read() => new() { Target = BirStaticTarget.Kotlin("scalar", owner: new TypeNode.Fqn("Source")),
        Method = "scalar",
            Ret = ObjectType, DynRet = variable, Sty = variable, Args = Array.Empty<IBirExpression>() };
        BirLocal Local(OptionalField<BirLocalBinding> binding) => new() { Binding = binding, Sty = variable };
        var read = Read();
        var value = new BirVariable { Name = "value", Type = variable, Init = read };
        var alias = new BirVariable { Name = "alias", Type = variable, Init = Local(value.Binding) };
        var conditional = new BirConditional { Type = variable,
            Cond = OptionalField<IBirExpression>.Of(new BirConstant { Type = new TypeNode.Fqn("kotlin.Boolean"), Value = new BirLiteral.BooleanLiteral(true) }),
            Then = Local(alias.Binding), Else = Local(value.Binding) };
        var inner = new BirVariable { Name = "inner", Type = variable, Init = Local(alias.Binding) };
        var block = new BirValueBlock { Type = variable, Stmts = new IBirStatement[] { inner }, Result = Local(inner.Binding) };
        var cast = new BirCast { Type = variable, ReifiedTypeOperand = false, E = Local(alias.Binding), Sty = variable };
        var declaration = SourceTypeVector.Create(Array.Empty<TypeNode>());
        var constrained = new BirConstrainedCall { Target = BirConstrainedTarget.Kotlin(new TypeNode.Fqn("Contract"), "selected"), Method = "use",
            RecvType = variable, Recv = Local(value.Binding), Ret = ObjectType, Args = Array.Empty<IBirExpression>(),
            Sig = Array.Empty<TypeNode>(), TypeArgs = Array.Empty<TypeNode>(), SuspendCall = false,
            NullableWitnessCount = 0, MemberVisibility = "protected", _foreignDeclarationSignature = declaration,
        };
        var closure = new BirNewClosure { ClosureType = new TypeNode.Fqn("Closure"), Method = "invoke",
            Captures = new IBirExpression[] { Local(value.Binding) },
            FuncType = new TypeNode.Fn(false, ObjectType, Array.Empty<TypeNode>()),
            SynthClass = new BirClosureDefinition { Name = "Closure", Params = Array.Empty<BirLambdaParameter>(), Ret = ObjectType,
                Body = new IBirStatement[] { new BirReturn { Value = Local(value.Binding) } } },
        };
        var addressed = new BirVariable { Name = "addressed", Type = variable, Init = Read() };
        var incoming = new BirParameter { Name = "incoming", Type = ObjectType, KotlinType = variable };
        var borrowedPointer = new BirParameter { Name = "borrowedPointer", Type = new TypeNode.ByRef(ObjectType), KotlinType = variable };
        var nativeParameter = new BirParameter { Name = "nativePointer", Type = new TypeNode.ByRef(variable) };
        var callback = new BirParameter { Name = "callback", Type = new TypeNode.Fn(false, ObjectType, Array.Empty<TypeNode>()) };
        var native = new BirCallStatic { Method = "native", Sig = new TypeNode[] { new TypeNode.ByRef(variable), new TypeNode.ByRef(variable) },
            Args = new IBirExpression[] { new BirByRefOf { Inner = Local(incoming.Binding) }, new BirByRefOf { Inner = Local(addressed.Binding) } },
        };
        var borrowedCast = new BirCast { Type = variable, ReifiedTypeOperand = false, E = Read() };
        var borrowed = new BirVariable { Name = "borrowed", Type = ObjectType, Init = borrowedCast };
        var borrow = new BirCallStatic { Method = "borrow", Sig = new TypeNode[] { new TypeNode.ByRef(ObjectType) },
            Args = new IBirExpression[] { new BirByRefOf { Inner = Local(borrowed.Binding) } } };
        var pointer = new BirLocal { Binding = borrowedPointer.Binding, Sty = borrowedPointer.Type };
        var load = new BirByRefLoad { Ptr = pointer, Elem = ObjectType };
        var loaded = new BirVariable { Name = "loaded", Type = variable, Init = load };
        var nativePointer = new BirLocal { Binding = nativeParameter.Binding, Sty = nativeParameter.Type };
        var nativeLoad = new BirByRefLoad { Ptr = nativePointer, Elem = variable };
        var invocation = new BirDelegateInvoke { FuncType = new TypeNode.Fn(false, ObjectType, Array.Empty<TypeNode>()),
            Recv = new BirLocal { Binding = callback.Binding }, Args = Array.Empty<IBirExpression>() };
        var restored = new BirCast { Type = variable, _exactBridgeCast = true,
            FunctionValueRestoration = true, E = invocation };
        var callbackValue = new BirVariable { Name = "callbackValue", Type = variable, Init = restored };
        var method = new BirFunctionDeclaration { Name = "consume", Ret = ObjectType,
            TypeParams = new[] { new BirTypeParameter { Name = "T", Constraints = new TypeNode[] {
                new TypeNode.Fqn("Contract"), new TypeNode.Fqn("Bound"),
            } } },
            Params = new[] { incoming, borrowedPointer, nativeParameter, callback },
            Body = new IBirStatement[] {
                value, alias, new BirSetLocal { Binding = alias.Binding, Value = Local(value.Binding) }, addressed,
                new BirExpressionStatement { Expr = native }, new BirExpressionStatement { Expr = conditional },
                new BirExpressionStatement { Expr = block }, new BirExpressionStatement { Expr = cast },
                borrowed, new BirExpressionStatement { Expr = borrow }, loaded, new BirExpressionStatement { Expr = nativeLoad }, callbackValue,
                new BirExpressionStatement { Expr = closure }, new BirExpressionStatement { Expr = constrained },
            },
        };
        var root = new BirFileDeclaration { FileClass = "Source", Methods = new[] { method }, Types = new IBirTypeDeclaration[] {
            new BirInterfaceDefinition { Name = "Contract", Kind = "interface" },
            new BirClassDefinition { Name = "Bound", Kind = "class" },
        } };
        var parameters = method.Params.Value;
        var sourceCapture = closure.Captures.Value[0];
        var signature = constrained.Sig.Value;
        var arguments = constrained.Args.Value;
        ApplyScalarCalls(root, refs, null, call => projection.Result(call, refs));
        if (!ReferenceEquals(root.Methods.Value[0], method) || !ReferenceEquals(method.Params.Value, parameters)
            || method.Body.Value.Length != 16
            || method.Body.Value[0] is not BirVariable { Type.Value: TypeNode.Tv,
                Init.Value: BirLocal { Sty.Value: TypeNode.Fqn { Name: "object" } } savedArgument } nativeSlot
            || savedArgument.Binding.Value != incoming.Binding.Value
            || native.Args.Value[0] is not BirByRefOf { Inner.Value: BirLocal { Sty.Value: TypeNode.Tv } nativeArgument }
            || nativeArgument.Binding.Value != nativeSlot.Binding.Value
            || native.Args.Value[1] is not BirByRefOf { Inner.Value: BirLocal { Sty.Value: TypeNode.Tv } addressedUse }
            || addressedUse.Binding.Value != addressed.Binding.Value
            || value.Type.Value != ObjectType || alias.Type.Value != ObjectType || addressed.Type.Value != variable
            || read.Ret.Value != ObjectType || read.DynRet.Value != ObjectType || read.Sty.Value != ObjectType
            || conditional.Type.Value != ObjectType || block.Type.Value != ObjectType
            || cast.Type.Value != new TypeNode.Nullable(new TypeNode.Fqn("Bound"))
            || borrowed.Type.Value != ObjectType || loaded.Type.Value != ObjectType
            || borrowedCast.Type.Value != new TypeNode.Nullable(new TypeNode.Fqn("Bound"))
            || pointer.Sty.Value != new TypeNode.ByRef(ObjectType)
            || load.Elem.Value != ObjectType || load.ErasedValueVariableFact.OrDefault() != variable
            || nativeLoad.Elem.Value != variable || !ReferenceEquals(nativeLoad.Ptr.Value, nativePointer)
            || nativePointer.Sty.Value != new TypeNode.ByRef(variable) || nativeLoad.ErasedValueVariableFact.IsPresent
            || restored.Type.Value != ObjectType || restored.ErasedValueVariableFact.OrDefault() != variable
            || callbackValue.Type.Value != ObjectType || !ReferenceEquals(restored.E.Value, invocation)
            || read.ErasedValueVariableFact.OrDefault() != variable
            || ((BirLocal)alias.Init.Value).ErasedValueVariableFact.OrDefault() != variable
            || ((BirLocal)block.Result.Value).Sty.Value != ObjectType
            || ((BirLocal)block.Result.Value).ErasedValueVariableFact.OrDefault() != variable
            || closure.Captures.Value[0] is not BirCast { Type.Value: TypeNode.Fqn { Name: "object" } }
            || ReferenceEquals(((BirCast)closure.Captures.Value[0]).E.Value, sourceCapture)
            || ((BirLocal)((BirCast)closure.Captures.Value[0]).E.Value).ErasedValueVariableFact.OrDefault() != variable
            || ((BirReturn)closure.SynthClass.Value.Body.Value[0]).Value.Value is not BirLocal { Sty.Value: TypeNode.Tv }
            || ((BirExpressionStatement)method.Body.Value[^1]).Expr.Value is not BirCallInstance {
                Virtual.Value: true, DeclarationId.Value: "selected",
                Recv.Value: BirCast { Type.Value: TypeNode.Fqn { Name: "Contract" } } } restoredCall
            || !ReferenceEquals(restoredCall.Sig.Value, signature)
            || !ReferenceEquals(restoredCall.Args.Value, arguments)
            || !restoredCall.SuspendCall.HasValue
            || restoredCall.SuspendCall.Value
            || restoredCall.NullableWitnessCount.Value != 0)
            throw new InvalidOperationException("Owning scalar values lost origins, storage, lexical bindings, capture bounds or constrained facts");
        if (restoredCall.MemberVisibility.OrDefault() != "protected"
            || !ReferenceEquals(restoredCall._foreignDeclarationSignature.OrDefault(), declaration))
            throw new InvalidOperationException("Erased receiver dispatch lost the selected declaration facts");

        var ownerVariable = new TypeNode.Tv("type", 0);
        var field = new BirFieldDeclaration { Name = "field", Type = ObjectType, KotlinType = ownerVariable };
        var fieldRead = new BirFieldGet { Name = "field", OwnerType = new TypeNode.Fqn("Storage"), Recv = new BirThis(), Sty = ownerVariable };
        LocalFieldDefinitions.Select(fieldRead, field);
        var constructor = new BirConstructor { Params = Array.Empty<BirParameter>(), Body = new IBirStatement[] {
            new BirVariable { Name = "value", Type = ownerVariable, Init = fieldRead },
        } };
        var owner = new BirClassDefinition { Name = "Storage", Kind = "class", Fields = new[] { field },
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Ctors = new[] { constructor } };
        root = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { owner } };
        ApplyScalarCalls(root, refs, null, call => projection.Result(call, refs));
        if (!ReferenceEquals(owner.Fields.Value[0], field) || field.Type.Value != ObjectType
            || fieldRead.Sty.Value != ObjectType || constructor.PreStmts.IsPresent
            || field.KotlinType.Value != ownerVariable || fieldRead.ErasedValueVariableFact.OrDefault() != ownerVariable
            || ((BirVariable)constructor.Body.Value[0]).Type.Value != ObjectType)
            throw new InvalidOperationException("Owning scalar values changed this-field sources or constructor prologue presence");
        Console.WriteLine("[owning scalar values] self-test OK (native generic storage, origins, fixed-point aliases, regions, captures, bounds, constrained facts, fields and constructors)");
    }
}
