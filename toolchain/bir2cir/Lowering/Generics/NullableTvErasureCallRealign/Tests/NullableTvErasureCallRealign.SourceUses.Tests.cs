using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class NullableTvErasureCallRealign
{
    // An erased function value enters every kind of declared slot in the carrier of the lowered bodies.
    // A suspend function has its own representation and keeps its type.
    static void FunctionSlotsStateTheirCarrier()
    {
        var integer = new TypeNode.Fqn("kotlin.Int");
        var erased = new TypeNode.Fqn("object");
        TypeNode carrier = new TypeNode.Nullable(new TypeNode.Fn(false, erased, [erased]));
        foreach (var (declared, expected) in new (TypeNode, TypeNode)[] {
            (new TypeNode.Nullable(new TypeNode.Fn(false, integer, [integer])), carrier),
            (new TypeNode.Nullable(new TypeNode.Fn(true, integer, [integer])), null) })
        {
            var target = expected ?? declared;
            var sourceValue = new BirParameter { Name = "value", Type = erased };
            var holderValue = new BirParameter { Name = "holder", Type = new TypeNode.Fqn("Holder") };
            BirLocal Value() => new() { Binding = sourceValue.Binding, Sty = erased };
            var accept = new BirFunctionDeclaration { Name = "accept", DeclarationId = "accept-id", Static = true,
                Ret = new TypeNode.Fqn("void"), Params = new[] { new BirParameter { Name = "callback", Type = declared } } };
            var holder = new BirClassDefinition { Name = "Holder", Kind = "class",
                Fields = new[] { new BirFieldDeclaration { Name = "callback", Type = declared } },
                Ctors = new[] { new BirConstructor { DeclarationId = "holder-ctor",
                    Params = new[] { new BirParameter { Name = "callback", Type = declared } } } } };
            var call = new BirCallStatic { Method = "accept", Args = new IBirExpression[] { Value() },
                Target = BirStaticTarget.Kotlin("accept-id", ownerType: new TypeNode.Fqn("Facade")) };
            var construction = new BirNew { Type = new TypeNode.Fqn("Holder"), ConstructorDeclarationId = "holder-ctor", Args = new IBirExpression[] { Value() } };
            var store = new BirSetField { OwnerType = new TypeNode.Fqn("Holder"), Name = "callback",
                Recv = new BirLocal { Binding = holderValue.Binding }, Value = Value() };
            LocalFieldDefinitions.Select(store, holder.Fields.Value[0]);
            var caller = new BirFunctionDeclaration { Name = "use", DeclarationId = "use-id", Static = true, Ret = new TypeNode.Fqn("void"),
                Params = new[] { sourceValue, holderValue },
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = call }, new BirExpressionStatement { Expr = construction }, store } };
            var file = new BirFileDeclaration { FileClass = "Facade", Methods = new[] { accept, caller },
                Types = new IBirTypeDeclaration[] { holder } };
            var index = CollectDeclaredMemberRets([file]);
            ApplySourceUses(file, index, type => type == integer, null);
            foreach (var (slot, value) in new[] { ("parameter", call.Args.Value[0]), ("constructor", construction.Args.Value[0]),
                ("field", store.Value.Value) })
                if (value is not BirCast { Type.Value: var actual } || actual != target)
                    throw new InvalidOperationException("Typed nullable source-use flow: a function-typed " + slot + " lost its carrier");
        }
    }

    internal static void SelfTestSourceUses()
    {
        FunctionSlotsStateTheirCarrier();
        var integer = new TypeNode.Fqn("kotlin.Int");
        var text = new TypeNode.Fqn("kotlin.String");
        var erased = new TypeNode.Fqn("object");
        var nullable = new TypeNode.Nullable(integer);
        var methodVariable = new TypeNode.Tv("method", 0);
        var ownerVariable = new TypeNode.Tv("type", 0);
        static BirParameter Parameter(string name, TypeNode type) => new() { Name = name, Type = type };
        static BirFunctionDeclaration Method(string name, string id, TypeNode result, params BirParameter[] parameters)
            => new() { Name = name, DeclarationId = id, Ret = result, Params = parameters, Static = true };
        static BirVariable Local(string name, TypeNode type, IBirExpression value)
            => new() { Name = name, Type = type, Init = OptionalField<IBirExpression>.Of(value) };
        static void Require(bool condition, string reason)
        { if (!condition) throw new InvalidOperationException("Typed nullable source-use flow: " + reason); }
        var settleDeclaration = Method("settle", "settle-id", methodVariable,
            Parameter("value", methodVariable), Parameter("values", new TypeNode.Array(methodVariable)));
        settleDeclaration.TypeParams = new[] { new BirTypeParameter { Name = "T" } };
        var holderType = new TypeNode.Fqn("Holder", new TypeNode[] { new TypeNode.Nullable(methodVariable) });
        var accept = Method("accept", "accept-id", new TypeNode.Fqn("void"), Parameter("holder", holderType));
        accept.TypeParams = settleDeclaration.TypeParams;
        var box = new BirClassDefinition { Name = "Box", Kind = "class", TypeParams = settleDeclaration.TypeParams,
            Fields = new[] { new BirFieldDeclaration { Name = "value", Type = new TypeNode.Nullable(ownerVariable) } },
            Methods = new[] { Method("array", "array-id", new TypeNode.Array(new TypeNode.Nullable(ownerVariable))) } };
        box.Methods.Value[0].Static = false;
        var holder = new BirClassDefinition { Name = "Holder", Kind = "class", TypeParams = settleDeclaration.TypeParams,
            Ctors = new[] { new BirConstructor { DeclarationId = "holder-ctor", Params = new[] { Parameter("value", ownerVariable) } } } };
        var sourceArray = new TypeNode.Array(nullable);
        var value = Parameter("value", nullable);
        var values = Parameter("values", new TypeNode.Array(erased));
        var textBox = Parameter("box", new TypeNode.Fqn("Box", [text]));
        var intBox = Parameter("intBox", new TypeNode.Fqn("Box", [integer]));
        var arraySource = Parameter("nullableValues", sourceArray);
        var settle = new BirCallStatic { Method = "settle", Target = BirStaticTarget.Kotlin("settle-id", ownerType: new TypeNode.Fqn("Facade")),
            TypeArgs = new TypeNode[] { nullable }, Ret = nullable, Sty = nullable,
            Sig = new TypeNode[] { methodVariable, new TypeNode.Array(methodVariable) },
            Args = new IBirExpression[] { new BirLocal { Binding = value.Binding, Sty = nullable },
                new BirLocal { Binding = values.Binding, Sty = values.Type } } };
        var construction = new BirNew { Type = new TypeNode.Fqn("Holder", new TypeNode[] { nullable }),
            ConstructorDeclarationId = "holder-ctor",
            ArgTypes = new TypeNode[] { nullable }, Args = new IBirExpression[] { new BirLocal { Binding = value.Binding, Sty = nullable } } };
        var acceptCall = new BirCallStatic {
            Target = BirStaticTarget.Kotlin("accept-id", ownerType: new TypeNode.Fqn("Facade")),
            Method = "accept",
            TypeArgs = new TypeNode[] { integer }, Args = new IBirExpression[] { construction } };
        var arrayCall = new BirCallInstance { Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("Box", new TypeNode[] { text }), "array-id"),
            Method = "array", Args = Array.Empty<IBirExpression>(),
            Recv = new BirLocal { Binding = textBox.Binding, Sty = textBox.Type },
            Ret = new TypeNode.Array(new TypeNode.Nullable(text)), Sty = new TypeNode.Array(new TypeNode.Nullable(text)) };
        var arrayVariable = Local("array", arrayCall.Sty.Value, arrayCall);
        var field = new BirFieldGet { OwnerType = new TypeNode.Fqn("Box", new TypeNode[] { integer }), Name = "value",
            Type = nullable, Sty = nullable, Recv = new BirLocal { Binding = intBox.Binding } };
        var store = new BirSetField { OwnerType = field.OwnerType, Name = "value", Recv = new BirLocal { Binding = intBox.Binding },
            Value = new BirLocal { Binding = value.Binding, Sty = nullable } };
        LocalFieldDefinitions.Select(field, box.Fields.Value[0]);
        LocalFieldDefinitions.Select(store, box.Fields.Value[0]);
        var readElement = new BirArrayGet { Array = new BirLocal { Binding = arraySource.Binding, Sty = sourceArray },
            Index = new BirConstant { Type = integer, Value = new BirLiteral.IntegerLiteral(0) }, Elem = nullable };
        var loop = new BirForArray { Var = "element", Elem = nullable, Array = new BirLocal { Binding = arraySource.Binding, Sty = sourceArray } };
        var loopRead = new BirLocal { Binding = loop.Binding, Sty = nullable };
        var loopReturn = new BirReturn { Value = loopRead };
        loop.Body = new IBirStatement[] { loopReturn };
        var caller = Method("use", "use-id", nullable, value, values, textBox, intBox, arraySource);
        caller.Body = new IBirStatement[] { Local("settled", erased, settle),
            Local("accepted", new TypeNode.Fqn("void"), acceptCall), arrayVariable, Local("read", erased, field), store,
            Local("elementRead", erased, readElement), loop };
        var file = new BirFileDeclaration { FileClass = "Facade", Methods = new[] { settleDeclaration, accept, caller },
            Types = new IBirTypeDeclaration[] { box, holder } };
        var index = CollectDeclaredMemberRets(new[] { file });
        Require(ReferenceEquals(ApplySourceUses(file, index, type => type.Name == "kotlin.Int", null), file), "root identity");
        Require(ReferenceEquals(file.Methods.Value[2], caller) && ReferenceEquals(file.Types.Value[0], box)
            && caller.DeclarationId.Value == "use-id" && caller.Params.Value[0].Type.Value == nullable,
            "body flow replaced declaration/parameter authority");
        Require(settle.TypeArgs.Value[0] == erased && settle.Ret.Value == erased && settle.Sty.Value == erased
            && settle.Args.Value[0] is BirCast { Type.Value: var firstTarget } && firstTarget == erased
            && settle.Sig.Value[0] == methodVariable, "two-phase instantiation or open descriptor");
        Require(((TypeNode.Fqn)construction.Type.Value).Args[0] == erased
            && construction.Args.Value[0] is BirCast { Type.Value: var ctorTarget } && ctorTarget == erased,
            "construction was not retyped before constructor argument flow");
        Require(arrayVariable.Init.Value is BirCast { E.Value: BirCallInstance inner, Type.Value: var semantic }
            && ReferenceEquals(inner, arrayCall) && inner.Ret.Value == new TypeNode.Array(erased)
            && semantic == new TypeNode.Array(new TypeNode.Nullable(text)), "reference-array result projection");
        Require(field.Type.Value == erased && field.Sty.Value == erased
            && store.Value.Value is BirCast { Type.Value: var fieldTarget } && fieldTarget == erased,
            "field read/write did not share the indexed declaration");
        Require(readElement.Elem.Value == erased && loop.Elem.Value == erased
            && loopRead.Sty.Value == erased && loopReturn.Value.Value is BirCast { Type.Value: var returnTarget }
            && returnTarget == nullable, "array element, loop binder or return target");
        var once = file.DeepClone();
        ApplySourceUses(file, index, type => type.Name == "kotlin.Int", null);
        Require(file.StructurallyEquals(once), "source-use flow is not idempotent");
        SourceUseFixedConsumersSelfTest();
        SourceUseDelegateConstructionSelfTest();
        SourceUseSuspendBodySelfTest();
        SourceUseVisibilitySelfTest();
        SourceUseReferencedOwnerSelfTest();
        SourceUseSelectedPropertySelfTest();
        SourceUseSelectedOwnerApplicationSelfTest();
        SourceUseSelectedMemberReferenceSelfTest();
        SourceUseSelectedLocalMethodSelfTest();
        SourceUseAuthoredRuntimeSlotSelfTest();
        SourceUseMaterializedSelfTest();
        Console.WriteLine("[typed nullable source uses] self-test OK (two-phase arguments, current frames, constructors, result projections, slots, loop flow and visibility clock)");
    }

    static void SourceUseSelectedLocalMethodSelfTest()
    {
        var scalar = new TypeNode.Fqn("kotlin.Int");
        var text = new TypeNode.Fqn("kotlin.String");
        var nullableSlot = new TypeNode.Nullable(new TypeNode.Tv("type", 0));
        var owner = new TypeNode.Fqn("LocalSelection", [scalar]);
        BirFunctionDeclaration Method(string name, TypeNode slot) => new() {
            Name = name, Ret = slot, Params = new[] { new BirParameter { Name = "value", Type = slot } },
        };
        void Check(bool selectedBeforeSnapshot)
        {
            var target = Method("choose", nullableSlot);
            var sibling = Method("choose", text);
            var unrelated = Method("unrelated", scalar);
            var type = new BirClassDefinition { Name = owner.Name, Kind = "class",
                TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = new[] { sibling, target, unrelated } };
            if (selectedBeforeSnapshot) RuntimeMethodDefinitions.IdentityOf(target);
            var index = CollectDeclaredMemberRets([new BirFileDeclaration { Types = new IBirTypeDeclaration[] { type } }]);
            var call = new BirCallInstance { Method = "choose", Target = BirInstanceTarget.Lowered(owner),
                LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(target) };
            var actual = SelectUseDeclaration(ReadUseSelection(call), owner, 1, 0, false, index);
            call.Method = "unrelated";
            var differentLabel = SelectUseDeclaration(ReadUseSelection(call), owner, 1, 0, false, index);
            call.LocalMethodDefinition = new MethodDefinitionIdentity();
            var absent = SelectUseDeclaration(ReadUseSelection(call), owner, 1, 0, false, index);
            call.LocalMethodDefinition = null;
            var unselected = SelectUseDeclaration(ReadUseSelection(call), owner, 1, 0, false, index);
            if (actual.Declaration?.Ret != nullableSlot || differentLabel.Declaration?.Ret != nullableSlot
                || actual.OwnerArguments is not [var arg] || arg != scalar || absent.Declaration != null || unselected.Declaration != null)
                throw new InvalidOperationException(
                    $"Local nullable slot selection lost its exact MethodDef (before snapshot: {selectedBeforeSnapshot}; "
                    + $"selected: {actual.Declaration?.Ret}; retitled: {differentLabel.Declaration?.Ret}; absent: {absent.Declaration?.Ret})");
        }
        Check(selectedBeforeSnapshot: true);
        Check(selectedBeforeSnapshot: false);
    }

    static void SourceUseAuthoredRuntimeSlotSelfTest()
    {
        const string owner = "ProbeRuntimeFacade", name = "authored";
        var integer = new TypeNode.Fqn("kotlin.Int");
        var nullable = new TypeNode.Nullable(integer);
        var erased = new TypeNode.Fqn("object");
        var text = new TypeNode.Fqn("kotlin.String");
        foreach (var physical in new[] { false, true })
        {
            var argument = new BirLocal { Binding = new BirLocalBinding(), Sty = erased };
            var call = LocalRuntimeStaticCalls.KotlinCall(owner, name, new TypeNode.Fn(false, erased, [nullable]),
                erased, [erased], argument);
            call.Ret = text;
            call.Sty = text;
            var slot = call.RuntimeStaticSlot;
            var namesake = new BirFunctionDeclaration { Name = name, Static = true, Ret = nullable,
                Params = new[] { new BirParameter { Name = "incorrect", Type = integer } } };
            var use = new BirFunctionDeclaration { Name = "use", Ret = erased,
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = call } } };
            var file = new BirFileDeclaration { FileClass = owner, Methods = new[] { namesake, use } };
            var index = CollectDeclaredMemberRets([file]);
            if (physical) ProjectDeclarationApplications(index);
            ApplySourceUses(file, index, type => type == integer, null);
            var aligned = physical ? ReferenceEquals(call.Args.Value[0], argument)
                : call.Args.Value[0] is BirCast { Type.Value: var target, E.Value: var value }
                    && target == nullable && ReferenceEquals(value, argument);
            if (!aligned || !ReferenceEquals(call.RuntimeStaticSlot, slot) || call.Ret.Value != text || call.Sty.Value != text)
                throw new InvalidOperationException("Runtime slot flow replaced its authored ABI view or use-site result");
        }
    }

    static void SourceUseSelectedMemberReferenceSelfTest()
    {
        var integer = new TypeNode.Fqn("kotlin.Int");
        var nullable = new TypeNode.Nullable(integer);
        var erased = new TypeNode.Fqn("object");
        var text = new TypeNode.Fqn("kotlin.String");
        var methodSlot = new TypeNode.Tv("method", 0);
        var ownerSlot = new TypeNode.Tv("type", 0);
        var helper = new TypeNode.Fqn("External.Helper") { Assembly = "RuntimeOnly" };
        var owner = new TypeNode.Fqn("External.Receiver", [text]) { Assembly = "RuntimeOnly" };
        var flowed = owner with { Args = [erased] };
        BirMemberReference Reference(TypeNode.Fqn declaringType, TypeNode slot, int arity) => new() {
            Kind = "method", Assembly = declaringType.Assembly, DeclaringType = declaringType,
            Name = "use", ParameterTypes = new[] { slot }, ReturnType = erased, GenericArity = arity,
        };
        var supplied = new BirParameter { Name = "value", Type = erased };
        var physicalReceiver = new BirParameter { Name = "receiver", Type = flowed };
        var source = new BirCallStatic {
            Target = BirStaticTarget.Lowered(helper).Bound(Reference(helper, erased, 1)),
            Method = "use", TypeArgs = new TypeNode[] { integer },
             Sig = new TypeNode[] { erased },
            CalleeParams = new TypeNode[] { new TypeNode.Nullable(methodSlot) },
            Args = new IBirExpression[] { new BirLocal { Binding = supplied.Binding, Sty = erased } }, Ret = nullable, Sty = nullable };
        var physical = new BirCallInstance { Target = BirInstanceTarget.Lowered(owner), Method = "use", MemberRef = Reference(owner, ownerSlot, 0),
            Recv = new BirLocal { Binding = physicalReceiver.Binding, Sty = flowed }, Sig = new TypeNode[] { erased },
            Args = new IBirExpression[] { new BirLocal { Binding = supplied.Binding, Sty = erased } }, Ret = text, Sty = text };
        var selectedHelper = source.MemberRef.Value.DeepClone();
        var selectedReceiver = physical.MemberRef.Value.DeepClone();
        var use = new BirFunctionDeclaration { Name = "use", Ret = new TypeNode.Fqn("void"),
            Params = new[] { physicalReceiver, supplied },
            Body = new IBirStatement[] { new BirExpressionStatement { Expr = source }, new BirExpressionStatement { Expr = physical } } };
        var file = new BirFileDeclaration { FileClass = "Consumer", Methods = new[] { use } };
        var references = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location]);
        ApplySourceUses(file, CollectDeclaredMemberRets([file]), t => t == integer, references);
        if (!source.MemberRef.Value.StructurallyEquals(selectedHelper) || source.TypeArgs.Value[0] != integer
            || source.Args.Value[0] is not BirCast { Type.Value: var sourceTarget } || sourceTarget != nullable
            || source.Ret.Value != nullable || source.Sty.Value != nullable)
            throw new InvalidOperationException("Selected CLR helper lost its authored Kotlin argument slot or exact target");
        if (!physical.MemberRef.Value.StructurallyEquals(selectedReceiver) || physical.OwnerType.Value != owner
            || physical.Args.Value[0] is not BirCast { Type.Value: var physicalTarget } || physicalTarget != text
            || physical.Ret.Value != text || physical.Sty.Value != text)
            throw new InvalidOperationException("Selected CLR instance call changed its application or lost its exact argument slot");
    }

    static void SourceUseSelectedOwnerApplicationSelfTest()
    {
        var variable = new TypeNode.Tv("type", 0);
        var dog = new TypeNode.Fqn("Dog");
        var animal = new TypeNode.Fqn("Animal");
        var erased = new TypeNode.Fqn("object");
        var none = new TypeNode.Fqn("void");
        TypeNode.Fqn Sink(TypeNode type) => new("Sink", [type]);
        var method = new BirFunctionDeclaration { Name = "accept", DeclarationId = "sink-accept",
            Params = new[] { new BirParameter { Name = "value", Type = variable } }, Ret = none };
        var definition = new BirClassDefinition { Name = "Sink", Kind = "interface",
            Methods = new[] { method }, TypeParams = new[] { new BirTypeParameter { Name = "T", Variance = "in" } } };
        foreach (var flowed in new[] { animal, erased })
        {
            var receiver = Sink(flowed);
            var sink = new BirParameter { Name = "sink", Type = receiver };
            var value = new BirParameter { Name = "value", Type = erased };
            var call = new BirCallInstance { Target = BirInstanceTarget.Kotlin(Sink(dog), "sink-accept"), Method = "accept",
                Recv = new BirLocal { Binding = sink.Binding, Sty = receiver },
                Args = new IBirExpression[] { new BirLocal { Binding = value.Binding, Sty = erased } }, Ret = none };
            var use = new BirFunctionDeclaration { Name = "use", Ret = none,
                Params = new[] { sink, value },
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = call } } };
            var file = new BirFileDeclaration { FileClass = "Consumer", Methods = new[] { use },
                Types = new IBirTypeDeclaration[] { definition } };
            ApplySourceUses(file, CollectDeclaredMemberRets([file]), _ => false, null);
            var matches = flowed == erased
                ? call.OwnerType.Value == receiver && call.Args.Value[0] is BirLocal
                : call.OwnerType.Value == Sink(dog) && call.Args.Value[0] is BirCast { Type.Value: var target } && target == dog;
            if (!matches) throw new InvalidOperationException("Selected call used different owner arguments for conversion and dispatch");
        }
    }

    static void SourceUseSelectedPropertySelfTest()
    {
        var integer = new TypeNode.Fqn("kotlin.Int");
        var variable = new TypeNode.Tv("type", 0);
        var nullable = new TypeNode.Nullable(integer);
        var erased = new TypeNode.Fqn("object");
        var owner = new TypeNode.Fqn("Holder", new TypeNode[] { integer });
        BirFunctionDeclaration Accessor(string id, TypeNode result) => new() {
            Name = "get_value", PropertyName = "value", PropertyAccessor = "get", DeclarationId = id,
            Params = Array.Empty<BirParameter>(), Ret = result,
        };
        var getter = Accessor("selected-getter", new TypeNode.Nullable(variable));
        var namesake = Accessor("other-getter", variable);
        foreach (var methods in new[] { new[] { getter }, new[] { namesake, getter }, new[] { getter, namesake }, new[] { namesake } })
        {
            var input = new BirParameter { Name = "holder", Type = owner };
            var call = new BirCallInstance { Target = BirInstanceTarget.Kotlin(owner, "selected-getter"), Method = "get_value", PropertyName = "value",
                PropertyAccessor = "get", Recv = new BirLocal { Binding = input.Binding, Sty = owner },
                Args = Array.Empty<IBirExpression>(), Ret = nullable, Sty = nullable };
            var holder = new BirClassDefinition { Name = owner.Name, Kind = "class", Methods = methods,
                TypeParams = new[] { new BirTypeParameter { Name = "T" } } };
            var use = new BirFunctionDeclaration { Name = "use", Ret = new TypeNode.Fqn("void"),
                Params = new[] { input },
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = call } } };
            var file = new BirFileDeclaration { FileClass = "Consumer", Methods = new[] { use },
                Types = new IBirTypeDeclaration[] { holder } };
            var index = CollectDeclaredMemberRets(new[] { file });
            ApplySourceUses(file, index, t => t.Name == integer.Name, null);
            TypeNode expected = methods.Contains(getter) ? erased : nullable;
            if (call.Ret.Value != expected || call.Sty.Value != expected || call.DeclarationId.Value != "selected-getter")
                throw new InvalidOperationException("Nullable property flow did not use the selected getter independently of namesakes");
        }
    }

    static void SourceUseReferencedOwnerSelfTest()
    {
        var integer = new TypeNode.Fqn("kotlin.Int");
        var erased = new TypeNode.Fqn("object");
        var variable = new TypeNode.Tv("method", 0);
        var source = new TypeNode.Fqn("Holder", new TypeNode[] { new TypeNode.Nullable(variable) });
        var expected = new TypeNode.Fqn("Holder", new TypeNode[] { new TypeNode.Nullable(integer) });
        var physical = new TypeNode.Fqn("Holder", new TypeNode[] { erased });
        var metadata = new ReferenceDotKtMetadata();
        metadata.Member("Producer", new("Producer", "read", 0, null, false, true, MethodArity: 1,
            ParamTypeNodes: Array.Empty<TypeNode>(), ReturnTypeNode: physical, NullableGenericRet: source,
            DeclarationId: "referenced-read"));
        var references = ReferenceMetadataIndex.DefaultDemandTestIndex(metadata);
        var call = new BirCallStatic { Method = "read", Target = BirStaticTarget.Kotlin("referenced-read"),
            TypeArgs = new TypeNode[] { integer }, Args = Array.Empty<IBirExpression>(), Ret = expected, Sty = expected };
        var statement = new BirExpressionStatement { Expr = call };
        var method = new BirFunctionDeclaration { Name = "use", Params = Array.Empty<BirParameter>(),
            Ret = new TypeNode.Fqn("void"), Body = new IBirStatement[] { statement } };
        var file = new BirFileDeclaration { FileClass = "Consumer", Methods = new[] { method } };
        var index = CollectDeclaredMemberRets(new[] { file }, references);
        var view = index.BindSourceVisibility();
        ApplySourceUses(file, view, type => type.Name == "kotlin.Int", references);
        if (call.Ret.Value != expected)
            throw new InvalidOperationException("An unattributed referenced call acquired a declaration before its owner existed");
        // The capability transition is MCS's explicit owner attribution, not a
        // fresh declaration snapshot or a search by the method's physical name.
        call.Target = call.Target.WithOwner(new TypeNode.Fqn("Producer") { KotlinAssembly = "default-demand" });
        var order = view.SourceApplicationOrder;
        var result = ApplyAfterReferencedOwnerBinding(file, view, type => type.Name == "kotlin.Int", references);
        if (!ReferenceEquals(result, file) || !ReferenceEquals(file.Methods.Value[0], method)
            || !ReferenceEquals(method.Body.Value[0], statement) || !ReferenceEquals(statement.Expr.Value, call)
            || call.Ret.Value != physical || call.Sty.Value != physical || call.TypeArgs.Value[0] != integer
            || !ReferenceEquals(order, view.SourceApplicationOrder) || !ReferenceEquals(view.MethodSlots, index.MethodSlots))
            throw new InvalidOperationException("Referenced-owner flow lost its declaration view, selected frame or owning occurrences");
        var once = file.DeepClone();
        ApplyAfterReferencedOwnerBinding(file, view, type => type.Name == "kotlin.Int", references);
        if (!file.StructurallyEquals(once))
            throw new InvalidOperationException("Referenced-owner flow repeated a completed boundary conversion");
    }

    static void SourceUseFixedConsumersSelfTest()
    {
        var integer = new TypeNode.Fqn("kotlin.Int");
        var nullable = new TypeNode.Nullable(integer);
        var erased = new TypeNode.Fqn("object");
        var text = new TypeNode.Fqn("kotlin.String");
        var semanticFunction = new TypeNode.Fn(false, nullable, new TypeNode[] { nullable });
        var physicalFunction = new TypeNode.Fn(false, erased, new TypeNode[] { erased });
        var value = new BirParameter { Name = "value", Type = nullable };
        var erasedValue = new BirParameter { Name = "erased", Type = erased };
        var function = new BirParameter { Name = "function", Type = physicalFunction };
        var invoke = new BirDelegateInvoke { Recv = new BirLocal { Binding = function.Binding, Sty = semanticFunction },
            FuncType = semanticFunction, Args = new IBirExpression[] { new BirLocal { Binding = value.Binding, Sty = nullable } } };
        var native = new BirNativeInstance { Type = integer, Method = "read", Recv = new BirLocal { Binding = value.Binding, Sty = nullable },
            Args = new IBirExpression[] { new BirLocal { Binding = erasedValue.Binding, Sty = erased } }, ArgTypes = new TypeNode[] { text }, Ret = text };
        var join = new BirConditional { Type = nullable,
            Cond = new BirConstant { Type = new TypeNode.Fqn("kotlin.Boolean"), Value = new BirLiteral.BooleanLiteral(true) },
            Then = new BirLocal { Binding = erasedValue.Binding, Sty = erased }, Else = new BirLocal { Binding = value.Binding, Sty = nullable } };
        var hasValue = new BirNullableHasValue { Elem = integer, E = new BirLocal { Binding = erasedValue.Binding, Sty = erased } };
        var sharedReturn = new BirReturn { Value = new BirLocal { Binding = erasedValue.Binding, Sty = erased } };
        var caller = new BirFunctionDeclaration { Name = "use", Ret = nullable,
            Params = new[] { value, erasedValue, function },
            Body = new IBirStatement[] { new BirVariable { Name = "invoke", Type = erased, Init = invoke },
                new BirVariable { Name = "native", Type = text, Init = native }, new BirVariable { Name = "join", Type = nullable, Init = join },
                new BirVariable { Name = "present", Type = new TypeNode.Fqn("kotlin.Boolean"), Init = hasValue }, sharedReturn } };
        var ctorValue = new BirParameter { Name = "value", Type = nullable };
        var constructor = new BirConstructor { Params = new[] { ctorValue },
            BaseArgs = new IBirExpression[] { new BirLocal { Binding = ctorValue.Binding, Sty = nullable } },
            DelegationDeclarationId = "erased-base", Body = Array.Empty<IBirStatement>() };
        var baseType = new BirClassDefinition { Kind = "class", Name = "Base", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Ctors = new[] {
                new BirConstructor { DeclarationId = "plain-base", Params = new[] { new BirParameter { Name = "value", Type = text } } },
                new BirConstructor { DeclarationId = "erased-base", Params = new[] { new BirParameter {
                    Name = "value", Type = new TypeNode.Nullable(new TypeNode.Tv("type", 0)) } } },
            } };
        var baseApplication = new TypeNode.Fqn("Base", new TypeNode[] { integer });
        var construction = new BirNew { Type = baseApplication, ConstructorDeclarationId = "erased-base", ArgTypes = new TypeNode[] { nullable },
            Args = new IBirExpression[] { new BirLocal { Binding = value.Binding, Sty = nullable } } };
        caller.Body = caller.Body.Value.Append(new BirExpressionStatement { Expr = construction }).ToArray();
        var derived = new BirClassDefinition { Kind = "class", Name = "Derived", Base = baseApplication,
            Ctors = new[] { constructor } };
        var file = new BirFileDeclaration { Methods = new[] { caller }, Types = new IBirTypeDeclaration[] { baseType, derived } };
        var index = CollectDeclaredMemberRets(new[] { file });
        ApplySourceUses(file, index, type => type.Name == "kotlin.Int", null);
        if (invoke.FuncType.Value != physicalFunction || invoke.Args.Value[0] is not BirCast { Type.Value: var argument } || argument != erased
            || native.Recv.Value is not BirNullableValue || native.Args.Value[0] is not BirCast { Type.Value: var nativeArgument }
            || nativeArgument != text || join.Then.Value is not BirCast { Type.Value: var joined } || joined != nullable
            || hasValue.E.Value is not BirCast { Type.Value: var tested } || tested != nullable
            || sharedReturn.Value.Value is not BirCast { Type.Value: var returned } || returned != nullable)
            throw new InvalidOperationException("Typed source-use flow lost a native/delegate/join/nullable/return fixed slot");
        if (construction.Args.Value[0] is not BirCast { Type.Value: var allocated } || allocated != erased
            || constructor.BaseArgs.Value[0] is not BirCast { Type.Value: var delegated } || delegated != erased)
            throw new InvalidOperationException("Nullable construction and delegation must use the selected row among equal-arity constructors");
        var once = file.DeepClone();
        ApplySourceUses(file, index, type => type.Name == "kotlin.Int", null);
        if (!file.StructurallyEquals(once)) throw new InvalidOperationException("Typed fixed consumer flow is not idempotent");
    }

    static void SourceUseDelegateConstructionSelfTest()
    {
        var integer = new TypeNode.Fqn("kotlin.Int");
        var nullable = new TypeNode.Nullable(integer);
        var erased = new TypeNode.Fqn("object");
        var text = new TypeNode.Fqn("kotlin.String");
        // A lambda of type (Int?) -> String for a parameter of type (T) -> String. Both already state their
        // carrier here, and they differ in the nullability of the parameter only.
        var natural = (TypeNode.Fn)FunctionValueRepresentation.RepresentType(
            new TypeNode.Fn(false, text, new TypeNode[] { nullable }), _ => false);
        var expected = new TypeNode.Fn(false, erased, new TypeNode[] { erased });
        if (natural != new TypeNode.Fn(false, erased, new TypeNode[] { new TypeNode.Nullable(erased) }))
            throw new InvalidOperationException("The carrier of a function type with a nullable parameter changed");
        var declaration = new BirFunctionDeclaration { Name = "accept", DeclarationId = "accept-id", Static = true,
            Ret = new TypeNode.Fqn("void"), TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Params = new[] { new BirParameter { Name = "action", Type = new TypeNode.Fn(false, text,
                new TypeNode[] { new TypeNode.Tv("method", 0) }) } } };
        var selected = new BirNewDelegate { Method = "target", FuncType = natural, Sig = new TypeNode[] { nullable } };
        var generated = new BirNewDelegate { Method = "generated", FuncType = natural };
        var closure = new BirNewClosure { Method = "invoke", FuncType = natural };
        BirVariable Use(string name, IBirExpression construction) => new() { Name = name, Type = new TypeNode.Fqn("void"),
            Init = new BirCallStatic { Method = "accept", Target = BirStaticTarget.Kotlin("accept-id", ownerType: new TypeNode.Fqn("Facade")),
                TypeArgs = new TypeNode[] { nullable }, Args = new[] { construction } } };
        var caller = new BirFunctionDeclaration { Name = "caller", Body = new IBirStatement[] {
            Use("selected", selected), Use("generated", generated), Use("closure", closure) } };
        var file = new BirFileDeclaration { FileClass = "Facade", Methods = new[] { declaration, caller } };
        var index = CollectDeclaredMemberRets(new[] { file });
        ApplySourceUses(file, index, type => type.Name == "kotlin.Int", null);
        if (selected.FuncType.Value != natural || selected.Sig.Value[0] != nullable
            || generated.FuncType.Value != expected || closure.FuncType.Value != expected)
            throw new InvalidOperationException("Source-use delegate retyping ignored the selected signature or skipped an owned target");
    }

    static void SourceUseSuspendBodySelfTest()
    {
        var integer = new TypeNode.Fqn("kotlin.Int");
        var nullable = new TypeNode.Nullable(integer);
        var erased = new TypeNode.Fqn("object");
        var ownerVariable = new TypeNode.Tv("type", 0);
        var ownerType = new TypeNode.Fqn("Cell", new TypeNode[] { integer });
        var target = new BirFunctionDeclaration { Name = "read", DeclarationId = "read-id",
            Ret = new TypeNode.Nullable(ownerVariable), Params = Array.Empty<BirParameter>() };
        var owner = new BirClassDefinition { Name = "Cell", Kind = "class",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = new[] { target } };
        var captured = new BirCaptureDescriptor { Name = "captured", Binding = new BirLocalBinding(), Type = ownerType };
        var input = new BirParameter { Name = "captured", Type = ownerType };
        var call = new BirCallInstance { Target = BirInstanceTarget.Kotlin(ownerType, "read-id"), Method = "read",
            Recv = new BirLocal { Binding = captured.Binding, Sty = ownerType }, Args = Array.Empty<IBirExpression>(),
            Ret = nullable, Sty = nullable };
        var bodyValue = new BirVariable { Name = "result", Type = erased, Init = call };
        var exit = new BirReturn { Value = OptionalField<IBirExpression>.Of((IBirExpression)call.DeepClone()) };
        var suspension = new BirNewSuspendLambda { Arity = 0, SuspendRet = nullable,
            Params = Array.Empty<BirLambdaParameter>(), Body = new IBirStatement[] { bodyValue, exit },
            Captures = new[] { captured },
            CapValues = new IBirExpression[] { new BirLocal { Binding = input.Binding, Sty = ownerType } },
            FuncType = new TypeNode.Fn(true, nullable, Array.Empty<TypeNode>()) };
        // The enclosing function returns another type, before and after the lambda.
        var text = new TypeNode.Fqn("kotlin.String");
        var after = new BirReturn { Value = call with { Recv = new BirLocal { Binding = input.Binding, Sty = ownerType } } };
        var caller = new BirFunctionDeclaration { Name = "make", Ret = text, Params = new[] { input },
            Body = new IBirStatement[] { new BirVariable { Name = "block", Type = suspension.FuncType.Value, Init = suspension }, after } };
        var file = new BirFileDeclaration { Methods = new[] { caller }, Types = new IBirTypeDeclaration[] { owner } };
        var index = CollectDeclaredMemberRets(new[] { file });
        ApplySourceUses(file, index, type => type.Name == "kotlin.Int", null);
        if (!ReferenceEquals(suspension.Body.Value[0], bodyValue) || call.Ret.Value != erased || call.Sty.Value != erased
            || !ReferenceEquals(bodyValue.Init.Value, call) || suspension.CapValues.Value[0] is not BirLocal)
            throw new InvalidOperationException("Typed source-use flow skipped the live suspend-lambda body or replaced its construction operands");
        if (exit.Value.Value is BirCast)
            throw new InvalidOperationException("A suspend lambda's return was cast to the enclosing function's result type");
        if (after.Value.Value is not BirCast { Type.Value: var result } || result != text)
            throw new InvalidOperationException("The enclosing function lost its result type after a suspend lambda");
    }

    static void SourceUseVisibilitySelfTest()
    {
        var integer = new TypeNode.Fqn("kotlin.Int");
        var nullable = new TypeNode.Nullable(integer);
        var variable = new TypeNode.Tv("type", 0);
        var erased = new TypeNode.Fqn("object");
        var declaration = new BirFunctionDeclaration { Name = "read", DeclarationId = "read-id", Ret = new TypeNode.Nullable(variable),
            Params = Array.Empty<BirParameter>(), PropertyName = "value", PropertyAccessor = "get" };
        var owner = new BirClassDefinition { Name = "Future", Kind = "class", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Methods = new[] { declaration }, Fields = new[] { new BirFieldDeclaration { Name = "value", Type = new TypeNode.Nullable(variable) } },
            Ctors = new[] { new BirConstructor { DeclarationId = "future-ctor",
                Params = new[] { new BirParameter { Name = "value", Type = new TypeNode.Nullable(variable) } } } } };
        var storage = LocalFieldDefinitions.IdentityOf(owner.Fields.Value[0]);
        var canonical = CollectDeclaredMemberRets(Array.Empty<BirFileDeclaration>());
        var before = canonical.BindSourceVisibility();
        var snapshot = CaptureNewSyntheticTypes(new BirFileDeclaration { Types = new IBirTypeDeclaration[] { owner } }, canonical);
        ApplyNewSyntheticTypes(snapshot, canonical);
        var after = canonical.BindSourceVisibility();
        if (before.IsVisibleOwner("Future") || !after.IsVisibleOwner("Future")
            || !canonical.IsVisibleOwner("Future") || !ReferenceEquals(before.MethodSlots, after.MethodSlots)
            || !ReferenceEquals(canonical.MethodSlots[declaration.LocalMethodDefinition].Signature,
                after.SelectedMethod(declaration.LocalMethodDefinition, new TypeNode.Fqn("Future"))))
            throw new InvalidOperationException("Source visibility copied or exposed a future declaration authority");
        foreach (var binding in new[] { before, after, canonical })
        {
            var application = new TypeNode.Fqn("Future", new TypeNode[] { integer });
            var read = new BirCallInstance { Method = "read", Target = BirInstanceTarget.Kotlin(application, "read-id"),
                Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = application }, Args = Array.Empty<IBirExpression>(), Ret = nullable };
            // Making the declaration visible still does not authorize a read
            // through only the method's spelling.
            var nameRead = (BirCallInstance)read.DeepClone();
            nameRead.Target = nameRead.Target.ConsumeDeclaration();
            var property = (BirCallInstance)read.DeepClone();
            property.PropertyName = "value"; property.PropertyAccessor = "get";
            var field = LocalFieldDefinitions.Select(new BirFieldGet { OwnerType = application, Name = "value", Type = nullable }, storage);
            var input = new BirParameter { Name = "value", Type = nullable };
            var construction = new BirNew { Type = application, ConstructorDeclarationId = "future-ctor", ArgTypes = new TypeNode[] { nullable },
                Args = new IBirExpression[] { new BirLocal { Binding = input.Binding, Sty = nullable } } };
            var method = new BirFunctionDeclaration { Name = "caller", Ret = new TypeNode.Fqn("void"),
                Params = new[] { input }, Body = new IBirStatement[] {
                    new BirVariable { Name = "read", Type = erased, Init = read },
                    new BirVariable { Name = "property", Type = erased, Init = property },
                    new BirVariable { Name = "field", Type = erased, Init = field },
                    new BirVariable { Name = "construction", Type = application, Init = construction },
                    new BirVariable { Name = "nameRead", Type = erased, Init = nameRead },
                } };
            // Test real base-argument flow through the visibility view; this
            // does not claim a producer for a hidden owner's this-delegation.
            var inputForDelegation = new BirParameter { Name = "value", Type = nullable };
            var delegated = new BirConstructor { Params = new[] { inputForDelegation },
                BaseArgs = new IBirExpression[] { new BirLocal { Binding = inputForDelegation.Binding, Sty = nullable } },
                DelegationDeclarationId = "future-ctor",
                Body = Array.Empty<IBirStatement>() };
            var derived = new BirClassDefinition { Name = "Derived", Kind = "class", Base = application,
                Ctors = new[] { delegated } };
            var source = new BirFileDeclaration { Methods = new[] { method }, Types = new IBirTypeDeclaration[] { derived } };
            // The exact late capability reflows newly synthesized owners, not
            // the enclosing file. Exercise its actual typed entry independently.
            var late = (BirClassDefinition)derived.DeepClone();
            late.Methods = new[] { (BirFunctionDeclaration)method.DeepClone() };
            var lateBody = late.Methods.Value[0].Body.Value;
            var lateRead = (BirCallInstance)((BirVariable)lateBody[0]).Init.Value;
            var lateConstruction = (BirNew)((BirVariable)lateBody[3]).Init.Value;
            var lateNameRead = (BirCallInstance)((BirVariable)lateBody[4]).Init.Value;
            ApplyAfterDelegateSlotAlignment(late, binding, type => type.Name == "kotlin.Int", null);
            var result = ApplyAfterReferencedOwnerBinding(source, binding, type => type.Name == "kotlin.Int", null);
            if (!ReferenceEquals(result, source) || !ReferenceEquals(source.Methods.Value[0], method)
                || !ReferenceEquals(source.Types.Value[0], derived))
                throw new InvalidOperationException("Referenced-owner capability replaced its continuing declarations");
            var visible = !ReferenceEquals(binding, before);
            if ((read.Ret.Value == erased) != visible || (property.Ret.Value == erased) != visible
                || (field.Type.Value == erased) != visible || (construction.Args.Value[0] is BirCast) != visible
                || nameRead.Ret.Value != nullable
                || (delegated.BaseArgs.Value[0] is BirCast) != visible
                || delegated.BaseArgs.Value[0] is BirCast baseCast && baseCast.Type.Value != erased)
                throw new InvalidOperationException("Owner/identity/property/constructor/slot visibility differs across phase bindings");
            var lateBaseArgument = late.Ctors.Value[0].BaseArgs.Value[0];
            if ((lateRead.Ret.Value == erased) != visible
                || (lateConstruction.Args.Value[0] is BirCast) != visible
                || lateNameRead.Ret.Value != nullable
                || (lateBaseArgument is BirCast) != visible
                || lateBaseArgument is BirCast lateBaseCast && lateBaseCast.Type.Value != erased)
                throw new InvalidOperationException("Late declared-use capability did not retain its per-file visibility ceiling");
        }
        var order = canonical.SourceApplicationOrder;
        order.Add(new[] { new InnerApplicationOrder.DeclarationFact("Inner", true, 1, "Outer") });
        var first = canonical.BindSourceVisibility();
        order.Add(new[] { new InnerApplicationOrder.DeclarationFact("Inner", true, 1, "Outer") });
        order.Add(new[] { new InnerApplicationOrder.DeclarationFact("Inner", true, 2, "Outer") });
        var second = canonical.BindSourceVisibility();
        var applicationType = new TypeNode.Fqn("Inner", new TypeNode[] {
            new TypeNode.Fqn("A"), new TypeNode.Fqn("B"), new TypeNode.Fqn("C"),
        });
        var oldOrder = first.SourceApplicationOrder.DeclarationArguments(applicationType);
        var newOrder = second.SourceApplicationOrder.DeclarationArguments(applicationType);
        if (((TypeNode.Fqn)oldOrder[0]).Name != "C" || ((TypeNode.Fqn)newOrder[0]).Name != "B"
            || !newOrder.SequenceEqual(order.DeclarationArguments(applicationType)))
            throw new InvalidOperationException("Inner owner shape updates escaped their captured phase visibility");
    }
}
