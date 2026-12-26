using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinMapStorageSynthesis
{
    static void AppendNativeFacesSource(ReferenceMetadataIndex refs, Func<TypeNode, TypeNode> projectReferencedValueType, bool declarationOnly,
        TypeNode pair, List<BirFunctionDeclaration> methods, MapSlotCall slotCall)
    {
        BirCallStatic RawHelper(string name, TypeNode ret, TypeNode[] arguments,
            TypeNode[] signature, params IBirExpression[] operands) =>
            SourceHelperOn(refs, projectReferencedValueType, "kotlin.collections.ClrAuthoredMapNativeFacesKt", name, ret, arguments, signature, operands);
        BirConstant Null() => new() { Type = SourceType(Any), Value = new BirLiteral.NullLiteral() };
        BirConditional Accept(TypeNode type, BirParameter input) => SourceCondition(
            SourceBinary("==", SourceLocal(input), Null()),
            SourceBinary("==", SourceCast(Any, new BirDefaultValue { Type = SourceType(type) }), Null()),
            SourceIs(type, SourceLocal(input)));
        BirIsInstance Mutable() => SourceIs(F(KotlinCollectionSlotSynthesis.MutableMapSlots), SourceSelf());
        BirCallInstance Contains(BirParameter input) => slotCall("dotktMapContainsKey", Bool, SourceCast(Any, SourceLocal(input)));
        BirCallInstance Get(BirParameter input) => slotCall("dotktMapGet", Any, SourceCast(Any, SourceLocal(input)));
        void Define(TypeNode owner, string member, TypeNode ret, BirParameter[] parameters, Func<BirParameter[], IBirStatement[]> body) =>
            methods.Add(SourceMethod(refs, owner, member, ret, parameters, declarationOnly
                ? new IBirStatement[] { SourceThrow(refs, "System.NotSupportedException") } : body(parameters)));
        BirCallStatic Helper(string name, TypeNode ret, params IBirExpression[] args) => SourceHelper(refs, projectReferencedValueType, name, ret,
            Array.Empty<TypeNode>(), new[] { (TypeNode)new TypeNode.Fqn("kotlin.Any") }
                .Concat(args.Select(_ => (TypeNode)new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")))).ToArray(),
            new[] { (IBirExpression)SourceSelf() }.Concat(args).ToArray());
        var readOnly = Platform(refs, "System.Collections.Generic.IReadOnlyDictionary", K, V);
        Define(readOnly, "get_Item", V, new[] { SourceParameter("key", K) }, p => new IBirStatement[] {
            SourceIf(Contains(p[0]), SourceReturn(SourceCast(V, Get(p[0])))), SourceThrow(refs, "System.Collections.Generic.KeyNotFoundException") });
        Define(readOnly, "ContainsKey", Bool, new[] { SourceParameter("key", K) }, p => new IBirStatement[] { SourceReturn(Contains(p[0])) });
        BirExpressionStatement Store(BirParameter target, IBirExpression value) => SourceExpr(new BirByRefStore {
            Ptr = SourceLocal(target), Elem = SourceType(V), Value = OptionalField<IBirExpression>.Of(value),
        });
        Define(readOnly, "TryGetValue", Bool, new[] { SourceParameter("key", K), SourceParameter("value", new TypeNode.ByRef(V)) },
            p => new IBirStatement[] { SourceIf(Contains(p[0]), Store(p[1], SourceCast(V, Get(p[0]))), SourceReturn(SourceBool(true))),
                Store(p[1], new BirDefaultValue { Type = SourceType(V) }), SourceReturn(SourceBool(false)) });
        Define(Platform(refs, "System.Collections.Generic.IReadOnlyCollection", pair), "get_Count", Int,
            Array.Empty<BirParameter>(), _ => new IBirStatement[] { SourceReturn(slotCall("dotktMapSize", Int)) });
        foreach (var (member, slot, element) in new[] { ("get_Keys", "dotktMapKeys", K), ("get_Values", "dotktMapValues", V) })
            Define(readOnly, member, Platform(refs, Enumerable, element), Array.Empty<BirParameter>(), _ => new IBirStatement[] {
                SourceReturn(SourceCast(Platform(refs, Enumerable, element), SourceHelper(refs, projectReferencedValueType, "clrAuthoredMapCollection", Any, new[] { element },
                    new TypeNode[] { new TypeNode.Fqn("kotlin.Any") }, slotCall(slot, Any)))) });

        var raw = Platform(refs, "System.Collections.IDictionary");
        var collection = Platform(refs, "System.Collections.ICollection");
        BirParameter[] Key() => new[] { SourceParameter("key", Any) };
        Define(raw, "Contains", Bool, Key(), p => new IBirStatement[] {
            SourceIf(Accept(K, p[0]), SourceReturn(Contains(p[0]))), SourceReturn(SourceBool(false)) });
        Define(raw, "get_Item", Any, Key(), p => new IBirStatement[] {
            SourceIf(Accept(K, p[0]), SourceIf(Contains(p[0]), SourceReturn(Get(p[0])))), SourceReturn(Null()) });
        foreach (var (member, helper) in new[] { ("set_Item", "clrAuthoredMapSet"), ("Add", "clrAuthoredMapAdd") })
            Define(raw, member, Void, new[] { SourceParameter("key", Any), SourceParameter("value", Any) }, p => new IBirStatement[] {
                SourceIf(SourceNot(Accept(K, p[0])), SourceThrow(refs, "System.ArgumentException")),
                SourceIf(SourceNot(Accept(V, p[1])), SourceThrow(refs, "System.ArgumentException")),
                SourceExpr(Helper(helper, Void, SourceLocal(p[0]), SourceLocal(p[1]))) });
        Define(raw, "Remove", Void, Key(), p => new IBirStatement[] {
            SourceExpr(Helper("clrAuthoredMapCheckMutable", Void)),
            SourceIf(Accept(K, p[0]), SourceExpr(Helper("clrAuthoredMapRemove", Bool, SourceLocal(p[0])))) });
        Define(raw, "Clear", Void, Array.Empty<BirParameter>(), _ => new IBirStatement[] { SourceExpr(Helper("clrAuthoredMapClear", Void)) });
        foreach (var member in new[] { "get_IsReadOnly", "get_IsFixedSize" })
            Define(raw, member, Bool, Array.Empty<BirParameter>(), _ => new IBirStatement[] { SourceReturn(SourceNot(Mutable())) });
        Define(collection, "get_Count", Int, Array.Empty<BirParameter>(), _ => new IBirStatement[] { SourceReturn(slotCall("dotktMapSize", Int)) });
        Define(collection, "get_IsSynchronized", Bool, Array.Empty<BirParameter>(), _ => new IBirStatement[] { SourceReturn(SourceBool(false)) });
        Define(collection, "get_SyncRoot", Any, Array.Empty<BirParameter>(), _ => new IBirStatement[] { SourceReturn(SourceSelf()) });
        foreach (var (member, slot, element) in new[] { ("get_Keys", "dotktMapKeys", K), ("get_Values", "dotktMapValues", V) })
            Define(raw, member, collection, Array.Empty<BirParameter>(), _ => new IBirStatement[] {
                SourceReturn(SourceCast(collection, RawHelper("clrAuthoredRawCollection", Any, Array.Empty<TypeNode>(),
                    new TypeNode[] { new TypeNode.Fqn("kotlin.Any"), new TypeNode.Fqn("kotlin.Any"), new TypeNode.Fqn("kotlin.Any") },
                    slotCall(slot, Any), SourceSelf(), new BirClassReference { Type = SourceType(element) }))) });
        var rawIterator = Platform(refs, "System.Collections.IDictionaryEnumerator");
        Define(raw, "GetEnumerator", rawIterator, Array.Empty<BirParameter>(), _ => new IBirStatement[] {
            SourceReturn(SourceCast(rawIterator, RawHelper("clrAuthoredMapRawEnumerator", Any,
                Array.Empty<TypeNode>(), new TypeNode[] { new TypeNode.Fqn("kotlin.Any") }, SourceSelf()))) });
        Define(collection, "CopyTo", Void, new[] { SourceParameter("array", refs.ArrayStorageType), SourceParameter("index", Int) },
            p => new IBirStatement[] { SourceExpr(RawHelper("clrAuthoredMapRawCopy", Void, new[] { K, V },
                new TypeNode[] { new TypeNode.Fqn("kotlin.Any"), new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")),
                    new TypeNode.Fqn("kotlin.Int"), new TypeNode.Fqn("kotlin.Any") },
                SourceSelf(), SourceCast(Any, SourceLocal(p[0])), SourceLocal(p[1]), new BirClassReference { Type = SourceType(pair) })) });
    }
}
