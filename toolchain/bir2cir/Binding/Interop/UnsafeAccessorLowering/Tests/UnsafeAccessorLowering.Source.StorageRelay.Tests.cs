using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class UnsafeAccessorLowering
{
    static void SourceGenericStorageRelaySelfTest()
    {
        var text = new TypeNode.Fqn("kotlin.String");
        var number = new TypeNode.Fqn("kotlin.Int");
        var first = new TypeNode.Tv("type", 0);
        var second = new TypeNode.Tv("type", 1);
        var open = new TypeNode.Fqn("RelayStorage", [first, second]);
        var closed = new TypeNode.Fqn(open.Name, [text, number]);

        foreach (var floor in new[] { 8, 9 })
        {
            var enclosing = new BirClassDefinition { Name = "StorageOuter", Kind = "class" };
            var storage = new BirFieldDeclaration {
                Name = "slot", Type = second, Vis = "private", Volatile = true, ReadOnly = true,
                NullableGeneric = new TypeNode.Nullable(second),
            };
            var constant = new BirFieldDeclaration { Name = "constant", Type = first, Vis = "private", InitOnly = true };
            var shared = new BirFieldDeclaration { Name = "shared", Type = first, Vis = "private", Static = true, Lateinit = true };
            // This definition owns the hidden storage argument after closure layout.
            var witness = SourceParameter("witness", first);
            var input = SourceParameter("value", second);
            var initialized = LocalFieldDefinitions.Select(new BirSetField {
                OwnerType = open, Name = constant.Name, Recv = new BirThis(), Value = SourceLocal(witness),
            }, constant);
            var ctor = new BirConstructor {
                DeclarationId = "storage-selected", Vis = "private", Params = new[] { input, witness },
                Body = new IBirStatement[] { initialized },
            };
            var host = new BirClassDefinition {
                Name = open.Name, Kind = "class", NestedIn = enclosing.Name, Vis = "private",
                CapturedTypeParams = new[] { new BirTypeParameter { Name = "Outer", SpecialConstraints = new[] { "class" } } },
                TypeParams = new[] { new BirTypeParameter { Name = "Own" } },
                Fields = new[] { storage, constant, shared },
                Ctors = new[] {
                    new BirConstructor { DeclarationId = "storage-other", Vis = "private",
                        Params = new[] { SourceParameter("value", second), SourceParameter("witness", first) } },
                    ctor,
                },
            };
            var receiver = SourceParameter("receiver", closed);
            var target = SourceLocal(receiver);
            var read = LocalFieldDefinitions.Select(new BirFieldGet {
                OwnerType = closed, Name = storage.Name, Recv = target,
            }, storage);
            var writeTarget = SourceLocal(receiver);
            var valueArg = new BirLocal { Binding = new BirLocalBinding(), Sty = number };
            var write = LocalFieldDefinitions.Select(new BirSetField {
                OwnerType = closed, Name = storage.Name, Recv = writeTarget, Value = valueArg,
            }, storage);
            var address = new BirByRefOf { Inner = LocalFieldDefinitions.Select(new BirFieldGet {
                OwnerType = closed, Name = storage.Name, Recv = SourceLocal(receiver),
            }, storage) };
            var readConstant = LocalFieldDefinitions.Select(new BirFieldGet {
                OwnerType = closed, Name = constant.Name, Recv = SourceLocal(receiver),
            }, constant);
            var readShared = LocalFieldDefinitions.Select(new BirStaticFieldGet {
                OwnerType = closed, Name = shared.Name,
            }, shared);
            var closedWitness = new BirLocal { Binding = new BirLocalBinding(), Sty = text };
            var closedInput = new BirLocal { Binding = new BirLocalBinding(), Sty = number };
            // The declaration's current full signature controls the factory, not this frozen source signature.
            var allocate = new BirNew { Type = closed, LocalCtorIndex = 1, ConstructorDeclarationId = ctor.DeclarationId,
                MemberSignature = new TypeNode[] { second }, Args = new IBirExpression[] { closedInput, closedWitness } };
            var expressionValue = new BirLocal { Binding = new BirLocalBinding(), Sty = number };
            var expressionWrite = LocalFieldDefinitions.Select(new BirFieldSetExpression {
                OwnerType = closed, Name = storage.Name, Recv = SourceLocal(receiver), Value = expressionValue,
            }, storage);
            var staticValue = new BirLocal { Binding = new BirLocalBinding(), Sty = text };
            var staticWrite = LocalFieldDefinitions.Select(new BirStaticFieldSet {
                OwnerType = closed, Name = shared.Name, Value = staticValue,
            }, shared);
            var lateinit = LocalFieldDefinitions.Select(new BirLateinitGet {
                OwnerType = closed, Static = true, Name = shared.Name, LateinitSourceName = "sharedSource",
            }, shared);
            var caller = new BirFunctionDeclaration { Name = "run", Params = new[] { receiver }, Body = new IBirStatement[] {
                SourceTestStatement(read), write, SourceTestStatement(address), SourceTestStatement(readConstant),
                SourceTestStatement(readShared), SourceTestStatement(allocate),
                SourceTestStatement(expressionWrite), SourceTestStatement(staticWrite), SourceTestStatement(lateinit),
            } };
            var callerType = new BirClassDefinition { Name = "StorageCaller", Kind = "class", NestedIn = enclosing.Name, Methods = new[] { caller } };
            var root = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { enclosing, callerType, host } };
            var transitions = new SourceAccessTestTransitions();
            using var references = BuildSourceTestReferences(BirTargetRuntime.FromFrameworkMoniker($".NETCoreApp,Version=v{floor}.0"));
            var namesake = new BirClassDefinition {
                Name = host.Name, Kind = host.Kind, NestedIn = host.NestedIn, Vis = host.Vis,
                CapturedTypeParams = host.CapturedTypeParams, TypeParams = host.TypeParams,
                Ctors = new[] {
                    new BirConstructor { DeclarationId = "namesake", Vis = "private",
                        Params = new[] { SourceParameter("value", second), SourceParameter("witness", first) } },
                },
            };
            var duplicate = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { namesake } };
            ApplyAll(floor == 8 ? [duplicate, root] : [root], references, transitions, new());
            RequireSourceAccess(ReferenceEquals(ctor.Body.Value.Single(), initialized), "init-only initialization moved out of the constructor");
            if (floor == 9)
            {
                RequireSourceAccess(host.Methods.OrEmpty().Length == 0 && transitions.Types.Count == 4
                    && transitions.Types.All(holder => holder.NestedIn == enclosing.Name && holder.Methods.Value[0].Extern.Value),
                    "capable runtime stopped using the existing constructed UnsafeAccessor encoding");
                continue;
            }

            BirCallStatic Pointer(IBirExpression operation) => operation switch {
                BirByRefLoad load => (BirCallStatic)load.Ptr.Value,
                BirByRefStore store => (BirCallStatic)store.Ptr.Value,
                _ => throw new InvalidOperationException("expected indirection through selected storage"),
            };
            BirFunctionDeclaration Relay(BirCallStatic call) => transitions.Methods.Single(method =>
                ReferenceEquals(method.LocalMethodDefinition, call.LocalMethodDefinition));
            IBirExpression Result(BirFunctionDeclaration method) => ((BirReturn)method.Body.Value.Single()).Value.Value;
            var load = (BirByRefLoad)SourceTestExpression(caller, 0);
            var store = (BirByRefStore)SourceTestExpression(caller, 1);
            var liveAddress = (BirByRefOf)SourceTestExpression(caller, 2);
            var addressCall = Pointer(load);
            var fieldRelay = Relay(addressCall);
            RequireSourceAccess(transitions.Types.Count == 0 && transitions.Methods.Count == 4
                && namesake.Methods.OrEmpty().Length == 0
                && host.Methods.Value.SequenceEqual(transitions.Methods) && transitions.Methods.All(relay =>
                    relay.Vis.Value == "internal" && !relay.Extern.OrDefault() && relay.Static.Value),
                "fallback escaped the exact declaring host or exposed an executable public entry");
            RequireSourceAccess(load.Volatile.Value && store.Volatile.Value && ReferenceEquals(store.Value.Value, valueArg)
                && ReferenceEquals(Relay(Pointer(store)), fieldRelay)
                && ReferenceEquals(Relay(Pointer(liveAddress.Inner.Value)), fieldRelay)
                && ReferenceEquals(addressCall.Args.Value.Single(), target)
                && ReferenceEquals(Pointer(store).Args.Value.Single(), writeTarget)
                && addressCall.Ret.Value == new TypeNode.ByRef(number)
                && SourceTypeKey(fieldRelay.Params.Value.Single().Type.Value) == SourceTypeKey(open)
                && fieldRelay.Ret.Value == new TypeNode.ByRef(second)
                && fieldRelay.NullableErasureOwnershipKnown.Value
                && fieldRelay.NullableGenericRet.Value is TypeNode.ByRef { Of: TypeNode.Nullable { Of: TypeNode.Tv { I: 1 } } },
                "field relay changed the receiver, mutable address, volatility or closed field type");
            var exactField = (BirFieldGet)((BirByRefOf)Result(fieldRelay)).Inner.Value;
            RequireSourceAccess(ReferenceEquals(exactField.LocalFieldDefinition, storage.LocalFieldDefinition)
                && exactField.Recv.Value is BirLocal local && ReferenceEquals(local.Binding.Value, fieldRelay.Params.Value.Single().Binding.Value),
                "field relay addresses different storage or uses a different receiver");
            var getter = (BirCallStatic)SourceTestExpression(caller, 3);
            RequireSourceAccess(getter.Ret.Value == text && Result(Relay(getter)) is BirFieldGet actual
                && ReferenceEquals(actual.LocalFieldDefinition, constant.LocalFieldDefinition),
                "init-only fallback exposed an address or selected the wrong field");
            var staticAddress = Pointer(SourceTestExpression(caller, 4));
            RequireSourceAccess(staticAddress.Args.Value.Length == 0 && SourceTypeKey(staticAddress.Owner.Value) == SourceTypeKey(closed)
                && ((BirByRefOf)Result(Relay(staticAddress))).Inner.Value is BirStaticFieldGet staticRead
                && ReferenceEquals(staticRead.LocalFieldDefinition, shared.LocalFieldDefinition),
                "static storage did not retain its selected FieldDef and constructed owner");
            var storedExpression = (BirByRefStore)SourceTestExpression(caller, 6);
            var storedStatic = (BirByRefStore)SourceTestExpression(caller, 7);
            var lateinitRead = (BirLateinitGet)SourceTestExpression(caller, 8);
            RequireSourceAccess(ReferenceEquals(storedExpression.Value.Value, expressionValue)
                && ReferenceEquals(Relay(Pointer(storedExpression)), fieldRelay) && storedExpression.Volatile.Value
                && ReferenceEquals(storedStatic.Value.Value, staticValue)
                && ReferenceEquals(Relay(Pointer(storedStatic)), Relay(staticAddress))
                && lateinitRead.LateinitSourceName.Value == "sharedSource"
                && ReferenceEquals(Relay(Pointer(lateinitRead.Value.Value)), Relay(staticAddress)),
                "relocated store or lateinit read lost its exact storage, value or initialization check");
            var factory = (BirCallStatic)SourceTestExpression(caller, 5);
            var factoryRelay = Relay(factory);
            var made = (BirNew)Result(factoryRelay);
            RequireSourceAccess(ReferenceEquals(factory.Args.Value[0], closedInput)
                && ReferenceEquals(factory.Args.Value[1], closedWitness)
                && SourceTypeKey(factory.Owner.Value) == SourceTypeKey(closed)
                && factoryRelay.UnsafeSignatureTargetDeclarationId == ctor.DeclarationId
                && factoryRelay.NullableErasureOwnershipKnown.Value
                && made.LocalCtorIndex.Value == 1 && made.ConstructorDeclarationId == ctor.DeclarationId
                && SourceTypeKey(made.Type.Value) == SourceTypeKey(open)
                && made.ArgTypes.Value.SequenceEqual(new TypeNode[] { second, first }),
                "factory lost its original constructor identity, captured frame or complete physical argument list");
        }
    }
}
