using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class MemberCallSubstitution
{
    internal static void FactoriesSourceSelfTest()
    {
        static void Require(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Typed member factories: " + message); }
        var integer = new TypeNode.Fqn("kotlin.Int");
        var single = new TypeNode.Fqn("kotlin.Float");
        var text = new TypeNode.Fqn("kotlin.String");
        var any = new TypeNode.Fqn("object");
        var metadata = new ReferenceDotKtMetadata();
        metadata.Declare("Producer", kotlin: true)
            .Member("Producer", new MemberBinding("Producer", "selectedArray", 1, null, false, true,
                ParamTypeNodes: new TypeNode[] { new TypeNode.Array(text) }, DeclarationId: "referenced-array",
                ArrayFactoryKind: "vararg"));
        // The aliased stdlib classifiers live in another reference than the producer selected below.
        var aliases = new ReferenceDotKtMetadata()
            .Declare("kotlin.Int", kind: "struct", kotlin: true, alias: "System.Int32")
            .Declare("kotlin.Float", kind: "struct", kotlin: true, alias: "System.Single")
            .Declare("kotlin.String", kotlin: true, alias: "System.String")
            .Declare("kotlin.collections.HashSet`1", arity: 1, kotlin: true,
                sourceName: "kotlin.collections.HashSet", alias: "System.Collections.Generic.HashSet")
            .Declare("kotlin.text.StringBuilder", kotlin: true, alias: "System.Text.StringBuilder")
            .Declare("kotlin.collections.ArrayList`1", arity: 1, kotlin: true,
                sourceName: "kotlin.collections.ArrayList", alias: "System.Collections.Generic.List");
        var builderAssembly = typeof(System.Text.StringBuilder).Assembly;
        var refs = ReferenceMetadataIndex.DefaultDemandTestIndex(metadata, [builderAssembly.Location])
            .WithFixtureReference("stdlib-aliases", aliases).AsFixtureCompileStdlib("stdlib-aliases");
        var previousFactories = _localFactories;
        var previousOracle = _isValue;
        try
        {
            _isValue = type => type.Name is "kotlin.Int" or "kotlin.Float";
            _localFactories = new Dictionary<string, LocalFactory> {
                ["array"] = new("vararg", null, null),
                ["primitive-array"] = new("vararg", "kotlin.Int", null),
                ["sized"] = new("sized", null, null),
            };
            var context = new CollectionHelperBinding.CollectionSourceContext();
            // kotc scopes each aliased classifier to the reference that declares it.
            TypeNode.Fqn Aliased(string name, TypeNode[] args = null) => new(name, args) { KotlinAssembly = "stdlib-aliases" };
            var copy = new BirNew { Type = Aliased("kotlin.collections.ArrayList", new TypeNode[] { integer }),
                KotlinCollectionCopy = true, ArgTypes = new TypeNode[] {
                    ClrMemberResolution.CoreOwner(refs, "System.Collections.Generic.IEnumerable`1", new TypeNode[] { integer }) },
                Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding() } } };
            copy.ConstructorNativeKey = TerminalAliasConstructorKey(refs, copy, currentFrames: false);
            Require(TransformNew(copy, refs) is BirNewClr { KotlinCollectionCopy.HasValue: true, KotlinCollectionCopy.Value: true },
                "selected Kotlin collection-copy custody was lost at alias substitution");
            BirCallStatic Effect(string name, TypeNode type) => new() {
                Method = name, Ret = type, Args = Array.Empty<IBirExpression>(),
            };
            BirConstant Number(int value) => new() { Type = integer, Value = new BirLiteral.IntegerLiteral(value) };
            BirCallStatic Factory(string id, IBirExpression[] args, TypeNode[] typeArgs = null) => new() {
                Method = "sameName", Target = BirStaticTarget.Kotlin(id), Args = args,
                TypeArgs = typeArgs == null ? default : OptionalField<TypeNode[]>.Of(typeArgs),
            };

            var capacity = Effect("capacity", integer);
            var loadFactor = Effect("loadFactor", single);
            var constructor = new BirNew { Type = Aliased("kotlin.collections.HashSet", new TypeNode[] { integer }),
                ArgTypes = new TypeNode[] { integer, single }, Args = new IBirExpression[] { capacity, loadFactor } };
            constructor.ConstructorNativeKey = TerminalAliasConstructorKey(refs, constructor, currentFrames: false);
            var mapped = (BirValueBlock)TransformNew(constructor, refs);
            Require(mapped.Stmts.Value.Length == 2
                && mapped.Stmts.Value.Cast<BirVariable>().Select(variable => ((BirCallStatic)variable.Init.Value).Method.Value)
                    .SequenceEqual(new[] { "capacity", "loadFactor" })
                && mapped.Result.Value is BirNewClr physical && physical.Args.Value.Single() is BirLocal local
                && local.Binding == ((BirVariable)mapped.Stmts.Value[0]).Binding
                && physical.ArgTypes.Value.Single() == integer
                && constructor.Args.Value.Length == 2 && ReferenceEquals(constructor.Args.Value[0], capacity),
                "mapped load-factor effects were dropped/reordered or constructor signature changed");
            AssertNoPlanVocabulary(mapped);
            constructor.Args = new IBirExpression[] { Number(16), new BirConstant { Type = single, Value = new Float32Literal(BitConverter.SingleToInt32Bits(0.75f)) } };
            Require(TransformNew(constructor, refs) is BirNewClr { Args.Value.Length: 1 },
                "droppable load-factor literal introduced a dead evaluation block");
            var stringBuilder = new BirNew { Type = Aliased("kotlin.text.StringBuilder"),
                ArgTypes = new TypeNode[] { new TypeNode.Fqn("kotlin.CharSequence") }, Args = new IBirExpression[] { Effect("content", text) } };
            stringBuilder.ConstructorNativeKey = TerminalAliasConstructorKey(refs, stringBuilder, currentFrames: false);
            Require(TransformNew(stringBuilder, refs) is BirNewClr ctor
                && ctor.ArgTypes.Value.Single() == text && ctor.Args.Value.Single() is BirCallStatic {
                    Owner.Value: TypeNode.Fqn { Name: "kotlin.LibraryKt" }, Method.Value: "toString", Sig.Value.Length: 1 },
                "alias constructor did not preserve its declared CharSequence-to-String conversion");
            var array = new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Array(integer) };
            Require(TransformStorageField(new BirFieldGet { Name = "storage", OwnerType = new TypeNode.Fqn("kotlin.UIntArray"), Recv = array })
                    is BirCast { Type.Value: TypeNode.Array { Elem: TypeNode.Fqn { Name: "kotlin.Int" } } }
                && TransformNew(new BirNew { Type = new TypeNode.Fqn("kotlin.UIntArray"), Args = new IBirExpression[] { array } }, refs)
                    is BirCast { Type.Value: TypeNode.Array { Elem: TypeNode.Fqn { Name: "kotlin.UInt" } } }
                && TransformStaticField(new BirStaticFieldGet { OwnerType = new TypeNode.Fqn("kotlin.String"), ObjectValue = true }, refs)
                    is BirConstant { Value.Value: BirLiteral.NullLiteral }
                && TransformStaticField(new BirStaticFieldGet { OwnerType = new TypeNode.Fqn("kotlin.String"), Name = "INSTANCE" }, refs) == null,
                "unsigned storage/wrap or erased object value changed");

            var pack = new BirNewArray { Elem = text, Elems = new IBirExpression[] { Effect("first", text), Effect("second", text) } };
            var referenced = Factory("referenced-array", new IBirExpression[] { pack }, new TypeNode[] { text });
            referenced.DeclarationReferencedFactory = true;
            Require(TryFactorySubst(referenced, refs, context) is BirNewArray { Elems.Value.Length: 2 }, "exact referenced array factory was not consumed");
            Require(TryFactorySubst(Factory("unknown", referenced.Args.Value, referenced.TypeArgs.Value), refs, context) == null,
                "factory selection used the call spelling instead of its identity");
            var sized = Factory("sized", new IBirExpression[] { Number(3) }, new TypeNode[] { integer });
            sized.Ret = new TypeNode.Array(new TypeNode.Nullable(integer));
            Require(TryFactorySubst(sized, refs, context) is BirNewArraySized { Elem.Value: TypeNode.Fqn { Name: "object" } },
                "sized array ignored the selected nullable result element");
            var primitive = (BirNewArray)TryFactorySubst(Factory("primitive-array", new IBirExpression[] {
                new BirNewArray { Elem = integer, Elems = Array.Empty<IBirExpression>() } }), refs, context);
            Require(primitive.Elem.Value == integer && primitive.Elems.Value.Length == 0, "empty primitive vararg lost its element source");
            var forwarded = Factory("array", new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding(), Sty = new TypeNode.Array(integer) } }, new TypeNode[] { integer });
            forwarded.Sty = new TypeNode.Array(any);
            var spread = (BirSpreadConcat)TryFactorySubst(forwarded, refs, context);
            BindSpreadOperands(spread, context, _isValue, refs);
            Require(spread.Elem.Value == any && spread.LogicalSpreadOperands && spread.Parts.Value.Single().E.Value is BirLocal,
                "widened array spread discarded its original vector before logical element access");
            var mixed = new BirSpreadConcat { Elem = any, Parts = new[] {
                new BirSpreadPart { E = Number(1) },
                new BirSpreadPart { Spread = true, E = new BirLocal { Binding = new BirLocalBinding() } },
            } };
            BindSpreadOperands(TransformSpread(mixed), context, _isValue, refs);
            Require(mixed.LogicalSpreadOperands && mixed.Parts.Value[0].E.Value is BirConstant
                && mixed.Parts.Value[1].E.Value is BirLocal, "mixed spread adapted its operands before their ordered evaluation");
            BirSpreadConcat Scalar(OptionalField<BirLocalBinding> binding) => new() { Elem = integer, Parts = new[] {
                new BirSpreadPart { E = new BirLocal { Binding = binding } },
            } };
            var localItem = new BirVariable { Name = "item", Type = any };
            var loop = new BirForArray { Var = "item", Elem = integer };
            var inner = Scalar(loop.Binding);
            var outer = Scalar(localItem.Binding);
            loop.Body = new IBirStatement[] { new BirExpressionStatement { Expr = inner } };
            BindSpreadOperands(new BirBlock { Body = new IBirStatement[] {
                localItem, loop,
                new BirExpressionStatement { Expr = outer },
            } }, context, _isValue, refs);
            Require(inner.Parts.Value[0].E.Value is BirLocal && outer.Parts.Value[0].E.Value is BirCast,
                "scalar spread must use the loop element type only in the loop body");
            Require(CompilerMetadataIntrinsicValue("dotkt.equalityStorage.Set", refs) is BirNewArray {
                Elem.Value: TypeNode.Fqn elementType } && elementType == refs.PlatformTypeNode("System.Type")
                && CompilerMetadataIntrinsicValue("ordinary", refs) == null,
                "compiler metadata intrinsic did not use the authoritative declaration table");

            const string namesake = "kotlin.text.StringBuilder";
            var localOwner = new TypeNode.Fqn(namesake);
            var declaration = new BirClassDefinition { Name = namesake, Kind = "class",
                Ctors = new[] { new BirConstructor { DeclarationId = "local-ctor" } } };
            var allocation = new BirNew { Type = localOwner, Args = Array.Empty<IBirExpression>(),
                ArgTypes = Array.Empty<TypeNode>(), ConstructorDeclarationId = "local-ctor" };
            var consumer = new BirFileDeclaration { FileClass = "Consumer", Types = new IBirTypeDeclaration[] { declaration },
                Methods = new[] { new BirFunctionDeclaration {
                    Body = new IBirStatement[] { new BirExpressionStatement { Expr = allocation } },
                } } };
            refs.SetLocalEmittedTypes(new HashSet<string>(StringComparer.Ordinal) { namesake });
            AliasConstructorDelegationExpansion.Collect([consumer], refs, _isValue, carryForReference: false).Apply(consumer);
            AliasHelperHoist.Apply(consumer, refs, null, new AliasDeclarationTransitions(), _ => { });
            Require(ReferenceEquals(consumer.Types.Value.Single(), declaration)
                && allocation.ConstructorDeclarationId.Value == "local-ctor" && TransformNew(allocation, refs) == null
                && BirTypeLowering.LowerPhysicalType(localOwner, new BirTypeLowering.PhysicalTypeContext(refs), typeArg: false) == localOwner,
                "a referenced alias replaced the selected local declaration or constructor");

            // Explicit producer scope outranks a namesake local classifier, but cannot use another row's alias.
            const string selectedTypeDef = "Fixture.SelectedBuilder";
            var importedOwner = localOwner with { KotlinAssembly = "default-demand" };
            var imported = allocation with { Type = importedOwner };
            metadata.KotlinAbiTypeDefs.Add(selectedTypeDef);
            metadata.AddTypeSpelling(namesake, selectedTypeDef, semantic: true);
            metadata.PhysicalTypeKinds[selectedTypeDef] = "class";
            Require(TransformNew(imported, refs) == null, "a scoped TypeDef without an alias used the global alias table");
            metadata.AliasesByTypeDef[selectedTypeDef] = new("System.Text.StringBuilder");
            imported.ConstructorNativeKey = TerminalAliasConstructorKey(refs, imported, currentFrames: false);
            Require(TransformNew(imported, refs) is BirNewClr { Type.Value: TypeNode.Fqn { Name: "System.Text.StringBuilder" } physicalOwner }
                && physicalOwner.Assembly == builderAssembly.GetName().Name,
                "the explicitly selected alias was lost in the presence of a local namesake");
        }
        finally { _localFactories = previousFactories; _isValue = previousOracle; refs.Dispose(); }
        Console.WriteLine("[typed member factories] self-test OK (selected IDs, frames, mapped evaluation, storage and spread)");
    }
}
