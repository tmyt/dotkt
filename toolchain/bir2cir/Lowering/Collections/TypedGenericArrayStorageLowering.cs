using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// The late physical array operations consume System.Array storage already chosen
// by representation lowering. Earlier array construction/type-check owners are
// still separate; this walker does not reinterpret their Kotlin type policy.
static class TypedGenericArrayStorageLowering
{
    static TypeNode.Fqn Type(string name) => new(name);
    // Synthetic local reads can occur at several use sites. Actual operands are
    // moved once: copying them would detach any captured callable declarations
    // from their already-established source bindings.
    static IBirExpression UseOperand(IBirExpression expression) => expression is BirLocal local
        ? (IBirExpression)local.Rewrite(value => value) : expression;
    static BirLocal Local(BirLocalBinding binding, TypeNode type) => new() { Binding = binding, Sty = type };
    static BirConstant Int(int value) => new() { Type = Type("System.Int32"), Value = new BirLiteral.IntegerLiteral(value) };
    static BirVariable Var(TypeNode type, IBirExpression value) => new() { Type = type, Init = OptionalField<IBirExpression>.Of(value) };
    static BirNativeInstance Call(ReferenceMetadataIndex refs, string method, IBirExpression receiver,
        string[] parameters, params IBirExpression[] arguments) =>
        ClrMemberResolution.PlanArrayStorageCall(null, refs, method, parameters)
            .Instance(UseOperand(receiver), arguments.Select(UseOperand).ToArray());

    internal const string RuntimeOwner = "DotKt.Runtime.CompilerServices.ProjectedArrayStorageKt";
    internal static BirCallStatic Runtime(string method, TypeNode result, TypeNode[] signature, params IBirExpression[] operands)
        => LocalRuntimeStaticCalls.Call(RuntimeOwner, method, result, signature, null, operands);

    internal static BirCast Read(IBirExpression receiver, IBirExpression index, TypeNode result,
        ReferenceMetadataIndex refs, TypeNode.Tv witness = null) => new() {
        Type = result, Sty = result, E = witness == null
            ? Runtime("readProjectedArray", Type("System.Object"), [refs.ArrayStorageType, Type("System.Int32")], receiver, index)
            : Runtime("readProjectedElement", Type("System.Object"),
                [refs.ArrayStorageType, Type("System.Int32"), refs.PlatformTypeNode("System.Type")],
                receiver, index, new BirClassReference { Type = witness }),
    };

    internal static BirCallStatic Store(BirArraySet store, IBirExpression value, ReferenceMetadataIndex refs) =>
        Runtime("writeProjectedArray", Type("void"), [refs.ArrayStorageType, Type("System.Int32"), Type("System.Object")],
            store.Array.Value, store.Index.Value, value);

    // A vector whose *actual* component is an ordinary non-generic class
    // stores its values directly. A covariantly viewed Derived<T>[] may
    // need logical storage, even when the static Base is locally declared.
    // Evaluate all Kotlin operands before inspecting the runtime vector.
    internal static BirValueBlock PlainClassAccess(IBirExpression receiver, IBirExpression offset,
        IBirExpression value, TypeNode component, ReferenceMetadataIndex refs)
    {
        var vector = new TypeNode.Array(component);
        var storage = refs.ArrayStorageType;
        var array = Var(storage, receiver);
        var position = Var(Type("System.Int32"), offset);
        var statements = new List<IBirStatement> { array, position };
        BirLocal ReadVar(BirVariable v) => Local(v.Binding.Value, v.Type.Value);
        BirCast ExactVector() => new() { Type = vector, E = ReadVar(array) };
        IBirExpression direct, projected;
        if (value == null)
        {
            direct = new BirArrayGet { Array = ExactVector(), Index = ReadVar(position), Elem = component };
            projected = Read(ReadVar(array), ReadVar(position), component, refs);
        }
        else
        {
            var item = Var(Type("System.Object"), value);
            statements.Add(item);
            direct = new BirArraySet { Array = ExactVector(), Index = ReadVar(position), Elem = component,
                Value = new BirCast { Type = component, E = ReadVar(item) } };
            projected = Runtime("writeProjectedArray", Type("void"),
                [storage, Type("System.Int32"), Type("System.Object")],
                ReadVar(array), ReadVar(position), ReadVar(item));
        }
        var result = value == null ? component : Type("void");
        return new BirValueBlock { Type = result, Stmts = statements.ToArray(), Result = new BirConditional {
            Type = result, Cond = new BirBinaryOperation { Op = "==", Lhs = new BirRuntimeClass { E = ReadVar(array) },
                Rhs = new BirClassReference { Type = vector } }, Then = OptionalField<IBirExpression>.Of(direct),
            Else = OptionalField<IBirExpression>.Of(projected) } };
    }

    internal static BirGraphValue LowerOperation(BirGraphValue node, ReferenceMetadataIndex refs,
        TypeNode receiverType = null)
    {
        if (node is BirArrayGet { SourceClrBoundary: true }) return node;
        var receiver = node switch {
            BirArrayGet value => value.Array.OrDefault(),
            BirArraySet value => value.Array.OrDefault(),
            BirArrayLength value => value.Array.OrDefault(),
            BirForArray value => value.Array.OrDefault(),
            _ => null,
        };
        if (receiver == null) return node;
        receiverType ??= (receiver as BirGraphValue)?.ResultTypeStamp
            ?? (receiver switch {
                BirLocal value => value.Sty.OrDefault(),
                BirConstant value => value.Type.OrDefault(),
                BirCast value => value.Type.OrDefault(),
                BirFieldGet value => value.Type.OrDefault() ?? value.MemberType.OrDefault(),
                _ => null,
            });
        if (receiverType is TypeNode.Nullable nullable) receiverType = nullable.Of;
        if (refs?.IsArrayStorageType(receiverType) != true) return node;
        return node switch {
            BirArrayGet value => Read(receiver, value.Index.Value, value.Elem.Value, refs, node.ArrayReadWitness),
            BirArraySet value => Store(value, value.Value.Value, refs),
            BirArrayLength => Call(refs, "get_Length", receiver, []),
            BirForArray value => Loop(value, receiver, refs, (a, i) => Read(a, i, value.Elem.Value, refs, node.ArrayReadWitness)),
            _ => node,
        };
    }

    internal static BirBlock Loop(BirForArray loop, IBirExpression receiver, ReferenceMetadataIndex refs,
        Func<IBirExpression, IBirExpression, IBirExpression> readElement)
    {
        var arrayType = refs.ArrayStorageType;
        var intType = Type("System.Int32");
        var array = Var(arrayType, UseOperand(receiver));
        var length = Var(intType, Call(refs, "get_Length", Local(array.Binding.Value, arrayType), []));
        var counted = new BirFor { Label = loop.Label.IsPresent ? loop.Label : OptionalField<string>.Null,
            From = Int(0), To = Local(length.Binding.Value, intType), Cmp = "<", Step = 1 };
        counted.Body = new IBirStatement[] {
            new BirVariable { Name = loop.Var, Binding = loop.Binding, Type = loop.Elem,
                Init = OptionalField<IBirExpression>.Of(readElement(Local(array.Binding.Value, arrayType), Local(counted.Binding.Value, intType))) },
        }.Concat(loop.Body.OrEmpty()).ToArray();
        return new BirBlock { Body = new IBirStatement[] { array, length, counted } };
    }

    internal static void SelfTest(ReferenceMetadataIndex refs)
    {
        var array = refs.ArrayStorageType;
        var integer = Type("System.Int32");
        var element = Type("System.String");
        if (ClrMemberResolution.PlanArrayStorageCall(null, refs, "get_Length", Array.Empty<string>()).Dispatch != "call"
            || ClrMemberResolution.PlanArrayStorageCall(null, refs, "GetValue", new[] { "System.Int32" }).Dispatch != "call"
            || ClrMemberResolution.PlanArrayStorageCall(null, refs, "GetElementType", Array.Empty<string>(), "System.Type").Dispatch != "callvirt")
            throw new InvalidOperationException("Array storage calls lost their selected nonvirtual/virtual dispatch");
        var vectorKey = new BirLocalBinding();
        var input = new BirForArray { Array = Local(vectorKey, array), Var = "element", Elem = element };
        input.Body = new IBirStatement[] { new BirExpressionStatement { Expr = Local(input.Binding.Value, element) } };
        var source = new BirGraphValue[] {
            new BirArrayGet { Array = Local(vectorKey, array), Index = Int(2), Elem = element },
            new BirArraySet { Array = Local(vectorKey, array), Index = Local(new BirLocalBinding(), integer),
                Value = Local(new BirLocalBinding(), element), Elem = element },
            new BirArrayLength { Array = Local(vectorKey, array) },
            input,
        };
        static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Typed array storage: " + message); }
        BirNativeInstance Instance(IBirExpression expression, string owner, string method,
            string result, string dispatch, params string[] parameters)
        {
            if (expression is not BirNativeInstance call) throw new InvalidOperationException("Expected native array call " + method);
            Require(call.Type.OrDefault() == refs.PlatformTypeNode(owner) && call.Method.OrDefault() == method
                && call.Ret.OrDefault() == Type(result) && call.Sty.OrDefault() == Type(result)
                && call.Dispatch.OrDefault() == dispatch && call.Args.HasValue && call.Args.Value.Length == parameters.Length
                && call.ArgTypes.HasValue && call.ArgTypes.Value.SequenceEqual(parameters.Select(Type))
                && call.MemberRef.HasValue && call.MemberRef.Value.Kind.OrDefault() == "method"
                && call.MemberRef.Value.DeclaringType.OrDefault() == Type(owner)
                && call.MemberRef.Value.Name.OrDefault() == method
                && call.MemberRef.Value.ParameterTypes.HasValue
                && call.MemberRef.Value.ParameterTypes.Value.SequenceEqual(parameters.Select(Type))
                && call.MemberRef.Value.ReturnType.HasValue,
                "exact native signature/result/dispatch changed: " + method);
            return call;
        }
        var get = (BirArrayGet)source[0];
        Require(ReferenceEquals(get, LowerOperation(get, refs, array with { Assembly = "Namesake" })),
            "a same-named CLR declaration acquired the array storage protocol");
        Require(ReferenceEquals(get, LowerOperation(get, refs, new TypeNode.Fqn(array.Name))),
            "a missing reference scope acquired the array storage protocol");
        var read = (BirCast)LowerOperation(get, refs);
        Require(read.Type.Value == element && read.Sty.Value == element && read.E.Value is BirCallStatic
            { Method.Value: "readProjectedArray", Args.Value: [var vector, var position] }
            && ReferenceEquals(vector, get.Array.Value) && ReferenceEquals(position, get.Index.Value), "lost read operands or element cast");
        var store = (BirArraySet)source[1];
        var write = (BirCallStatic)LowerOperation(store, refs);
        Require(write.Method.Value == "writeProjectedArray" && write.Args.Value is [var target, var offset, var operand]
            && ReferenceEquals(target, store.Array.Value) && ReferenceEquals(offset, store.Index.Value)
            && ReferenceEquals(operand, store.Value.Value), "lost ordered store operands");

        var length = (BirArrayLength)source[2];
        var lengthCall = Instance((IBirExpression)LowerOperation(length, refs),
            "System.Array", "get_Length", "System.Int32", "call");
        Require(lengthCall.Recv.Value is BirLocal lengthInput && lengthInput.Binding.Value == vectorKey && lengthCall.Args.Value.Length == 0,
            "length lost its exact receiver/empty argument vector");
        var loop = (BirForArray)source[3];
        var loweredLoop = (BirBlock)LowerOperation(loop, refs);
        Require(loweredLoop.Body.Value is [BirVariable { Type.Value: var receiverType }, BirVariable { Type.Value: var lengthType },
            BirFor { Cmp.Value: "<", Step.Value: 1, From.Value: BirConstant { Value.Value: BirLiteral.IntegerLiteral { Value: 0 } } }]
            && receiverType == array && lengthType == integer, "array loop lost counted receiver/length layout");
        var counted = (BirFor)loweredLoop.Body.Value[2];
        var loopLength = (BirVariable)loweredLoop.Body.Value[1];
        _ = Instance(loopLength.Init.Value, "System.Array", "get_Length", "System.Int32", "call");
        Require(counted.Label.IsPresent && !counted.Label.HasValue
            && ((BirLocal)counted.To.Value).Binding.Value == loopLength.Binding.Value
            && counted.Body.Value[0] is BirVariable { Name.Value: "element", Binding.Value: var itemBinding, Type.Value: var itemType,
                Init.Value: BirCast { Type.Value: var castType } } && itemBinding == loop.Binding.Value && itemType == element && castType == element
            && ReferenceEquals(counted.Body.Value[1], loop.Body.Value.Single()), "loop lost label, element binding or original body ownership");
        var loopRead = (BirCallStatic)((BirCast)((BirVariable)counted.Body.Value[0]).Init.Value).E.Value;
        Require(loopRead.Method.Value == "readProjectedArray" && loopRead.Args.Value is [BirLocal vectorRead, BirLocal indexRead]
            && vectorRead.Binding.Value == ((BirVariable)loweredLoop.Body.Value[0]).Binding.Value && indexRead.Binding.Value == counted.Binding.Value,
            "loop element read lost its captured array/index");
        var labelled = new BirForArray { Array = Local(vectorKey, array), Var = "element", Elem = element,
            Label = "outer", Body = Array.Empty<IBirStatement>() };
        Require(((BirFor)((BirBlock)LowerOperation(labelled, refs)).Body.Value[2]).Label.Value == "outer",
            "loop label was not retained");
        var callables = new List<BirFunctionDeclaration>();
        BirValueBlock Operand(TypeNode type)
        {
            var callable = new BirFunctionDeclaration { Name = "nested" + callables.Count,
                Params = Array.Empty<BirParameter>(), Ret = element, Body = Array.Empty<IBirStatement>() };
            callables.Add(callable);
            return new BirValueBlock { Type = type,
                Stmts = new IBirStatement[] { new BirLocalFunction { Id = callable.Name.Value, Decl = callable } },
                Result = Local(new BirLocalBinding(), type) };
        }
        var operands = new BirGraphValue[] {
            new BirArrayGet { Array = Operand(array), Index = Operand(integer), Elem = element },
            new BirArraySet { Array = Operand(array), Index = Operand(integer), Value = Operand(element), Elem = element },
            new BirArrayLength { Array = Operand(array) },
            new BirForArray { Array = Operand(array), Var = "item", Elem = element,
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = Operand(element) } } },
        };
        var observed = new List<BirFunctionDeclaration>();
        foreach (var operation in operands)
            LowerOperation(operation, refs, array).Visit(node => {
                if (node is BirFunctionDeclaration callable) observed.Add(callable);
            });
        if (observed.Count != callables.Count || callables.Any(callable =>
                observed.Count(actual => ReferenceEquals(actual, callable)) != 1))
            throw new InvalidOperationException("Typed array lowering copied or lost an owning callable operand/body");
        Console.WriteLine("[typed array operations] self-test OK (exact signatures, selected slots, storage checks, ordered values, owning bodies)");
    }
}
