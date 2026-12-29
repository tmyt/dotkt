using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class TypedPhysicalOperandNormalization
{
    internal static void SelfTest()
    {
        var integer = new TypeNode.Fqn("System.Int32");
        var boolean = new TypeNode.Fqn("System.Boolean");
        BirConstant Literal(int value) => new() { Type = integer, Value = new BirLiteral.IntegerLiteral(value) };
        BirValueBlock Boundary(TypeNode type) => new()
        {
            Type = type, Stmts = new IBirStatement[] { new BirTry { Body = Array.Empty<IBirStatement>() } },
            Result = new BirConstant { Type = type, Value = new BirLiteral.IntegerLiteral(1) },
        };
        BirCallStatic Call(params IBirExpression[] arguments) => new()
        {
            Method = "Consume", Args = arguments, Ret = integer,
        };
        var getter = BirMemberReference.FromPhysical(new MemberRefNode("method", "System.Private.CoreLib",
            new TypeNode.Fqn("System.Type"), "get_IsValueType", 0, boolean, "instance", []));
        void Normalize(BirFileDeclaration root)
        {
            new Normalizer(type => type.Name == "System.Int32",
                TypedPhysicalValueCoercion.ResultTypeOracle(new[] { root }), getter)
                .Walk(root, new Dictionary<BirLocalBinding, TypeNode>());
        }
        BirFunctionDeclaration Method(params IBirStatement[] body) => new()
        {
            Name = "Probe", Params = new[] { new BirParameter { Name = "value", Type = integer } },
            Ret = integer, Body = body,
        };
        BirFileDeclaration File(BirFunctionDeclaration method) => new() { FileClass = "ProbeFile", Methods = new[] { method } };

        var orderedInput = new BirLocal();
        var orderedCall = Call(orderedInput, Boundary(integer));
        var ordered = Method(new BirExpressionStatement { Expr = orderedCall });
        orderedInput.Binding = ordered.Params.Value[0].Binding;
        Normalize(File(ordered));
        var orderedBody = ordered.Body.Value;
        if (orderedBody.Length != 3
            || orderedBody[0] is not BirVariable { Init.HasValue: true } first
            || first.Init.Value is not BirLocal firstRead || firstRead.Binding.Value != orderedInput.Binding.Value
            || orderedBody[1] is not BirVariable { Init.HasValue: true } second
            || second.Init.Value is not BirValueBlock
            || orderedCall.Args.Value.Any(argument => argument is not BirLocal))
            throw new InvalidOperationException("Typed operand normalization lost prefix order or local snapshots");

        // A counted loop declares its variable for the operands in its body, and a
        // stack allocation needs the same empty stack as a protected region.
        var allocation = new BirValueBlock { Type = integer, Stmts = new IBirStatement[] { new BirVariable {
            Name = "buffer", Type = new TypeNode.Fqn("dotkt$stackptr"),
            Init = new BirStackAllocation { Count = Literal(1), Elem = integer } } }, Result = Literal(1) };
        var counted = new BirFor { Var = "index", From = Literal(0), To = Literal(2), Step = 1, Cmp = "<" };
        var allocatingCall = Call(new BirLocal { Binding = counted.Binding }, allocation);
        counted.Body = new IBirStatement[] { new BirExpressionStatement { Expr = allocatingCall } };
        Normalize(File(Method(counted)));
        if (counted.Body.Value.Length != 3
            || counted.Body.Value[0] is not BirVariable { Init.HasValue: true } index
            || index.Type.Value != integer || index.Init.Value is not BirLocal indexRead || indexRead.Binding.Value != counted.Binding.Value
            || counted.Body.Value[1] is not BirVariable { Init.HasValue: true } buffer
            || !ReferenceEquals(buffer.Init.Value, allocation)
            || allocatingCall.Args.Value.Any(argument => argument is not BirLocal))
            throw new InvalidOperationException("Typed operand normalization ran a stack allocation above a pending operand");

        var conditionInput = new BirLocal();
        var conditionCall = Call(conditionInput, Boundary(integer));
        var loop = new BirWhile { Cond = conditionCall, Body = Array.Empty<IBirStatement>() };
        var guarded = Method(loop);
        conditionInput.Binding = guarded.Params.Value[0].Binding;
        Normalize(File(guarded));
        if (guarded.Body.Value.Length != 1 || loop.Cond.Value is not BirValueBlock { Stmts.HasValue: true } site
            || site.Stmts.Value.Length != 2 || !ReferenceEquals(site.Result.Value, conditionCall))
            throw new InvalidOperationException("Typed operand prefixes escaped a repeated condition site");

        var arrayType = new TypeNode.Array(integer);
        var locationCall = Call(new BirArrayGet { Array = new BirLocal { Binding = new BirLocalBinding(), Sty = arrayType },
            Index = Literal(0), Elem = integer }, Boundary(integer));
        locationCall.ArgTypes = new TypeNode[] { new TypeNode.ByRef(integer), integer };
        var addresses = Method(new BirExpressionStatement { Expr = locationCall });
        Normalize(File(addresses));
        if (addresses.Body.Value[0] is not BirVariable { Type.HasValue: true, Init.HasValue: true } address
            || address.Type.Value is not TypeNode.ByRef || address.Init.Value is not BirByRefOf
            || locationCall.Args.Value[0] is not BirByRefLoad)
            throw new InvalidOperationException("Typed operand normalization copied a managed location instead of its address");

        var variable = new TypeNode.Tv("method", 0);
        var receiver = new BirParameter { Name = "receiver", Type = variable };
        var genericCall = new BirConstrainedCall
        {
            RecvType = variable, Recv = new BirLocal { Binding = receiver.Binding, Sty = variable },
            Args = new IBirExpression[] { Boundary(integer) }, Sig = new TypeNode[] { integer }, CalleeRet = integer,
        };
        var generic = Method(new BirExpressionStatement { Expr = genericCall });
        generic.Params = new[] { receiver };
        Normalize(File(generic));
        if (generic.Body.Value[0] is not BirVariable { Init.IsPresent: false }
            || generic.Body.Value[1] is not BirVariable { Init.HasValue: true } selected
            || selected.Init.Value is not BirConditional { Type.HasValue: true } split
            || split.Type.Value is not TypeNode.ByRef
            || split.Cond.Value is not BirNativeInstance { MemberRef.HasValue: true } classifier
            || classifier.Type.Value != ClrMemberResolution.ExactDeclaringOwner(classifier.MemberRef.Value)
            || genericCall.Recv.Value is not BirByRefLoad)
            throw new InvalidOperationException("Typed generic receiver lost its reference/value address split");

        var enclosing = new BirLocalBinding();
        var snapshot = new BirLocalBinding();
        var owned = new BirVariable { Type = variable, Init = new BirLocal { Binding = enclosing } };
        var receiverBlock = new BirValueBlock {
            Stmts = new IBirStatement[] { owned, new BirBranchIf {
                Id = 9, On = true, Cond = new BirConstant { Type = boolean, Value = new BirLiteral.BooleanLiteral(false) },
            }, new BirGoto { Id = 2 }, new BirLabel { Id = 2 } },
            Result = new BirLocal { Binding = owned.Binding }, Type = variable,
        };
        var location = new BirFieldGet { Name = "field", Recv = receiverBlock };
        var labelFrame = new ExecutableLabelBindings.Frame(new BirConstructor {
            PreStmts = new IBirStatement[] { new BirExpressionStatement { Expr = location } },
            Body = new IBirStatement[] { new BirLabel { Id = 9 }, new BirLabel { Id = 17 } },
        });
        var twoBranches = (BirConditional)PhysicalTypeKindTest.ReceiverAddress(variable,
            PhysicalTypeKindTest.Read(variable, getter), location, snapshot, labelFrame);
        if (twoBranches.Then.Value is not BirByRefOf { Inner.Value: BirFieldGet addressLeg } || !ReferenceEquals(addressLeg, location)
            || twoBranches.Else.Value is not BirValueBlock {
                Stmts.Value: [BirSetLocal { Value.Value: BirFieldGet { Recv.Value: BirValueBlock copiedBlock } } write],
                Result.Value: BirByRefOf { Inner.Value: BirLocal saved },
            }
            || copiedBlock.Stmts.Value is not [BirVariable { Init.Value: BirLocal freeRead } copied,
                BirBranchIf { Id.Value: 9 }, BirGoto { Id.Value: var copiedJump }, BirLabel { Id.Value: var copiedLabel }]
            || copied.Binding == owned.Binding || freeRead.Binding.Value != enclosing
            || copiedJump != copiedLabel || copiedLabel <= 17
            || copiedBlock.Result.Value is not BirLocal copiedRead || copiedRead.Binding != copied.Binding
            || write.Binding.Value != snapshot || saved.Binding.Value != snapshot)
            throw new InvalidOperationException("Receiver address staging split a free binding or reused a branch-owned declaration");

        var constructorCall = Boundary(integer);
        var constructorInput = new BirVariable { Name = "value", Type = integer, Init = Literal(2) };
        var constructor = new BirConstructor
        {
            Params = Array.Empty<BirParameter>(), Body = Array.Empty<IBirStatement>(),
            PreStmts = new IBirStatement[] { constructorInput },
            BaseArgs = new IBirExpression[] { new BirLocal { Binding = constructorInput.Binding }, constructorCall },
            DelegationSig = new TypeNode[] { integer, integer },
        };
        var constructed = new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Name = "Constructed", Kind = "class", Ctors = new[] { constructor } },
        } };
        Normalize(constructed);
        if (constructor.PreStmts.Value.Length != 3
            || constructor.PreStmts.Value[1] is not BirVariable { Init.HasValue: true } prior
            || prior.Init.Value is not BirLocal beforeBase || beforeBase.Binding.Value != constructorInput.Binding.Value
            || constructor.BaseArgs.Value.Any(argument => argument is not BirLocal))
            throw new InvalidOperationException("Typed delegation operands were not evaluated before the implicit this prefix");

        var deferred = new BirNewClosure
        {
            ClosureType = new TypeNode.Fqn("Deferred"), Captures = Array.Empty<IBirExpression>(),
            SynthClass = new BirClosureDefinition { Name = "Deferred", Params = Array.Empty<BirLambdaParameter>(),
                Ret = integer, Body = new IBirStatement[] { new BirReturn { Value = Literal(9) } } },
        };
        var deferredCall = Call(deferred, Literal(1));
        var deferredMethod = Method(new BirExpressionStatement { Expr = deferredCall });
        Normalize(File(deferredMethod));
        if (deferredMethod.Body.Value.Length != 1 || !ReferenceEquals(deferredCall.Args.Value[0], deferred))
            throw new InvalidOperationException("A deferred body was mistaken for a caller-side stack transfer");

        foreach (var (value, storage, description) in new (BirGraphValue, bool, string)[] {
            (new BirLocal { Binding = new BirLocalBinding() }, true, "local"),
            (new BirThis(), true, "this receiver"),
            (new BirArrayGet { Array = Literal(0), Index = Literal(0), Elem = integer }, true, "array element"),
            (new BirFieldGet { Member = "field" }, true, "direct field"),
            (new BirFieldGet { Member = "accessor" }, false, "field syntax resolved to accessor"),
            (new BirPropertyGet { Member = "field" }, true, "property syntax resolved to field"),
            (new BirPropertyGet { Member = "accessor" }, false, "property accessor"),
            (new BirByRefLoad { Ptr = new BirLocal { Binding = new BirLocalBinding() }, Elem = integer }, true, "managed location"),
            (Literal(1), false, "literal"),
        })
            if (CallEvalLowering.IsLvalueFormer(value) != storage)
                throw new InvalidOperationException($"Wrong storage classification for {description}");
        if (ValueStability.IsDroppable("arrayGet") || ValueStability.IsDroppable("field") || ValueStability.IsDroppable("staticField"))
            throw new InvalidOperationException("A storage read lost its dereference or class-initialization effects");

        var reference = new TypeNode.Fqn("System.Object");
        BirLocal Receiver(TypeNode type) => new() { Binding = new BirLocalBinding(), Sty = type };
        foreach (var (call, needsAddress, description) in new (BirGraphValue, bool, string)[] {
            (new BirConstrainedCall(), true, "constrained call"),
            (new BirNativeInstance { Type = integer, Recv = Literal(0) }, true, "value-type method"),
            (new BirNativeInstance { Type = reference, Recv = Receiver(reference) }, false, "reference-type method"),
            (new BirPropertySet { Type = integer, Recv = Literal(0) }, true, "value-type setter"),
            (new BirCallInstance { Recv = Receiver(variable) }, true, "generic receiver"),
            (new BirCallInstance { Recv = Receiver(new TypeNode.Nullable(variable)) }, true, "nullable generic receiver"),
            (new BirCallInstance { Recv = Receiver(reference) }, false, "ordinary reference receiver"),
        })
            if (CallEvalLowering.ReceiverNeedsAddress(call, type => type.Name == integer.Name) != needsAddress)
                throw new InvalidOperationException($"Wrong address requirement for {description}");
        Console.WriteLine("[typed physical operands] self-test OK (ordered values, stack allocations, guarded sites, exact addresses, generic receivers, delegation, deferred frames, shared classifiers)");
    }
}
