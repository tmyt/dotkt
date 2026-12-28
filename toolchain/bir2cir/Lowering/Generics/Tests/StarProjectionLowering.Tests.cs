using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using System.Reflection;
using System.Reflection.Emit;

static partial class StarProjectionLowering
{
    internal static void SourceSelfTest()
    {
        var directory = Directory.CreateTempSubdirectory("dotkt-star-helper-");
        try
        {
            var path = Path.Combine(directory.FullName, "DotKt.Stdlib.dll");
            var assembly = new PersistedAssemblyBuilder(new AssemblyName("DotKt.Stdlib"), typeof(object).Assembly);
            var module = assembly.DefineDynamicModule("DotKt.Stdlib");
            module.DefineType("CompilerRecipe", TypeAttributes.Public).CreateType();
            foreach (var name in new[] { "Collection", "List", "Iterable", "MutableIterable", "Set" })
            {
                var classifier = module.DefineType($"kotlin.collections.{name}`1",
                    TypeAttributes.Public | TypeAttributes.Interface | TypeAttributes.Abstract);
                classifier.DefineGenericParameters("T");
                classifier.CreateType();
            }
            assembly.Save(path);
            using var refs = ReferenceMetadataIndex.StarProjectionTestIndex(path);
            CheckSelectedProtocols(refs);
        }
        finally { directory.Delete(recursive: true); }
    }

    static void CheckSelectedProtocols(ReferenceMetadataIndex refs)
    {
        var stars = new TypeNode[] { new TypeNode.Star() };
        var list = new TypeNode.Fqn("kotlin.collections.List", stars);
        var iterable = new TypeNode.Fqn("kotlin.collections.Iterable", stars);
        var mutableIterable = new TypeNode.Fqn("kotlin.collections.MutableIterable", stars);
        var collection = new TypeNode.Fqn("kotlin.collections.Collection", stars);
        var selected = collection with { KotlinAssembly = "DotKt.Stdlib" };
        var closed = selected with { Args = new[] { Any } };
        Check(MemberCallSubstitution.ProjectedCollectionReceiver(closed, selected, false, null, refs)
            && !MemberCallSubstitution.ProjectedCollectionReceiver(closed, selected with { KotlinAssembly = "Other" }, false, null, refs),
            "a projected namesake from another assembly must not change the selected receiver");
        var items = new BirParameter { Name = "items", Type = collection };
        var value = new BirParameter { Name = "value", Type = Any };
        var count = new BirCallInstance { Target = BirInstanceTarget.Kotlin(collection, "count-slot"), Method = "size", Prop = "get", Args = Array.Empty<IBirExpression>(),
            Recv = new BirLocal { Binding = items.Binding } };
        var test = new BirIsInstance { Type = list, NullMatches = true, E = new BirCallStatic { Method = "testEffect" } };
        var cast = new BirCast { Type = new TypeNode.Nullable(list), E = new BirCallStatic { Method = "castEffect" } };
        var concreteTarget = new TypeNode.Fqn("kotlin.collections.List", new[] { Any });
        var concrete = new BirInstanceOrNull { Type = concreteTarget, E = new BirLocal { Binding = value.Binding } };
        var iterableCast = new BirCast { Type = iterable, E = new BirLocal { Binding = value.Binding } };
        var rawIterator = new BirCallInstance { Target = BirInstanceTarget.Kotlin(mutableIterable, "iterator-slot"), Method = "other", Args = Array.Empty<IBirExpression>(),
            Recv = new BirCast { Type = mutableIterable, E = new BirCallStatic { Method = "iteratorEffect" } } };
        var nonNullableTest = new BirIsInstance { Type = list, E = new BirCallStatic {
            Method = "nonNullableEffect", Ret = AnyN, Args = Array.Empty<IBirExpression>() } };
        var namesake = new TypeNode.Fqn("kotlin.collections.Set", stars);
        refs.SetLocalEmittedTypes(new HashSet<string> { namesake.Name });
        var local = new BirParameter { Name = "local", Type = namesake };
        var localCall = new BirCallInstance { Target = BirInstanceTarget.Lowered(namesake), Method = "isEmpty", Args = Array.Empty<IBirExpression>(),
            Recv = new BirLocal { Binding = local.Binding } };
        var localTest = new BirIsInstance { Type = namesake, E = new BirLocal { Binding = local.Binding } };
        var body = new IBirStatement[] {
            new BirExpressionStatement { Expr = count }, new BirExpressionStatement { Expr = test },
            new BirExpressionStatement { Expr = cast }, new BirExpressionStatement { Expr = concrete },
            new BirExpressionStatement { Expr = iterableCast }, new BirExpressionStatement { Expr = rawIterator },
            new BirExpressionStatement { Expr = nonNullableTest },
            new BirExpressionStatement { Expr = localCall }, new BirExpressionStatement { Expr = localTest },
        };
        var method = new BirFunctionDeclaration { Name = "probe", Params = new[] { items, value, local }, Body = body };
        var methods = new[] { method };
        var file = new BirFileDeclaration { Methods = methods };
        Apply(file, refs, new(file), id => id switch {
            "count-slot" => new(collection.Name, "size", 0, false),
            "iterator-slot" => new(mutableIterable.Name, "iterator", 0, false),
            _ => null,
        });
        BirGraphValue At(int index) => (BirGraphValue)((BirExpressionStatement)body[index]).Expr.Value;
        var countCall = (BirCallStatic)At(0);
        var testCall = (BirCallStatic)At(1);
        var castCall = (BirCallStatic)At(2);
        var concreteResult = (BirInstanceOrNull)At(3);
        var iterator = (BirCallStatic)At(5);
        Check(ReferenceEquals(file.Methods.Value, methods) && ReferenceEquals(method.Body.Value, body)
            && countCall.Method.Value == "projectedViewCountErased" && countCall.DeclarationId.Value == "selected-count"
            && countCall.TypeArgs.Value.Length == 0 && countCall.Args.Value.Length == 3
            && ((BirLiteral.IntegerLiteral)((BirConstant)countCall.Args.Value[2]).Value.Value).Value == 0,
            "static collection operations must preserve owner records and bind the exact helper with its family/preference operands");
        Check(testCall.Method.Value == "starProjectionKotlinNullableCollectionIsInstance"
            && testCall.Args.Value[0] is BirCallStatic { Method.Value: "testEffect" }
            && castCall.Method.Value == "starProjectionKotlinNullableCollectionCast" && castCall.DotktProjectedCollection.Value
            && concreteResult.Type.Value == concreteTarget && concreteResult.E.Value is BirCallStatic { Method.Value: "starProjectionKotlinCollectionSafeCast" }
            && ReferenceEquals(At(4), iterableCast) && iterableCast.DotktProjectedCollection.Value
            && iterableCast.Type.Value is TypeNode.Fqn { Name: "System.Collections.IEnumerable", Args: null },
            "nullable classifiers, concrete Any applications and raw Iterable facade provenance must remain distinct");
        Check(iterator.Method.Value == "clrMutableViewIterator" && iterator.DeclarationId.OrDefault() == "selected-mutable-iterator"
            && iterator.Owner.Value is TypeNode.Fqn iteratorOwner && iteratorOwner.KotlinAssembly == refs.CompileStdlibName
            && iterator.Args.Value[0] is BirCast rawCast
            && rawCast.Type.Value is TypeNode.Fqn { Name: "System.Collections.IEnumerable" }
            && rawCast.E.Value is BirCallStatic { Method.Value: "iteratorEffect" }
            && rawCast.DotktProjectedCollection.Value && UsedRuntimeFallback,
            "mutable Iterable dispatch must preserve its observable raw cast and original receiver effect");
        Check(At(6) is BirCallStatic { Method.Value: "starProjectionKotlinCollectionIsInstance" } nonNullable
            && nonNullable.Args.Value[0] is BirCallStatic { Method.Value: "nonNullableEffect" },
            "an absent optional null-match flag must retain the nonnullable classifier contract");
        Check(ReferenceEquals(At(7), localCall) && ReferenceEquals(At(8), localTest),
            "a local namesake must not select collection operations or classifiers from the stdlib");
        var nodes = new List<BirGraphValue>(); file.Visit(nodes.Add);
        Check(nodes.OfType<BirCallStatic>().Count(call => call.Method.OrDefault() == "castEffect") == 1
            && nodes.OfType<BirCallStatic>().Count(call => call.Method.OrDefault() == "iteratorEffect") == 1,
            "projection must not duplicate effectful operands");
        HelperFrameSelfTest(refs);
        Console.WriteLine("[typed star projection] self-test OK (physical helper binding, nullable classifiers, concrete views, raw protocol, copies)");
    }

    static void HelperFrameSelfTest(ReferenceMetadataIndex refs)
    {
        var callerFrame = new NullableRepresentationFrame(2, new[] { 1 });
        var method = new BirFunctionDeclaration { Name = "caller", Params = Array.Empty<BirParameter>(),
            TypeParams = new[] { new BirTypeParameter { Name = "First" }, new BirTypeParameter { Name = "Second" }, new BirTypeParameter { Name = "NullableSecond" } },
            Body = Array.Empty<IBirStatement>(), NullableRepresentationFrame = callerFrame };
        var context = new CollectionHelperBinding.CollectionSourceContext().ExtendFrame(method);
        var variable = callerFrame.Variable(new TypeNode.Tv("method", 1), NullableRepresentationFrame.Role.Ordinary);
        var receiver = new BirLocal { Binding = new BirLocalBinding() };
        var plan = MemberCallSubstitution.SelectStaticCollectionOperation("contains", null, 1, true,
            new TypeNode.Fqn("kotlin.collections.Collection", new TypeNode[] { variable }), variable, null);
        var original = new BirCallInstance { Recv = receiver, Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding() } } };
        var source = CollectionHelperBinding.DescribeCollectionOperation(plan, original, refs, MemberCallSubstitution.CollectionOperationPhase.Source);
        var request = CollectionHelperBinding.DescribeCollectionOperation(plan, original, refs, MemberCallSubstitution.CollectionOperationPhase.Physical);
        Check(ReferenceEquals(source.Arguments[0], receiver) && ReferenceEquals(source.Arguments[3], original.Args.Value[0])
            && !ReferenceEquals(request.Arguments[0], receiver) && !ReferenceEquals(request.Arguments[3], original.Args.Value[0])
            && source.TypeArguments.Single() == variable && request.TypeArguments.Single() == variable,
            "the shared renderer must preserve source occurrences but snapshot physical authored operands");
        var physical = MemberCallSubstitution.CreatePhysicalHelper(request, refs, context, _ => false);
        var helpers = new SourceHelperBinder([], refs);
        var selected = helpers.Create(source);
        Check(helpers.SelectedCollectionSlot(selected) == ProjectedCollectionSlot.Contains
            && helpers.SelectedCollectionSlot(new BirCallStatic {
                Target = BirStaticTarget.Kotlin("selected-count", owner: new TypeNode.Fqn(ProjectedCollectionSlot.Count.Owner)),
            }) == ProjectedCollectionSlot.Count, "each imported read must bind its slot without unrelated mutation declarations");
        Check(selected.DeclarationId.Value == physical.DeclarationId.Value && selected.Owner.Value == physical.Owner.Value
            && selected.TypeArgs.Value.Length == 1 && ReferenceEquals(selected.Args.Value[0], receiver),
            "source and physical requests must select the same declaration without sharing their frames");
        Check(physical.DeclarationId.Value == "selected-contains" && physical.TypeArgs.Value.Length == 2
            && physical.TypeArgs.Value[0] == variable && physical.TypeArgs.Value[1] == callerFrame.NullableVariable(new TypeNode.Tv("method", 1))
            && ReferenceEquals(physical.Args.Value, request.Arguments) && source.TypeArguments.Length == 1,
            "physical helper closure must share the caller's authored nullable frame without mutating source binding or value operands");
        var ownerFrame = new NullableRepresentationFrame(1, new[] { 0 });
        var owner = new BirClassDefinition { Name = "Owner", Kind = "class",
            TypeParams = new[] { new BirTypeParameter { Name = "T" }, new BirTypeParameter { Name = "NullableT" } },
            KotlinSupertypesPre = SourceTypeFacts.Empty.MergeNullableFrame(ownerFrame) };
        var ownerContext = new CollectionHelperBinding.CollectionSourceContext().ExtendFrame(owner).ExtendFrame(
            new BirFunctionDeclaration { Params = Array.Empty<BirParameter>(), Body = Array.Empty<IBirStatement>() });
        physical = MemberCallSubstitution.CreatePhysicalHelper(request with {
            TypeArguments = [new TypeNode.Tv("type", 0)] }, refs, ownerContext, _ => false);
        Check(ReferenceEquals(ownerContext.OwnerFrame, ownerFrame) && ownerContext.MethodFrame == null
            && physical.TypeArgs.Value[1] == ownerFrame.NullableVariable(new TypeNode.Tv("type", 0)),
            "method scope must keep its enclosing declaration frame while resetting the unrelated method frame");

        var facade = new BirFileDeclaration { FileClass = source.Owner, Methods = new[] { new BirFunctionDeclaration {
            Static = true, Name = source.Method, DeclarationId = "local-helper",
            TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Params = source.Signature.Select(type => new BirParameter { Type = type }).ToArray(),
        } } };
        refs.RegisterLocalEmittedType(source.Owner);
        var appCall = new SourceHelperBinder([facade], refs).Create(source);
        Check(appCall.DeclarationId.Value == selected.DeclarationId.Value && appCall.Owner.Value == selected.Owner.Value,
            "a same-named application facade must not replace the selected stdlib helper");
        refs.AsFixtureCompileStdlib(refs.CompileStdlibName, compiling: true);
        facade.Methods.Value[0].DeclarationId = selected.DeclarationId.Value;
        var local = new SourceHelperBinder([facade], refs).Create(source);
        var closed = MemberCallSubstitution.CreatePhysicalHelper(request, refs, context, _ => false);
        Check(local.DeclarationId.Value == closed.DeclarationId.Value && local.Owner.Value == new TypeNode.Fqn(source.Owner)
            && closed.Owner.Value == local.Owner.Value,
            "stdlib helpers must keep their local owner when reading physical frames from the reference twin");
        var declaration = facade.Methods.Value.Single();
        facade.Methods = new[] { declaration, declaration with { DeclarationId = "ambiguous-local-helper" } };
        try { new SourceHelperBinder([facade], refs).Create(source); }
        catch (InvalidOperationException error) when (error.Message.EndsWith("has 2 local declarations", StringComparison.Ordinal)) { return; }
        throw new InvalidOperationException("An ambiguous local stdlib helper must not fall back to its reference twin");
    }

    static void Check(bool condition, string message)
    { if (!condition) throw new InvalidOperationException("Typed star projection: " + message); }
}

sealed partial class ReferenceMetadataIndex
{
    internal static ReferenceMetadataIndex StarProjectionTestIndex(string stdlibPath)
    {
        var index = Build(new[] { typeof(object).Assembly.Location, stdlibPath });
        var compiler = DeclaringReference.Of(index.ResolveRefTypeIn("CompilerRecipe", index.CompileStdlibName));
        var any = new TypeNode.Fqn("kotlin.Any");
        var preference = new TypeNode.Nullable(new TypeNode.Fqn("object"));
        var integer = new TypeNode.Fqn("kotlin.Int");
        index.SetFixtureMembers(compiler.AssemblyName, "DotKt.Runtime.CompilerServices.StarProjectionRuntimeKt", new List<MemberBinding> {
            new("DotKt.Runtime.CompilerServices.StarProjectionRuntimeKt", "projectedViewCountErased", 3, null, false, true,
                ParamTypeNodes: new TypeNode[] { any, preference, integer }, DeclarationId: "selected-count")
                { DeclaringReference = compiler with { MetadataName = "DotKt.Runtime.CompilerServices.StarProjectionRuntimeKt" } },
        });
        var plan = MemberCallSubstitution.SelectStaticCollectionOperation("contains", null, 1, true,
            new TypeNode.Fqn("kotlin.collections.Collection"), new TypeNode.Fqn("object"), null);
        var signature = MemberCallSubstitution.CollectionOperationTypes(plan);
        index.SetFixtureMembers(compiler.AssemblyName, "kotlin.collections.ClrCollectionDefaultsKt", new List<MemberBinding> {
            new("kotlin.collections.ClrCollectionDefaultsKt", "clrProjectedViewContains", signature.Length, null, false, true,
                ParamTypeNodes: signature, DeclarationId: "selected-contains", MethodArity: 2,
                NullableFrame: new NullableRepresentationFrame(1, new[] { 0 }))
                { DeclaringReference = compiler with { MetadataName = "kotlin.collections.ClrCollectionDefaultsKt" } },
            new("kotlin.collections.ClrCollectionDefaultsKt", "clrMutableViewIterator", 3, null, false, true,
                ParamTypeNodes: new TypeNode[] { any, preference, integer }, DeclarationId: "selected-mutable-iterator", MethodArity: 1)
                { DeclaringReference = compiler with { MetadataName = "kotlin.collections.ClrCollectionDefaultsKt" } },
        });
        // A namesake facade in another reference is a different TypeDef; it must not compete with the stdlib helper.
        return index.WithFixtureReference("Application", new ReferenceDotKtMetadata()
            .Member("kotlin.collections.ClrCollectionDefaultsKt", new("kotlin.collections.ClrCollectionDefaultsKt",
                "clrMutableViewIterator", 3, null, false, true, ParamTypeNodes: new TypeNode[] { any, preference, integer }, MethodArity: 1,
                DeclarationId: "namesake-mutable-iterator")
                { DeclaringReference = new("Application", "kotlin.collections.ClrCollectionDefaultsKt", Guid.Empty) }));
    }
}
