using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinRuntimeTypeWitness
{
    internal static void LowerOperations(BirFileDeclaration root, ReferenceMetadataIndex refs, ValueTypeOracle isValue)
    {
        // Open components use the existing erased-bound check. Only concrete
        // value components and reified components can alias enum storage.
        bool CheckArray(TypeNode type, bool reified) => type switch {
            TypeNode.Fqn primitive => BirTypeLowering.PrimitiveArrayElement(primitive) != null,
            TypeNode.Array { Elem: TypeNode.Tv } => reified,
            TypeNode.Array { Elem: TypeNode.Fqn leaf } => isValue(leaf) || CheckArray(leaf, reified),
            TypeNode.Array { Elem: TypeNode.Array nested } => CheckArray(nested, reified),
            _ => false,
        };
        RewriteClassifierOperations(root, operation => {
            var source = operation.Type.OrDefault();
            var target = source;
            while (target is TypeNode.Nullable or TypeNode.Oblivious)
                target = target is TypeNode.Nullable n ? n.Of : ((TypeNode.Oblivious)target).Of;
            if (refs.UnsignedView(target) is { } view && operation.Operand.HasValue)
            {
                var exact = operation.Node is BirCast cast && cast._exactBridgeCast.OrDefault()
                    || operation.Node is BirIsInstance { ExactDispatchOwner: true };
                return exact ? operation.Node : LowerUnsignedArray(operation, source, view, refs);
            }
            if (!operation.Classifier.HasValue && !CheckArray(target, operation.IsTest || operation.Reified.OrDefault()))
                return operation.Node;
            var input = new BirVariable { Type = NullableAny,
                Init = operation.Operand.HasValue ? OptionalField<IBirExpression>.Of(CopyExpression(operation.Operand.Value)) : OptionalField<IBirExpression>.Null };
            BirLocal Local() => new() { Binding = input.Binding, Sty = BirGraphValue.CopyType(NullableAny) };
            BirNativeInstance NativeCall(string owner, string method, IBirExpression receiver,
                string[] parameters, params IBirExpression[] arguments)
                => ClrMemberResolution.PlanArrayStorageCall(null, refs, method, parameters, owner, false)
                    .Instance(CopyExpression(receiver), arguments) with { Dispatch = "callvirt", Sty = default };
            var typeType = refs.PlatformTypeNode("System.Type");
            IBirExpression ComponentsAgree(IBirExpression expected) =>
                ForeignStarProjectionBinding.SourceCall("arrayEnumComponentsAgree", [typeType, typeType], Boolean,
                    NativeCall("System.Object", "GetType", Local(), []), CopyExpression(expected));
            var dynamicTarget = operation.Classifier.HasValue;
            var predicate = dynamicTarget ? CopyExpression(operation.Predicate.Value) : null;
            var dynamicFlags = dynamicTarget ? CopyExpression(operation.Flags.Value) : null;
            BirConditional RuntimeMatches()
            {
                var classifier = CopyExpression(operation.Classifier.Value);
                var flags = CopyExpression(dynamicFlags);
                operation.Classifier = default;
                operation.Predicate = default;
                var instance = Choose(NativeCall("System.Type", "IsInstanceOfType", classifier, ["System.Object"], Local()),
                    Choose(NativeCall("System.Type", "get_IsArray", classifier, []),
                        ComponentsAgree(classifier), BoolValue(true), Boolean),
                    ForeignStarProjectionBinding.ReflectionCall(TypedGenericArrayStorageLowering.RuntimeOwner,
                        "matchesLogicalText", [new TypeNode.Fqn("System.Object"), typeType],
                        Boolean, Local(), CopyExpression(classifier)), Boolean);
                // An opaque foreign construction uses its open definition, not
                // Object or G<Object>. Raw membership owns that token's view test.
                var test = Choose(NativeCall("System.Type", "get_IsGenericTypeDefinition", classifier, []),
                    ForeignStarProjectionBinding.SourceCall("starProjectionHasView", [typeType, typeType], Boolean,
                        NativeCall("System.Object", "GetType", Local(), []), CopyExpression(classifier)),
                    instance, Boolean);
                return Choose(KotlinTypeWitness.BinaryValue("===", Local(), NullValue()), BoolValue(true),
                    Choose(KotlinTypeWitness.BinaryValue("!=", KotlinTypeWitness.BinaryValue("&", CopyExpression(flags), KotlinTypeWitness.ConstantValue(-2)),
                            KotlinTypeWitness.ConstantValue(0)), BoolValue(true),
                        Choose(KotlinTypeWitness.BinaryValue("===", CopyExpression(predicate), NullValue()), test,
                            Choose(new BirCast { Type = Boolean, E = new BirDelegateInvoke {
                                    FuncType = new TypeNode.Fn(false, new TypeNode.Fqn("System.Object"), new TypeNode[] { new TypeNode.Fqn("System.Object") }),
                                    Recv = OptionalField<IBirExpression>.Of(CopyExpression(predicate)), Args = new IBirExpression[] { Local() } } },
                                (IBirExpression)test.DeepClone(), BoolValue(false), Boolean), Boolean)));
            }
            var matches = dynamicTarget ? RuntimeMatches() : Choose(
                new BirIsInstance { Type = refs.ArrayStorageType, E = Local() },
                ComponentsAgree(new BirClassReference { Type = BirGraphValue.CopyType(target), KotlinClassifierRef = true }), BoolValue(true), Boolean);
            var statements = new List<IBirStatement> { input };
            var physical = operation.CopyWithOperand(Local());
            IBirExpression result;
            if (operation.IsCast)
            {
                var castMatches = matches;
                if (dynamicTarget)
                {
                    // A semantic predicate cannot permit an impossible physical
                    // array cast. The original operation still owns null rejection.
                    var semanticMatches = Choose(matches,
                        Choose(KotlinTypeWitness.BinaryValue("===", Local(), NullValue()), BoolValue(true), physical.CastTest(Local()), Boolean),
                        BoolValue(false), Boolean);
                    // Without a predicate retain the matches-only preguard: the
                    // collection cast, not its is-test, owns membership exceptions.
                    castMatches = Choose(KotlinTypeWitness.BinaryValue("===", CopyExpression(predicate), NullValue()),
                        (IBirExpression)matches.DeepClone(), semanticMatches, Boolean);
                }
                statements.Add(new BirIf { Branches = new[] { new BirBranch {
                    Cond = new BirUnaryOperation { Op = "!", E = castMatches }, Body = new IBirStatement[] {
                        new BirThrow { Value = ClrMemberResolution.RuntimeConstruction(refs, "kotlin.ClassCastException",
                            Array.Empty<TypeNode>(), Array.Empty<IBirExpression>()) },
                    } } } });
                result = (IBirExpression)physical.Node;
            }
            // A reified safe cast returns boxed T; a direct safe cast retains its array type.
            else result = Choose(matches, (IBirExpression)physical.Node, operation.IsTest ? BoolValue(false) : NullValue(),
                operation.IsTest ? Boolean : dynamicTarget ? new TypeNode.Fqn("object") : new TypeNode.Nullable(target));
            if (dynamicTarget && (refs.CompileStdlibName != null || refs.OwnsStdlibRuntimeDeclaration(BirTypeLowering.WideFunction)))
            {
                // Only the declaration-owned witness selects an arity. A raw
                // isinst/cast on IFunctionN would conflate all arities and miss
                // nominal owners, whose callable view is a different object.
                var resultType = operation.IsTest ? Boolean : operation.IsCast ? source : NullableAny;
                var wide = LowerWideWitness(operation, Local(), CopyExpression(dynamicFlags), resultType, refs);
                result = Choose(KotlinTypeWitness.HasWideFunctionArity(dynamicFlags), wide, result, resultType);
            }
            return new BirValueBlock { Stmts = statements.ToArray(), Result = OptionalField<IBirExpression>.Of(result) };
        });
    }

    static IBirExpression LowerWideWitness(ClassifierOperation operation, IBirExpression operand, IBirExpression flags,
        TypeNode resultType, ReferenceMetadataIndex refs)
    {
        var carrier = refs.CompilerRuntimePhysicalDeclaration(BirTypeLowering.WideFunction);
        var view = FunctionValueRepresentation.WideFunctionViewCall(CopyExpression(operand),
            KotlinTypeWitness.WideFunctionArity(CopyExpression(flags)), refs,
            KotlinTypeWitness.RequiresCallableReference(CopyExpression(flags)));
        var originalNull = KotlinTypeWitness.BinaryValue("===", operand, NullValue());
        var allowsNull = KotlinTypeWitness.AllowsNullValue(flags);
        if (operation.IsTest)
            return Choose(originalNull, allowsNull, KotlinTypeWitness.BinaryValue("!=", view, NullValue()), Boolean);

        // A safe cast's null result and an accepted null input both produce the
        // same null. A checked cast distinguishes the two before entering T.
        if (!operation.IsCast)
            return new BirCast { Type = resultType, E = view, BoxPhysical = true };

        var selected = new BirVariable { Type = carrier, Init = view };
        BirLocal Read() => new() { Binding = selected.Binding, Sty = carrier };
        BirIf FailWhen(IBirExpression condition, string exception) => new() {
            Branches = new[] { new BirBranch { Cond = OptionalField<IBirExpression>.Of(condition), Body = new IBirStatement[] {
                new BirThrow { Value = ClrMemberResolution.RuntimeConstruction(refs, exception, [], []) },
            } } },
        };
        var failNull = FailWhen(Choose(CopyExpression(originalNull),
            new BirUnaryOperation { Op = "!", E = OptionalField<IBirExpression>.Of(allowsNull) }, BoolValue(false), Boolean),
            "kotlin.NullPointerException");
        var failCast = FailWhen(Choose(originalNull, BoolValue(false),
            KotlinTypeWitness.BinaryValue("===", Read(), NullValue()), Boolean), "kotlin.ClassCastException");
        return new BirValueBlock { Type = resultType, Stmts = new IBirStatement[] { selected, failNull, failCast },
            Result = new BirCast { Type = resultType, E = Read(), BoxPhysical = true } };
    }

    static BirValueBlock LowerUnsignedArray(ClassifierOperation operation, TypeNode source,
        UnsignedArrayView view, ReferenceMetadataIndex refs)
    {
        // The operand crosses an ordinary Kotlin object slot. A typed view
        // becomes its nominal carrier, whereas unrelated CLR vectors stay raw.
        var input = new BirVariable { Type = NullableAny, Init = operation.Operand };
        var carrier = refs.UnsignedCarrier(view, referenceBuild: false);
        var nullable = source is TypeNode.Nullable;
        BirLocal Read() => new() { Binding = input.Binding, Sty = NullableAny };
        BirIsInstance Test(bool admitsNull) => new() {
            Type = carrier, E = Read(), NullMatches = admitsNull ? OptionalField<bool>.Of(true) : default,
        };
        IBirExpression Native() =>
            UnsignedArrayViewLowering.NativeValue(view, new BirCast { Type = carrier, E = Read() });

        BirIf ThrowWhen(IBirExpression condition, string exception) => new() {
            Branches = new[] { new BirBranch { Cond = OptionalField<IBirExpression>.Of(condition), Body = new IBirStatement[] { new BirThrow {
                Value = ClrMemberResolution.RuntimeConstruction(refs, exception, [], []),
            } } } },
        };
        IBirExpression IsNull() => new BirObjectEquals { Lhs = Read(), Rhs = NullValue() };
        var statements = new List<IBirStatement> { input };
        var resultType = operation.IsTest ? Boolean
            : operation.IsCast || nullable ? source : new TypeNode.Nullable(source);
        IBirExpression result;
        if (operation.IsCast)
        {
            if (!nullable) statements.Add(ThrowWhen(IsNull(), "kotlin.NullPointerException"));
            statements.Add(ThrowWhen(new BirUnaryOperation { Op = "!", E = Test(nullable) }, "kotlin.ClassCastException"));
            result = nullable ? Choose(IsNull(), NullValue(), Native(), resultType) : Native();
        }
        else if (operation.IsTest)
            result = Test(nullable || ((BirIsInstance)operation.Node).NullMatches.OrDefault());
        else
            result = Choose(Test(false), Native(), NullValue(), resultType);
        return new BirValueBlock { Type = resultType, Stmts = statements.ToArray(), Result = OptionalField<IBirExpression>.Of(result) };
    }
}
