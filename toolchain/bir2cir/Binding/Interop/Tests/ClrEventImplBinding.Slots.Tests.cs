using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using static DeclarationIdentityBinding;

static partial class ClrEventImplBinding
{
    internal static void SelfTestTypedEventSlots()
    {
        TypeNode T(string name) => new TypeNode.Fqn(name);
        var integer = T("kotlin.Int");
        var text = T("kotlin.String");
        var variable = new TypeNode.Tv("type", 1);
        TypeNode Delegate(TypeNode element) => new TypeNode.Fqn("System.Action", new[] { Copy(element) });
        BirExpressionStatement Statement(IBirExpression expression) => new() { Expr = OptionalField<IBirExpression>.Of(expression) };
        BirLocal Local(BirParameter parameter) => new() { Binding = parameter.Binding };
        void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Typed event slot binding: " + message);
        }
        BirFunctionDeclaration Accessor(string kind, TypeNode element, string visibility = "public", bool isStatic = false) => new() {
            Name = kind + "_Changed", SpecialName = true, Vis = visibility, Static = isStatic,
            Params = new[] { new BirParameter { Name = "handler", Type = Delegate(element),
                FunctionSignatureType = new TypeNode.Fn(false, T("kotlin.Unit"), new[] { Copy(element) }) } },
            Ret = T("kotlin.Unit"), Body = Array.Empty<IBirStatement>(),
        };
        var baseAdd = Accessor("add", variable);
        baseAdd.Name = "selectedAdd";
        baseAdd.DeclarationId = PhysicalOnlyId("event-base", "event-add");
        var baseRemove = Accessor("remove", variable, "protected");
        baseRemove.DeclarationId = PhysicalOnlyId("event-base", "event-remove");
        var raiseId = RaiseIdentity("exact-raise");
        var staticRaiseId = RaiseIdentity("exact-static-raise");
        var raiseDeclaration = new BirFunctionDeclaration { Name = "raisePhysical", DeclarationId = raiseId, SpecialName = true,
            Params = new[] { new BirParameter { Name = "value", Type = variable } }, Ret = T("kotlin.Unit"), Body = Array.Empty<IBirStatement>() };
        BirClrEventBacking Event(BirFunctionDeclaration add, BirFunctionDeclaration remove, TypeNode element) => new() {
            K = "clrEventDecl", Name = "Changed", DelegateType = Delegate(element),
            SelectedEventAccessors = new(RuntimeMethodDefinitions.IdentityOf(add), RuntimeMethodDefinitions.IdentityOf(remove), null),
        };
        var baseEvent = Event(baseAdd, baseRemove, variable);
        baseEvent.EventDeclarationId = "event-base";
        baseEvent.EventRaiseDeclarationId = raiseId;
        var baseOwner = new BirClassDefinition { Name = "Base", Kind = "class",
            CapturedTypeParams = new[] { new BirTypeParameter { Name = "Captured" } }, TypeParams = new[] { new BirTypeParameter { Name = "Element" } },
            Methods = new[] { Accessor("add", variable), baseAdd, baseRemove, raiseDeclaration }, ClrEvents = new[] { baseEvent } };
        var otherAdd = Accessor("add", text);
        var otherRemove = Accessor("remove", text);
        otherAdd.DeclarationId = PhysicalOnlyId("event-other", "event-add");
        otherRemove.DeclarationId = PhysicalOnlyId("event-other", "event-remove");
        var other = new BirInterfaceDefinition { Name = "Other", Kind = "interface",
            Methods = new[] { otherAdd, otherRemove }, ClrEvents = new[] { Event(otherAdd, otherRemove, text) with { EventDeclarationId = "event-other" } } };
        var staticAdd = Accessor("add", text, isStatic: true);
        var staticRemove = Accessor("remove", text, "private", isStatic: true);
        staticAdd.DeclarationId = PhysicalOnlyId("event-static", "event-add");
        staticRemove.DeclarationId = PhysicalOnlyId("event-static", "event-remove");
        var staticRaise = new BirFunctionDeclaration { Name = "raiseStatic", DeclarationId = staticRaiseId, Static = true,
            Params = new[] { new BirParameter { Name = "value", Type = text } }, Ret = T("kotlin.Unit"), Body = Array.Empty<IBirStatement>() };
        var staticOwner = new BirClassDefinition { Name = "StaticOwner", Kind = "class", Methods = new[] { staticAdd, staticRemove, staticRaise },
            ClrEvents = new[] { Event(staticAdd, staticRemove, text) with {
                Static = true, EventDeclarationId = "event-static", EventRaiseDeclarationId = staticRaiseId } } };
        var derived = new BirClassDefinition { Name = "Derived", Kind = "class", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Base = new TypeNode.Fqn("Base", new[] { text, (TypeNode)new TypeNode.Tv("type", 0) }) };
        var closedBase = new TypeNode.Fqn("Base", new[] { text, integer });
        var callerReceiver = new BirParameter { Name = "receiver", Type = new TypeNode.Fqn("Derived", new[] { integer }) };
        var boundedReceiver = new BirParameter { Name = "bounded", Type = new TypeNode.Tv("method", 0) };
        var intHandler = new BirParameter { Name = "handler", Type = Delegate(integer) };
        var stringHandler = new BirParameter { Name = "stringHandler", Type = Delegate(text) };
        var externalAccessor = new BirParameter { Name = "external", Type = T("System.ComponentModel.PropertyChangedEventHandler") };
        var externalReceiver = new BirParameter { Name = "externalReceiver", Type = T("System.ComponentModel.INotifyPropertyChanged") };
        var receiver = Local(callerReceiver);
        var handler = Local(intHandler);
        var inherited = new BirEventAdd { Type = closedBase, Event = "DisplayOnly", EventDeclarationId = "event-base", Recv = receiver, Handler = handler };
        var constrained = new BirEventRemove { Type = closedBase, Event = "DisplayOnly", EventDeclarationId = "event-base",
            Recv = Local(boundedReceiver), Handler = Local(intHandler) };
        var staticSubscription = new BirEventRemove { Type = T("StaticOwner"), Event = "DisplayOnly", EventDeclarationId = "event-static",
            Handler = Local(stringHandler) };
        var externalHandler = Local(externalAccessor);
        var external = new BirEventAdd { Type = closedBase with { Assembly = "Foreign" }, Event = "Changed",
            Recv = Local(externalReceiver), Handler = externalHandler };
        var inheritedStatement = Statement(inherited);
        var constrainedStatement = Statement(constrained);
        var staticStatement = Statement(staticSubscription);
        var caller = new BirFunctionDeclaration { Name = "caller",
            Params = new[] { callerReceiver, boundedReceiver, intHandler, stringHandler, externalAccessor, externalReceiver }, TypeParams = new[] { new BirTypeParameter { Name = "T", Constraints = new[] { closedBase } } },
            Ret = T("kotlin.Unit"),
            Body = new IBirStatement[] { inheritedStatement, constrainedStatement, staticStatement, Statement(external) } };

        // Identical event labels in sibling closure frames do not select an accessor.
        BirClassDefinition Closure(string name, TypeNode bound, string selected)
        {
            var input = new BirParameter { Name = "receiver", Type = new TypeNode.Tv("type", 0) };
            var callback = new BirParameter { Name = "handler", Type = T("object") };
            var operation = new BirEventAdd { Type = bound, Event = "DisplayOnly", EventDeclarationId = selected,
                Recv = Local(input), Handler = Local(callback) };
            return new BirClassDefinition {
                Name = name, Kind = "class", CapturedTypeParams = new[] { new BirTypeParameter { Name = "C", Constraints = new[] { bound } } },
                TypeParams = new[] { new BirTypeParameter { Name = "Own" } },
                Methods = new[] { new BirFunctionDeclaration { Name = "invoke", Params = new[] { input, callback },
                    Ret = T("kotlin.Unit"), Body = new IBirStatement[] { Statement(operation) } } },
            };
        }
        var firstClosure = Closure("FirstClosure", closedBase, "event-base");
        var secondClosure = Closure("SecondClosure", T("Other"), "event-other");
        var producer = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { baseOwner, other, staticOwner } };
        var consumer = new BirFileDeclaration { Methods = new[] { caller }, Types = new IBirTypeDeclaration[] { derived, firstClosure, secondClosure } };
        var originalOwners = consumer.Types.Value;
        BindLocalSubscriptionsAll(new[] { producer, consumer });
        Require(ReferenceEquals(consumer.Types.Value, originalOwners) && ReferenceEquals(consumer.Methods.Value[0], caller)
            && inheritedStatement.Expr.Value is BirCallInstance { Virtual.Value: true, Method.Value: "selectedAdd" } bound
            && bound.OwnerType.Value is TypeNode.Fqn { Name: "Base", Args: [TypeNode.Fqn { Name: "kotlin.String" }, TypeNode.Fqn { Name: "kotlin.Int" }] }
            && ReferenceEquals(bound.Recv.Value, receiver)
            && bound.Args.Value is [BirCast { Type.Value: TypeNode.Fqn { Name: "System.Action", Args: [TypeNode.Fqn { Name: "kotlin.Int" }] } } cast]
            && ReferenceEquals(cast.E.Value, handler) && bound.DeclarationId.Value == baseAdd.DeclarationId.Value
            && bound.Sig.Value is [TypeNode.Mod { Of: TypeNode.Fqn { Name: "System.Action", Args: [TypeNode.Tv { Scope: "type", I: 1 }] } }],
            "cross-file constructed owner/delegate/open physical signature/actual identity");
        Require(constrainedStatement.Expr.Value is BirCallInstance { Recv.Value: var bounded,
                OwnerType.Value: TypeNode.Fqn { Name: "Base" }, Method.Value: "remove_Changed", DeclarationId.Value: var selected,
                Virtual.Value: true, Args.Value: [BirCast] }
            && ReferenceEquals(bounded, constrained.Recv.Value) && selected == baseRemove.DeclarationId.Value,
            "protected subscription must preserve its receiver and selected declaration for later physical dispatch");
        Require(staticStatement.Expr.Value is BirCallStatic { Owner.Value: TypeNode.Fqn { Name: "StaticOwner" }, Virtual.Value: false,
                Method.Value: "remove_Changed", Args.Value: [BirCast] }, "private static subscription must not acquire a receiver");
        Require(((BirExpressionStatement)firstClosure.Methods.Value[0].Body.Value[0]).Expr.Value
                is BirCallInstance { Args.Value: [BirCast { Type.Value: TypeNode.Fqn { Args: [TypeNode.Fqn { Name: "kotlin.Int" }] } }] }
            && ((BirExpressionStatement)secondClosure.Methods.Value[0].Body.Value[0]).Expr.Value
                is BirCallInstance { Args.Value: [BirCast { Type.Value: TypeNode.Fqn { Args: [TypeNode.Fqn { Name: "kotlin.String" }] } }] },
            "sibling closure frame identity/captured prefix");
        Require(ReferenceEquals(((BirExpressionStatement)caller.Body.Value[3]).Expr.Value, external)
            && ReferenceEquals(external.Handler.Value, externalHandler),
            "referenced events must remain for native member binding");

        var argument = new BirCallStatic { Method = "argument", Ret = integer, Args = Array.Empty<IBirExpression>() };
        var thisReceiver = new BirThis { Sty = new TypeNode.Fqn("Derived", new[] { integer }) };
        var raising = Statement(new BirEventRaise { Type = closedBase, Event = "DisplayOnly", EventDeclarationId = "exact-raise", Super = true, Recv = thisReceiver,
            Args = new IBirExpression[] { argument } });
        var raisingStatic = Statement(new BirEventRaise { Type = T("StaticOwner"), Event = "DisplayOnly", EventDeclarationId = "exact-static-raise", Static = true,
            Args = new IBirExpression[] { new BirConstant { Type = text, Value = new BirLiteral.TextLiteral("value") } } });
        caller.Body = caller.Body.Value.Concat(new IBirStatement[] { raising, raisingStatic }).ToArray();
        BindRaisesAll(new[] { producer, consumer }, null);
        Require(!baseEvent.EventRaiseDeclarationId.IsPresent && !staticOwner.ClrEvents.Value[0].EventRaiseDeclarationId.IsPresent
            && raising.Expr.Value is BirCallInstance { Method.Value: "raisePhysical", DeclarationId.Value: var selectedRaise,
                Sig.Value: [TypeNode.Tv { Scope: "type", I: 1 }], Super.Value: true, Virtual.Value: false } raised
            && selectedRaise == raiseId && ReferenceEquals(raised.Recv.Value, thisReceiver) && raised.Args.Value[0] is BirCast boxed
            && boxed.Type.Value is TypeNode.Nullable { Of: TypeNode.Fqn { Name: "kotlin.Any" } }
            && ReferenceEquals(boxed.E.Value, argument)
            && !raised.Ret.IsPresent && !raised.Sty.IsPresent,
            "selected local raise identity/open signature/super receiver/argument single evaluation/fact absence");
        Require(raisingStatic.Expr.Value is BirCallStatic { Method.Value: "raiseStatic", DeclarationId.Value: var selectedStaticRaise,
            Sig.Value: [TypeNode.Fqn { Name: "kotlin.String" }], Virtual.Value: false } && selectedStaticRaise == staticRaiseId,
            "selected static raise declaration");
        Require(!other.ClrEvents.Value[0].EventRaiseDeclarationId.IsPresent && baseAdd.DeclarationId.HasValue && baseRemove.DeclarationId.HasValue,
            "accessor-only declarations must not gain a raise identity");
        Console.WriteLine("[event slots] self-test OK (cross-file declarations, constructed/captured frames, sibling identity, lexical calls and exact raises)");
    }
}
