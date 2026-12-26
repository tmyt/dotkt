using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class GenericArrayStorageLowering
{
    static void SelectedSlotsSelfTest()
    {
        static void Expect(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Array slots: " + message); }
        using var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location]);
        var arrayType = refs.ArrayStorageType;
        var objectType = new TypeNode.Fqn("System.Object");
        var intType = new TypeNode.Fqn("System.Int32");
        var source = new BirParameter { Name = "item", Type = arrayType };
        var outer = new BirForArray { Array = new BirLocal { Binding = source.Binding, Sty = arrayType },
            Var = "item", Elem = arrayType };
        var inner = new BirForArray { Array = new BirLocal { Binding = outer.Binding, Sty = arrayType },
            Var = "item", Elem = objectType };
        var selectedUse = new BirLocal { Binding = inner.Binding, Sty = objectType };
        inner.Body = new IBirStatement[] { new BirExpressionStatement { Expr = selectedUse } };
        var loweredInner = (BirBlock)TypedGenericArrayStorageLowering.LowerOperation(inner, refs);
        outer.Body = new IBirStatement[] { loweredInner };
        var loweredOuter = (BirBlock)TypedGenericArrayStorageLowering.LowerOperation(outer, refs);
        var capturedOuter = (BirVariable)loweredOuter.Body.Value[0];
        var capturedInner = (BirVariable)loweredInner.Body.Value[0];
        var outerLoop = (BirFor)loweredOuter.Body.Value[2];
        var innerLoop = (BirFor)loweredInner.Body.Value[2];
        Expect(capturedOuter.Binding.Value != capturedInner.Binding.Value
            && ((BirLocal)capturedOuter.Init.Value).Binding.Value == source.Binding.Value
            && ((BirLocal)capturedInner.Init.Value).Binding.Value == outer.Binding.Value
            && ((BirVariable)outerLoop.Body.Value[0]).Binding.Value == outer.Binding.Value
            && ((BirVariable)innerLoop.Body.Value[0]).Binding.Value == inner.Binding.Value
            && outer.Binding.Value != inner.Binding.Value
            && ReferenceEquals(outerLoop.Body.Value[1], loweredInner)
            && ReferenceEquals(innerLoop.Body.Value[1], inner.Body.Value[0]),
            "nested loops did not preserve their selected sources and element declarations");
        var receiver = new BirCallStatic { Method = "receiverEffect", Ret = arrayType };
        var index = new BirCallStatic { Method = "indexEffect", Ret = intType };
        var value = new BirCallStatic { Method = "valueEffect", Ret = objectType };
        var store = new BirArraySet { Array = receiver, Index = index, Value = value };
        var loweredStore = (BirCallStatic)TypedGenericArrayStorageLowering.LowerOperation(store, refs, arrayType);
        Expect(ReferenceEquals(loweredStore.Args.Value[0], receiver)
            && ReferenceEquals(loweredStore.Args.Value[1], index)
            && ReferenceEquals(loweredStore.Args.Value[2], value), "store receiver/index/value evaluation order changed");
        EntryPointSelectedSlotsSelfTest(refs);
        TypedGenericArrayStorageLowering.SelfTest(refs);
    }

    static void EntryPointSelectedSlotsSelfTest(ReferenceMetadataIndex refs)
    {
        BirFileDeclaration File(string fileClass)
        {
            var source = new BirParameter { Name = "item", Type = refs.ArrayStorageType };
            var loop = new BirForArray {
                Array = new BirLocal { Binding = source.Binding, Sty = refs.ArrayStorageType },
                Var = "item", Elem = new TypeNode.Fqn("System.Object"), Body = Array.Empty<IBirStatement>(),
            };
            return new BirFileDeclaration { FileClass = fileClass, Types = Array.Empty<IBirTypeDeclaration>(),
                Methods = new[] { new BirFunctionDeclaration { Name = "probe", Ret = new TypeNode.Fqn("void"),
                    Params = new[] { source }, Body = new IBirStatement[] { loop } } } };
        }
        foreach (var physical in new[] { false, true })
        {
            var sources = new[] { File("FirstArrayFile"), File("SecondArrayFile") };
            if (physical)
                TypedPhysicalValueCoercion.ApplyAll(null, new PhysicalDelegateDeclarations(), null, sources,
                    () => throw new InvalidOperationException("Unexpected array Unit conversion"),
                    type => type.Name == "System.Int32", references: refs);
            else
            {
                var values = GenericRepresentationPolicy.CreateSource(sources, refs.Vocabulary.Aliases, refs);
                var declarations = FBoundStarProjectionErasure.PrepareCurrentDeclarations(sources, values, out var preparation);
                var proofs = FBoundStarProjectionErasure.PrepareNativeProofs(declarations, refs, values);
                var surface = FBoundStarProjectionErasure.PrepareCarrierSurface(preparation, proofs, refs, values);
                var realization = new FBoundStarProjectionErasure.CarrierRealizationContext(surface,
                    FBoundStarProjectionErasure.CarrierProjectionContext.ForSource(surface.Demand, refs), refs);
                FBoundStarProjectionErasure.RealizeCarriersSource(sources, realization,
                    Array.Empty<SharedSyntheticSynthesis.CellStorage>(), (_, _) => null, (_, _) => { });
            }
            var storage = new HashSet<BirLocalBinding>();
            foreach (var file in sources)
            {
                var method = file.Methods.Value.Single();
                var body = ((BirBlock)method.Body.Value.Single()).Body.Value;
                if (body[0] is not BirVariable { Init.Value: BirLocal input } array
                    || input.Binding.Value != method.Params.Value.Single().Binding.Value || !storage.Add(array.Binding.Value))
                    throw new InvalidOperationException("Array entry point lost the selected receiver or reused another body's storage: "
                        + (physical ? "physical coercion" : "FBound"));
            }
        }
    }
}
