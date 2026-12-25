using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ValueSlotNullableWrite
{
    internal static void SelfTestSource()
    {
        var integer = new TypeNode.Fqn("kotlin.Int");
        var text = new TypeNode.Fqn("kotlin.String");
        var nullable = new TypeNode.Nullable(integer);
        bool IsValue(TypeNode.Fqn type) => type.Name == integer.Name;
        var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location, typeof(Enumerable).Assembly.Location,
            System.Reflection.Assembly.Load("System.Runtime").Location });
        TypeNode Owner(TypeNode argument) => refs.PlatformTypeNode("System.Threading.ThreadLocal`1", [argument]);
        var nullableValue = new BirVariable { Name = "source", Type = nullable };
        var source = new BirLocal { Binding = nullableValue.Binding };
        var unwrap = ClrMemberResolution.Authored(refs, new BirPropertySet { Type = Owner(integer), Name = "Value", Value = source });
        var bare = new BirVariable { Name = "bare", Type = integer };
        var wrapValue = new BirLocal { Binding = bare.Binding };
        var wrap = ClrMemberResolution.Authored(refs, new BirPropertySet { Type = Owner(nullable), Name = "Value", Value = wrapValue });
        wrap.Type = new TypeNode.Oblivious(wrap.Type.Value);
        var read = ClrMemberResolution.Authored(refs, new BirPropertyGet { Type = Owner(nullable), Name = "Value", Ret = integer, Sty = integer });
        var readNullStamp = ClrMemberResolution.Authored(refs, new BirPropertyGet { Type = Owner(nullable), Name = "Value", Ret = integer,
            Sty = OptionalField<TypeNode>.Null });
        var opaque = DefaultBirCarrier.Create(0, new BirIsInstance { Type = new TypeNode.Nullable(text),
            E = new BirConstant { Type = text, Value = new BirLiteral.TextLiteral("opaque") } });
        var bytes = ((BirOpaqueBytes)opaque.Args.Value[2]).Bytes.Value.ToArray();
        var parameter = new BirParameter { Name = "argument", Type = integer, Attrs = new[] { opaque } };
        var method = new BirFunctionDeclaration { Name = "slots", Params = new[] { parameter }, Ret = new TypeNode.Fqn("kotlin.Unit"),
            Body = new IBirStatement[] {
                nullableValue,
                new BirExpressionStatement { Expr = unwrap },
                bare,
                new BirExpressionStatement { Expr = wrap },
                new BirExpressionStatement { Expr = read }, new BirExpressionStatement { Expr = readNullStamp },
            } };
        var file = new BirFileDeclaration { Methods = new[] { method } };
        Apply(file, refs, IsValue);
        if (!ReferenceEquals(file.Methods.Value[0], method) || !ReferenceEquals(method.Params.Value[0], parameter)
            || unwrap.Value.Value is not BirNullableValue { Elem.Value: var extracted } || extracted != integer
            || wrap.Value.Value is not BirNullableWrap { Elem.Value: var wrapped } || wrapped != integer
            || read.Ret.Value != nullable || read.Sty.Value != nullable
            || readNullStamp.Ret.Value != nullable || !readNullStamp.Sty.IsNull)
            throw new InvalidOperationException("Typed platform slots lost lexical types, declared storage or occurrence/presence identity");

        SelectedStorageOwnsNullableShape(integer, nullable, IsValue);

        var numbers = new TypeNode.Fqn("Numbers");
        var iterableInteger = new TypeNode.Fqn("kotlin.collections.Iterable", new[] { integer });
        var numberDeclaration = new BirClassDefinition { Name = numbers.Name, Kind = "class", Interfaces = new TypeNode[] { iterableInteger } };
        var operand = new BirLocal { Binding = new BirLocalBinding(), Sty = numbers };
        var unchanged = new BirLocal { Binding = new BirLocalBinding(), Sty = numbers };
        var call = new BirCallStatic { Method = "consume", Sig = new TypeNode[] {
                new TypeNode.Fqn("Box", new TypeNode[] { nullable }),
                new TypeNode.Fqn("kotlin.collections.Iterable", new TypeNode[] { nullable }),
                new TypeNode.Fqn("kotlin.collections.List", new TypeNode[] { nullable }),
            }, Args = new IBirExpression[] { unchanged, operand, new BirLocal { Binding = new BirLocalBinding(), Sty = numbers } } };
        var iterableFile = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { numberDeclaration },
            Methods = new[] { new BirFunctionDeclaration { Name = "iterables", Ret = new TypeNode.Fqn("kotlin.Unit"),
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = call } } } } };
        var definitions = new Dictionary<string, SupertypeGraph.Def>(StringComparer.Ordinal);
        ValueElementIterableCoercion.Apply(iterableFile, IsValue, definitions, refs);
        if (!ReferenceEquals(call.Args.Value[0], unchanged) || call.Args.Value[2] is not BirLocal
            || call.Args.Value[1] is not BirGenericStatic { Method.Value: "Cast" } adapter
            || !ReferenceEquals(adapter.Args.Value[0], operand)
            || adapter.TypeArgs.Value[0] != new TypeNode.Fqn("object")
            || adapter.Sty.Value is not TypeNode.Fqn { Assembly: not null, Args: [TypeNode.Fqn { Name: "object" }] }
            || adapter.MemberRef.Value.Assembly.Value != "System.Linq" || adapter.ResolvedMemberParams.IsPresent
            || adapter.MemberRef.Value.ParameterTypes.Value.Single() != ReferenceMetadataIndex.ClrDefinitionType(refs.CoreType("System.Collections.IEnumerable"))
            || !definitions.ContainsKey(numbers.Name))
            throw new InvalidOperationException("Typed iterable coercion lost selected-slot position or the exact boxing adapter");
        ValueElementIterableCoercion.Apply(iterableFile, IsValue, definitions, refs);
        if (!ReferenceEquals(call.Args.Value[1], adapter))
            throw new InvalidOperationException("Typed iterable coercion wrapped an already selected adapter twice");

        var valueArray = new TypeNode.Array(nullable);
        var constructions = new IBirExpression[] {
            new BirNewArray { Elem = integer, Elems = Array.Empty<IBirExpression>() },
            new BirNewArraySized { Elem = integer, Size = new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(0) } },
            new BirNewArrayInit { Elem = integer, Size = new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(0) } },
        };
        var item = new BirParameter { Name = "item", Type = text };
        var nullableTest = new BirIsInstance { Type = new TypeNode.Nullable(text), E = new BirLocal { Binding = item.Binding } };
        var plainTest = new BirIsInstance { Type = text, E = new BirLocal { Binding = item.Binding } };
        var locals = constructions.Select((construction, index) => new BirVariable {
            Name = "array" + index, Type = valueArray, Init = OptionalField<IBirExpression>.Of(construction),
        }).ToArray();
        var arrayFile = new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration {
            Name = "arrays", Ret = new TypeNode.Fqn("kotlin.Unit"), Params = new[] { item },
            Body = locals.Cast<IBirStatement>().Concat(new IBirStatement[] {
                new BirExpressionStatement { Expr = nullableTest }, new BirExpressionStatement { Expr = plainTest },
            }).ToArray(),
        } } };
        ArrayNullableElemCanonicalization.Apply(arrayFile, IsValue);
        NullableIsInstMatch.Apply(arrayFile);
        if (((BirNewArray)constructions[0]).Elem.Value != new TypeNode.Fqn("object")
            || ((BirNewArraySized)constructions[1]).Elem.Value != new TypeNode.Fqn("object")
            || ((BirNewArrayInit)constructions[2]).Elem.Value != new TypeNode.Fqn("object")
            || !nullableTest.NullMatches.OrDefault() || plainTest.NullMatches.IsPresent
            || !bytes.AsSpan().SequenceEqual(((BirOpaqueBytes)opaque.Args.Value[2]).Bytes.Value))
            throw new InvalidOperationException("Typed nullable array/isInst lowering missed an owning operand or entered an opaque default");
        Console.WriteLine("[typed nullable prefix] self-test OK (platform slots, iterable targets, array elements, nullable isInst, identities and opaque defaults)");
    }

    interface SelectedNullableSlot<T> { T Value { get; set; } }
    sealed class ReceiverWithDecoy<TDecoy, TSelected> : SelectedNullableSlot<TSelected>
    {
        public TDecoy Value { get; set; }
        TSelected SelectedNullableSlot<TSelected>.Value { get; set; }
    }

    static void SelectedStorageOwnsNullableShape(TypeNode.Fqn integer, TypeNode.Nullable nullable, ValueTypeOracle isValue)
    {
        var receiver = ReferenceMetadataIndex.ClrDefinitionType(typeof(ReceiverWithDecoy<,>)) with {
            Args = [integer, nullable],
        };
        var declaring = ReferenceMetadataIndex.ClrDefinitionType(typeof(SelectedNullableSlot<>));
        var ownerArgument = new TypeNode.Tv("type", 0);
        BirMemberReference Accessor(bool write) => BirMemberReference.FromPhysical(new MemberRefNode(
            MemberRefNode.Kinds.PropertyAccessor, declaring.Assembly, declaring with { Assembly = null, Args = [nullable] },
            write ? "set_Value" : "get_Value", 0, write ? MemberRefNode.Void : ownerArgument, MemberRefNode.Instance,
            write ? [ownerArgument] : []));
        var source = new BirLocal { Binding = new BirLocalBinding(), Sty = integer };
        var setter = Accessor(write: true);
        var getter = Accessor(write: false);
        var write = new BirPropertySet { Type = receiver, Name = "Value", Value = source, SelectedStorage = setter };
        var read = new BirPropertyGet { Type = receiver, Name = "Value", Ret = integer, Sty = integer, MemberRef = getter };
        var method = new BirFunctionDeclaration { Name = "selectedSlots", Body = new IBirStatement[] {
            new BirExpressionStatement { Expr = write }, new BirExpressionStatement { Expr = read },
        } };
        using var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location, typeof(ValueSlotNullableWrite).Assembly.Location]);
        Apply(new BirFileDeclaration { Methods = new[] { method } }, refs, isValue);
        if (write.Value.Value is not BirNullableWrap { E.Value: var owned } || !ReferenceEquals(owned, source)
            || read.Ret.Value != nullable || read.Sty.Value != nullable
            || !ReferenceEquals(write.SelectedStorage.Value, setter) || !ReferenceEquals(read.MemberRef.Value, getter))
            throw new InvalidOperationException("Platform slot coercion ignored the selected accessor's declaring frame and used the receiver's namesake");

        var physicalInt = new TypeNode.Fqn("System.Int32");
        var physicalNullable = new TypeNode.Nullable(physicalInt);
        BirMemberReference Setter(TypeNode argument) => BirMemberReference.FromPhysical(new MemberRefNode(
            MemberRefNode.Kinds.PropertyAccessor, declaring.Assembly, declaring with { Assembly = null, Args = [argument] },
            "set_Value", 0, MemberRefNode.Void, MemberRefNode.Instance, [ownerArgument]));
        var wrappedSource = new BirLocal { Binding = new BirLocalBinding(), Sty = nullable };
        var wrapPhysical = new BirPropertySet { Type = receiver, Name = "Value", Value = source, SelectedStorage = Setter(physicalNullable) };
        var unwrapPhysical = new BirPropertySet { Type = receiver, Name = "Value", Value = wrappedSource, MemberRef = Setter(physicalInt) };
        void ApplyTo(params IBirExpression[] occurrences) =>
            Apply(new BirFileDeclaration { Methods = new[] { new BirFunctionDeclaration { Name = "coerce",
                Body = occurrences.Select(value => (IBirStatement)new BirExpressionStatement {
                    Expr = OptionalField<IBirExpression>.Of(value),
                }).ToArray() } } },
                refs, type => isValue(type) || type == physicalInt);
        ApplyTo(wrapPhysical, unwrapPhysical);
        if (wrapPhysical.Value.Value is not BirNullableWrap { E.Value: var original } || !ReferenceEquals(original, source)
            || unwrapPhysical.Value.Value is not BirNullableValue { E.Value: var extracted } || !ReferenceEquals(extracted, wrappedSource))
            throw new InvalidOperationException("Platform slot coercion lost the Kotlin/CLR primitive spelling equivalence");

        var competing = new BirPropertySet { Type = receiver, Name = "Value", Value = source,
            MemberRef = Setter(physicalInt), SelectedStorage = Setter(physicalNullable) };
        try { ApplyTo(competing); }
        catch (InvalidOperationException error) when (error.Message.Contains("multiple selected storage references")) { return; }
        throw new InvalidOperationException("Platform slot coercion accepted two competing selected storage references");
    }
}
