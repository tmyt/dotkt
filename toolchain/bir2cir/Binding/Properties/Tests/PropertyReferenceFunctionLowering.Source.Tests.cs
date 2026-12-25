using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class PropertyReferenceFunctionLowering
{
    internal static void SelfTestSource()
    {
        var integer = new TypeNode.Fqn("kotlin.Int");
        var text = new TypeNode.Fqn("kotlin.String");
        var function = new TypeNode.Fn(false, text, new TypeNode[] { integer });
        var propertyInterface = new TypeNode.Fqn("kotlin.reflect.KProperty1", new TypeNode[] { integer, text });
        BirNew Property() => new() { Type = new TypeNode.Fqn("AuthoredProperty"), ArgTypes = Array.Empty<TypeNode>(),
            Args = Array.Empty<IBirExpression>(), PropertyFunction = new BirPropertyFunction { Iface = BirGraphValue.CopyType(propertyInterface) } };
        var property = Property();
        var siblingSlot = new BirFieldDeclaration { Name = "callback", Type = function };
        var siblingIdentity = LocalFieldDefinitions.IdentityOf(siblingSlot);
        var sibling = new BirFileDeclaration { FileClass = "Sibling", Fields = new[] { siblingSlot } };
        var snapshot = CollectFieldSlots(new[] { sibling });
        Require(snapshot[siblingIdentity] is TypeNode.Fn capturedFunction
            && !ReferenceEquals(capturedFunction.Params, function.Params), "field signature snapshot owns nested vectors");
        var initial = new BirVariable { Name = "callback", Type = function, Init = Property() };
        var assigned = new BirSetLocal { Binding = initial.Binding, Value = Property() };
        var input = new BirParameter { Name = "argument", Type = integer };
        BirCallInstance Invoke(OptionalField<BirLocalBinding> receiver, BirParameter actual) => new() {
            Target = BirInstanceTarget.Inherited(propertyInterface, new[] { new BirOverride { DeclarationId = "function-one-invoke" } }), Method = "invoke", Sty = text,
            Recv = new BirCast { Type = propertyInterface, E = new BirLocal { Binding = receiver, Sty = propertyInterface } },
            Args = new IBirExpression[] { new BirLocal { Binding = actual.Binding, Sty = integer } },
        };
        var invokeSource = Invoke(initial.Binding, input);
        var invocation = new BirExpressionStatement { Expr = invokeSource };
        var otherSlot = (BirCallInstance)invokeSource.DeepClone();
        otherSlot.Target = otherSlot.Target.WithOverrides(new[] { new BirOverride { DeclarationId = "other-slot" } });
        var otherInvocation = new BirExpressionStatement { Expr = otherSlot };
        var crossFile = LocalFieldDefinitions.Select(new BirStaticFieldSet {
            OwnerType = new TypeNode.Fqn("Sibling"), Name = "callback", Value = property,
        }, siblingSlot);
        var join = new BirConditional { Type = function, Cond = new BirLocal { Binding = new BirLocalBinding() }, Then = Property(), Else = Property() };
        var returned = new BirReturn { Value = join };
        var array = new BirNewArray { Elem = function, Elems = new IBirExpression[] { Property() } };
        var arrayVariable = new BirVariable { Name = "array", Type = new TypeNode.Array(function), Init = array };
        var cast = new BirCast { Type = function, E = Property() };
        var castVariable = new BirVariable { Name = "cast", Type = function, Init = cast };
        var native = new BirGenericStatic { Type = new TypeNode.Fqn("NativeApi"), Method = "Consume",
            TypeArgs = new TypeNode[] { function }, ResolvedMemberParams = new TypeNode[] { new TypeNode.Tv("method", 0) },
            Args = new IBirExpression[] { Property() } };
        var nativeStatement = new BirExpressionStatement { Expr = native };
        var ownerCall = new BirCallInstance { Target = BirInstanceTarget.Lowered(new TypeNode.Fqn("GenericOwner", new TypeNode[] { function })),
            Method = "Consume", Recv = new BirLocal { Binding = new BirLocalBinding() },
            ShapeTypes = new TypeNode[] { new TypeNode.Tv("type", 0) },
            ArgTypes = new TypeNode[] { new TypeNode.Fqn("kotlin.Any") }, Sig = Array.Empty<TypeNode>(),
            Args = new IBirExpression[] { Property() } };
        var ownerStatement = new BirExpressionStatement { Expr = ownerCall };
        var unrelated = new BirVariable { Name = "callback", Type = propertyInterface };
        var body = new IBirStatement[] { initial, assigned, new BirBlock { Body = new IBirStatement[] { unrelated, invocation } }, otherInvocation, new BirExpressionStatement { Expr = crossFile },
            returned, arrayVariable, castVariable, nativeStatement, ownerStatement };
        var method = new BirFunctionDeclaration { Name = "make", Ret = function, Body = body,
            Params = new[] { input } };
        var occupied = new BirClassDefinition { Name = "dotkt$Owning_File$PropertyFunctionAdapter0" };
        var constructor = new BirConstructor { Params = Array.Empty<BirParameter>(), Body = Array.Empty<IBirStatement>(),
            BaseArgs = new IBirExpression[] { Property() }, DelegationSig = new TypeNode[] { function } };
        var hierarchyArguments = new TypeNode[] { new TypeNode.Tv("type", 0) };
        var owner = new BirClassDefinition { Name = "Owner", Kind = "class", Ctors = new[] { constructor },
            Base = new TypeNode.Fqn("Base", hierarchyArguments),
            TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            CapturedTypeParams = new[] { new BirTypeParameter { Name = "Outer" } },
            Methods = new[] { new BirFunctionDeclaration { Name = "toString", ObjectOverride = true } } };
        var file = new BirFileDeclaration { FileClass = "Owning.File", Methods = new[] { method },
            Types = new IBirTypeDeclaration[] { occupied, owner } };
        var methods = file.Methods.Value;
        var declarations = file.Types.Value;
        var objectSlots = AnySlotRebind.CollectLocalTypes(new[] { file });
        var downcasts = GenericDowncastRealignment.Collect(new[] { file });
        var iterable = SupertypeGraph.CollectSource(new[] { file });
        var slots = new Dictionary<string, BirFunctionDeclaration> {
            ["kotlin.reflect.KProperty0"] = new() { Name = "invoke" },
            [propertyInterface.Name] = new() { Overrides = new[] { new BirOverride { DeclarationId = "function-one-invoke" } } }
        };
        Require(ReferenceEquals(Apply(file, snapshot, localInvokeSlots: slots), file) && ReferenceEquals(file.Methods.Value, methods)
            && ReferenceEquals(method.Body.Value, body) && ReferenceEquals(file.Types.Value[0], declarations[0])
            && ReferenceEquals(file.Types.Value[1], owner), "original declaration, statement vector and source record identities");
        Require(initial.Init.Value is BirNewClosure && assigned.Value.Value is BirNewClosure
            && crossFile.Value.Value is BirNewClosure && join.Then.Value is BirNewClosure && join.Else.Value is BirNewClosure
            && array.Elems.Value[0] is BirNewClosure && cast.E.Value is BirNewClosure
            && native.Args.Value[0] is BirNewClosure && ownerCall.Args.Value[0] is BirNewClosure
            && constructor.BaseArgs.Value[0] is BirNewClosure, "all declared slots consume property values");
        Require(invocation.Expr.Value is BirDelegateInvoke lowered && lowered.Recv.Value is BirLocal local
            && local.Binding == initial.Binding && lowered.Sty.OrDefault() == text,
            "mutable function invocation uses declared function storage and retains result stamp");
        Require(ReferenceEquals(otherInvocation.Expr.Value, otherSlot),
            "identical invoke spelling and storage cannot replace a different selected slot");

        const string mutable = "kotlin.reflect.KMutableProperty1";
        var published = DeclarationIdentityBinding.InheritedProjectionId(propertyInterface.Name, ["function-one-invoke"]);
        using var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location]);
        foreach (var scope in new[] { "Library", "Other" })
        {
            refs.WithFixtureReference(scope, new ReferenceDotKtMetadata()
                .Declare(mutable, kind: "interface", arity: 2, kotlin: true)
                .Declare(propertyInterface.Name, kind: "interface", arity: 2, kotlin: true));
            refs.SetFixtureMembers(scope, propertyInterface.Name, [
                new MemberBinding(propertyInterface.Name, "invoke", 1, null, true, false) { PublishedPhysicalId = published },
            ]);
        }
        refs.AsFixtureCompileStdlib("Library");
        BirVariable From(string scope) => new() { Name = scope, Type = function,
            Init = new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Fqn(mutable, propertyInterface.Args) { KotlinAssembly = scope } } };
        var trusted = From("Library");
        var foreign = From("Other");
        var callback = new BirParameter { Name = "callback", Type = function };
        var consumerArgument = new BirParameter { Name = "argument", Type = integer };
        var narrowed = new BirExpressionStatement { Expr = Invoke(callback.Binding, consumerArgument) };
        var consumer = new BirFileDeclaration { FileClass = "Consumer", Methods = new[] {
            new BirFunctionDeclaration { Name = "convert", Params = new[] { callback, consumerArgument },
                Body = new IBirStatement[] { trusted, foreign, narrowed } },
        } };
        Apply(consumer, snapshot, refs);
        Require(trusted.Init.Value is BirNewClosure && foreign.Init.Value is BirLocal
            && consumer.Types.Value.Single().Methods.Value.Single().Body.Value.Single() is BirReturn { Value.Value: BirCallInstance invokeCall }
            && invokeCall.OwnerType.Value is TypeNode.Fqn { KotlinAssembly: "Library" } protocol
            && protocol.Name == propertyInterface.Name && invokeCall.DeclarationId.Value == published,
            "only the configured mutable property adapts, using the readonly interface's published invoke");
        Require(narrowed.Expr.Value is BirDelegateInvoke, "an inherited property invoke uses the selected protocol on function storage");

        var tuple = typeof(ValueTuple<>);
        var item = tuple.GetField("Item1");
        var write = new BirSetField {
            OwnerType = ReferenceMetadataIndex.ClrDefinitionType(tuple) with { Args = [function] },
            NativeFieldKey = $"@{item.Module.ModuleVersionId:N}:{item.MetadataToken:X8}",
            Recv = new BirLocal { Binding = new BirLocalBinding() }, Value = From("Library").Init,
        };
        var target = new BirFileDeclaration { FileClass = "NativeStore", Methods = new[] {
            new BirFunctionDeclaration { Name = "store", Body = new IBirStatement[] { write } }
        } };
        Apply(target, snapshot, refs);
        Require(write.Value.Value is BirNewClosure && write.NativeFieldKey.HasValue && !write.MemberRef.HasValue,
            "a selected field needs property adaptation before committing its physical owner");

        var selected = new BirFieldDeclaration { Name = "callback", Type = new TypeNode.Fqn("kotlin.Any") };
        var namesake = new BirFieldDeclaration { Name = "callback", Type = function, Static = true };
        var selectedProperty = Property();
        var namesakeOwner = new TypeNode.Fqn("PropertySlotOwner");
        var storeSelected = LocalFieldDefinitions.Select(new BirSetField {
            OwnerType = namesakeOwner, Name = selected.Name, Value = selectedProperty,
            Recv = new BirLocal { Binding = new BirLocalBinding() },
        }, selected);
        var namesakeFile = new BirFileDeclaration { FileClass = "PropertySlotUse",
            Types = new IBirTypeDeclaration[] { new BirClassDefinition { Name = namesakeOwner.Name,
                Fields = new[] { selected, namesake } } },
            Methods = new[] { new BirFunctionDeclaration { Name = "store", Body = new IBirStatement[] { storeSelected } } },
        };
        Apply(namesakeFile, CollectFieldSlots(new[] { namesakeFile }));
        Require(ReferenceEquals(storeSelected.Value.Value, selectedProperty) && namesakeFile.Types.Value.Length == 1,
            "a same-named function field must not adapt the property stored in the selected Any field");
        var synthesized = file.Types.Value.OfType<BirClassDefinition>().Where(t => t.Generated.OrDefault()).ToArray();
        Require(synthesized.Length == 10 && synthesized[0].Name.Value == "dotkt$Owning_File$PropertyFunctionAdapter1"
            && synthesized.Select(t => t.Name.Value).Distinct().Count() == 10, "single adaptation, append order and allocator collision avoidance");
        LocalFieldDefinitions.BindSlots([sibling, file], 0);
        var storageSlots = new HashSet<int>();
        foreach (var adapter in synthesized)
        {
            var storage = adapter.Fields.Value.Single();
            var store = (BirSetField)adapter.Ctors.Value.Single().Body.Value.Single();
            var reads = new List<BirFieldGet>();
            var calls = new List<BirCallInstance>();
            adapter.Visit(node => {
                if (node is BirFieldGet read) reads.Add(read);
                if (node is BirCallInstance call) calls.Add(call);
            });
            Require(calls is [var invoke] && invoke.LocalMethodDefinition == RuntimeMethodDefinitions.IdentityOf(slots[propertyInterface.Name])
                && invoke.Args.Value is [BirLocal argumentRead]
                && argumentRead.Binding == adapter.Methods.Value.Single().Params.Value.Single().Binding
                && store.Value.Value is BirLocal captureRead
                && captureRead.Binding == adapter.Ctors.Value.Single().Params.Value.Single().Binding,
                "each generated call selects the local property invoke declaration");
            Require(storage.LocalFieldDefinitionSlot.HasValue && storageSlots.Add(storage.LocalFieldDefinitionSlot.Value)
                && store.LocalFieldDefinitionSlot == storage.LocalFieldDefinitionSlot
                && reads is [var read] && read.LocalFieldDefinitionSlot == storage.LocalFieldDefinitionSlot,
                "each generated adapter uses its own FieldDef, even with another adapter's same storage name");
        }
        Require(objectSlots.Keys.SequenceEqual(new[] { "Owner" })
            && objectSlots["Owner"].DeclaredSlots.SetEquals(new[] { "ToString" })
            && downcasts.Count == 2 && downcasts["Owner"].Arity == 1 && iterable["Owner"].Arity == 2
            && synthesized.All(type => !downcasts.ContainsKey(type.Name.Value) && !iterable.ContainsKey(type.Name.Value)
                && !objectSlots.ContainsKey(type.Name.Value)), "module inventories keep their pre-adaptation clock and distinct frame arities");
        hierarchyArguments[0] = new TypeNode.Fqn("Changed");
        Require(downcasts["Owner"].Base.Args[0] == new TypeNode.Tv("type", 0), "downcast hierarchy snapshot owns nested type vectors");
        var captured = ((BirNewClosure)crossFile.Value.Value).Captures.Value;
        Require(captured.Length == 1 && captured[0] is BirNew capture && !capture.PropertyFunction.IsPresent && capture.LexicalConstruction
            && !ReferenceEquals(capture, property) && property.PropertyFunction.HasValue,
            "capture is evaluated once, preserves its lexical allocation, and leaves the detached source unchanged");
        var markers = 0;
        file.Visit(node => { if (node is BirNew { PropertyFunction.IsPresent: true }) markers++; });
        Require(markers == 0, "live markers consumed");

        // Different caller variables that occupy distinct adapter slots must not
        // collapse to one CLR frame. A property interface cannot allow a ref
        // struct, while a delegate-only slot keeps that permission.
        var tv0 = new TypeNode.Tv("method", 0);
        var tv1 = new TypeNode.Tv("method", 1);
        var genericTarget = new TypeNode.Fn(false, tv1, Array.Empty<TypeNode>());
        var genericProperty = new BirNew { Type = new TypeNode.Fqn("GenericProperty"),
            PropertyFunction = new BirPropertyFunction { Iface = new TypeNode.Fqn("kotlin.reflect.KProperty0", new TypeNode[] { tv0 }) } };
        var genericReturn = new BirReturn { Value = genericProperty };
        var genericFile = new BirFileDeclaration { FileClass = "Generic", Methods = new[] { new BirFunctionDeclaration {
            Name = "factory", Ret = genericTarget, TypeParams = new[] { new BirTypeParameter { Name = "A" }, new BirTypeParameter { Name = "B" } },
            Body = new IBirStatement[] { genericReturn },
        } } };
        Apply(genericFile, snapshot, localInvokeSlots: slots);
        var genericClosure = (BirNewClosure)genericReturn.Value.Value;
        var genericAdapter = genericFile.Types.Value.Single();
        Require(genericClosure.TypeArgs.Value.SequenceEqual(new TypeNode[] { tv0, tv1 })
            && !genericAdapter.TypeParams.Value[0].SpecialConstraints.IsPresent
            && genericAdapter.TypeParams.Value[1].SpecialConstraints.Value.SequenceEqual(new[] { "allowsRefStruct" }),
            "dense frame order and per-slot ref-struct constraints");
        Require(genericAdapter.Methods.Value[0].Body.Value[0] is BirReturn { Value.HasValue: true } genericResult
            && genericResult.Value.Value is BirCast { Type.HasValue: true } resultCast && resultCast.Type.Value == new TypeNode.Tv("type", 1),
            "generic result adapter retains caller frame separation");
        // A temporary need not repeat its initializer's result type. Its outer
        // slot must not hide an inner call's fully declared function argument.
        var nested = new BirCallStatic { Method = "consume", Ret = text, Sig = new TypeNode[] { function },
            Args = new IBirExpression[] { Property() } };
        var temporary = new BirVariable { Name = "temporary", Init = nested };
        var inferred = new BirFileDeclaration { FileClass = "Inferred", Methods = new[] {
            new BirFunctionDeclaration { Name = "nested", Ret = text, Body = new IBirStatement[] { temporary } },
        } };
        Apply(inferred, snapshot, localInvokeSlots: slots);
        Require(!temporary.Type.IsPresent && nested.Args.Value[0] is BirNewClosure,
            "untyped enclosing storage stays transparent to a declared inner argument slot");

        var callerVariable = new TypeNode.Tv("type", 0);
        var wrapped = new TypeNode.Fqn("Wrap", [callerVariable]);
        TypeNode.Fqn BoxOf(TypeNode argument) => new("Box", [new TypeNode.Projection("out", argument)]);
        var required = new TypeNode.Fn(false, BoxOf(wrapped), []);
        var propertyValue = new BirNew { Type = new TypeNode.Fqn("BoxProperty"),
            PropertyFunction = new BirPropertyFunction { Iface = new TypeNode.Fqn("kotlin.reflect.KProperty0", [required.Ret]) } };
        var construction = new BirNew { Type = new TypeNode.Fqn("Sink", [wrapped]),
            MemberSignature = new TypeNode[] { required with { Ret = BoxOf(callerVariable) } },
            ArgTypes = new TypeNode[] { required }, Args = new IBirExpression[] { propertyValue } };
        var factory = new BirFunctionDeclaration { Name = "construct", Ret = text,
            Body = new IBirStatement[] { new BirExpressionStatement { Expr = construction } } };
        var constructorFile = new BirFileDeclaration { FileClass = "Constructed", Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Name = "Caller", Kind = "class", Methods = new[] { factory },
                TypeParams = new[] { new BirTypeParameter { Name = "X" } } },
        } };
        Apply(constructorFile, snapshot, localInvokeSlots: slots);
        Require(construction.Args.Value[0] is BirNewClosure argument && TypeNodeDataEquality.Equal(argument.FuncType.Value, required),
            "property reference adapted to an already closed constructor slot");
        Console.WriteLine("[typed property function slots] self-test OK (module fields, declared slots, generic adapters, ordered ownership, invocation and transparent containers)");

        static void Require(bool condition, string site)
        {
            if (!condition) throw new InvalidOperationException("Property function source self-test failed: " + site);
        }
    }
}
