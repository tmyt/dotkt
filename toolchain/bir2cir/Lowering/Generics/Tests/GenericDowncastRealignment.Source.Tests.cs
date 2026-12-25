using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class GenericDowncastRealignment
{
    internal static void SourceSelfTest()
    {
        static void Need(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Source downcast realignment: " + message); }
        static OptionalField<IBirExpression> E(IBirExpression value) => OptionalField<IBirExpression>.Of(value);
        var text = new TypeNode.Fqn("kotlin.String"); var any = new TypeNode.Fqn("object");
        var variable = new TypeNode.Tv("type", 0);
        TypeNode.Fqn Face(TypeNode argument) => new("RealignFace", new[] { argument });
        TypeNode.Fqn Derived(TypeNode argument) => new("RealignDerived", new[] { argument });
        var definition = new BirClassDefinition { Name = "RealignDerived", Kind = "class",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Interfaces = new TypeNode[] { Face(variable) } };
        var operand = new BirNativeInstance { Type = Face(text), Ret = Face(any), Sty = Face(new TypeNode.Fqn("kotlin.Int")) };
        var cast = new BirCast { Type = Derived(text), E = E(operand) };
        var local = new BirVariable { Name = "item", Type = Derived(text), Init = E(cast) };
        var widerCast = (BirCast)cast.DeepClone();
        var wider = new BirVariable { Name = "wide", Type = Face(any), Init = E(widerCast) };
        BirLocal Local() => new() { Binding = local.Binding };
        var receiver = Local() with { Sty = Derived(text) };
        var call = new BirCallInstance { Target = BirInstanceTarget.Lowered(Derived(text)), Method = "read", Recv = E(receiver) };
        var uninitialized = new BirVariable { Name = "uninitialized", Type = Derived(text) };
        var nullInitializer = new BirVariable { Name = "nullInitializer", Type = Derived(text), Init = OptionalField<IBirExpression>.Null };
        // This owner consumes already-present type/receiver facts; it never
        // completes a missing fact owned by another binding/lowering stage.
        var missingOwner = new BirCallInstance { Method = "read", Recv = E(Local()) };
        var nullOwner = new BirCallInstance { Method = "read", Target = BirInstanceTarget.Lowered(OptionalField<TypeNode>.Null),
            Recv = E(Local()) };
        var missingReceiver = new BirCallInstance { Method = "read", Target = BirInstanceTarget.Lowered(Derived(text)) };
        var nullReceiver = new BirCallInstance { Method = "read", Target = BirInstanceTarget.Lowered(Derived(text)), Recv = OptionalField<IBirExpression>.Null };
        var missingTarget = new BirCast { E = E(Local()) };
        var nullTarget = new BirCast { Type = OptionalField<TypeNode>.Null, E = E(Local()) };
        var otherItem = new BirParameter { Name = "item", Type = Derived(text) };
        var shadow = new BirCallInstance { Target = BirInstanceTarget.Lowered(Derived(text)), Method = "read",
            Recv = E(new BirLocal { Binding = otherItem.Binding }) };
        var method = new BirFunctionDeclaration { Name = "use", Params = Array.Empty<BirParameter>(),
            Body = new IBirStatement[] { uninitialized, nullInitializer, local, wider, new BirExpressionStatement { Expr = E(call) },
                new BirExpressionStatement { Expr = E(missingOwner) }, new BirExpressionStatement { Expr = E(nullOwner) },
                new BirExpressionStatement { Expr = E(missingReceiver) }, new BirExpressionStatement { Expr = E(nullReceiver) },
                new BirVariable { Name = "missingTarget", Type = Derived(text), Init = E(missingTarget) },
                new BirVariable { Name = "nullTarget", Type = Derived(text), Init = E(nullTarget) } }, InlineBir = new byte[] { 0x80 } };
        var sibling = new BirFunctionDeclaration { Name = "sibling", Params = new[] { otherItem }, Body = new IBirStatement[] {
                new BirExpressionStatement { Expr = E(shadow) } } };
        var root = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { definition }, Methods = new[] { method, sibling } };
        var snapshot = Collect(new[] { root });
        var foreignTarget = Derived(text) with { KotlinAssembly = "Selected" };
        var foreignSource = Face(any) with { Assembly = "Selected" };
        Need(Realign(foreignTarget, Face(any), snapshot) == null
            && Realign(Derived(text), foreignSource, snapshot) == null,
            "a scoped type entered a same-spelled local hierarchy");
        var externalEdge = Collect(new[] { root });
        externalEdge["RealignDerived"].Interfaces = [Face(variable) with { Assembly = "Selected" }];
        Need(Realign(Derived(text), foreignSource, externalEdge) == Derived(any),
            "an exact external base could no longer constrain a local cast");
        using var refs = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        var scope = typeof(object).Assembly.GetName().Name;
        TypeNode.Fqn External(TypeNode arg, string assembly) => new("System.Collections.Generic.IEnumerable`1", [arg]) { Assembly = assembly };
        var diamond = new Dictionary<string, Def> {
            ["RealignDerived"] = new() { Arity = 1, Interfaces = [new("Left", [variable]), new("Right", [variable])] },
            ["Left"] = new() { Arity = 1, Interfaces = [External(variable, scope)] },
            ["Right"] = new() { Arity = 1, Interfaces = [External(variable, scope.ToLowerInvariant())] },
        };
        var selectedTarget = Derived(text) with { Classifier = new TypeNode.SourceClassifier("probe", [], "Derived") };
        var realigned = Realign(selectedTarget, External(any, scope), diamond, refs);
        Need(realigned == (selectedTarget with { Args = [any] }) && realigned.Classifier == selectedTarget.Classifier,
            "equivalent scoped diamond or target head identity was lost");
        diamond["Right"].Interfaces = [External(text, scope)];
        Need(Realign(selectedTarget, External(any, scope), diamond, refs) == null,
            "distinct constructed paths were treated as a unique equation");
        var solved = new TypeNode[1];
        var stringType = new TypeNode.Fqn("System.String") { Assembly = scope };
        Need(Unify(variable, stringType, solved, refs)
            && Unify(variable, stringType with { Assembly = scope.ToLowerInvariant() }, solved, refs)
            && !Unify(variable, new TypeNode.Fqn("System.Int32") { Assembly = scope }, solved, refs),
            "repeated equations did not use selected declaration identity");
        Need(Realign(selectedTarget, External(any, scope) with { ProducerRelative = true }, diamond, refs) == null,
            "producer-relative owner matched a selected declaration");
        var capturedEdge = snapshot["RealignDerived"].Interfaces[0];
        // The caller passes this SAME earlier hierarchy, not a later recapture.
        definition.Interfaces = new TypeNode[] { Face(text) };
        Apply(root, snapshot);
        Need(widerCast.Type.Value == Derived(any) && wider.Type.Value == Face(any),
            "realigning a cast narrowed its wider destination");
        Need(cast.Type.Value == Derived(any) && local.Type.Value == Derived(any) && call.OwnerType.Value == Derived(any)
            && shadow.OwnerType.Value == Derived(text) && snapshot["RealignDerived"].Interfaces[0] == capturedEdge,
            "ret/type priority, sequential local continuation, method scope or frozen hierarchy changed");
        Need(ReferenceEquals(cast.E.Value, operand) && ReferenceEquals(call.Recv.Value, receiver)
            && ReferenceEquals(root.Methods.Value[0], method) && method.InlineBir.Value.SequenceEqual(new byte[] { 0x80 }),
            "owning operands/declarations or opaque payload changed");
        Need(!uninitialized.Init.IsPresent && nullInitializer.Init.IsNull
            && uninitialized.Type.Value == Derived(text) && nullInitializer.Type.Value == Derived(text)
            && ReferenceEquals(method.Body.Value[0], uninitialized) && ReferenceEquals(method.Body.Value[1], nullInitializer)
            && !missingOwner.OwnerType.IsPresent && nullOwner.OwnerType.IsNull
            && !missingReceiver.Recv.IsPresent && nullReceiver.Recv.IsNull
            && !missingTarget.Type.IsPresent && nullTarget.Type.IsNull,
            "absent/null initializer, owner, receiver or target facts were read or invented by realignment");
        var incomplete = new Def { Arity = 2, Interfaces = new[] { Face(variable) } };
        Need(Realign(new TypeNode.Fqn("Incomplete", new TypeNode[] { text, text }), Face(any),
                new Dictionary<string, Def> { ["Incomplete"] = incomplete }) == null,
            "an incomplete generic equation invented an argument");
        var once = root.DeepClone(); Apply(root, snapshot);
        Need(root.StructurallyEquals(once), "completed downcast alignment was applied twice");
        Console.WriteLine("[source downcast realignment] self-test OK (same hierarchy, ret-before-type, sequential scopes, exact operands and incomplete equations)");
    }
}
