using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinRuntimeTypeWitness
{
    internal static void LowerOperations(BirFileDeclaration root, ReferenceMetadataIndex refs)
    {
        var names = ClassifierNames(root);
        var next = 0;
        RewriteClassifierOperations(root, operation => {
            var target = operation.Type.OrDefault();
            while (target is TypeNode.Nullable or TypeNode.Oblivious)
                target = target is TypeNode.Nullable n ? n.Of : ((TypeNode.Oblivious)target).Of;
            if (!operation.Classifier.HasValue && !(target is TypeNode.Fqn named
                    && BirTypeLowering.PrimitiveArrayElement(named) != null)) return operation.Node;
            string name;
            do name = "dotkt$runtimeClassifier$value$" + next++; while (!names.Add(name));
            BirLocal Local() => new() { Name = name, Sty = BirGraphValue.CopyType(NullableAny) };
            BirNativeInstance NativeCall(string owner, string method, IBirExpression receiver,
                string[] parameters, params IBirExpression[] arguments)
                => ClrMemberResolution.PlanArrayStorageCall(null, refs, method, parameters, owner, false)
                    .Instance(CopyExpression(receiver), arguments) with { Dispatch = "callvirt", Sty = default };
            // The CLR lets E[] pass an isinst for its underlying primitive array.
            // Kotlin keeps enum elements distinct. Signed/unsigned storage views
            // still use the physical operation to decide their compatibility.
            IBirExpression PrimitiveElements(IBirExpression type) =>
                NativeCall("System.Type", "get_IsPrimitive",
                    NativeCall("System.Type", "GetElementType", type, []), []);
            BirConditional AcceptPrimitiveArray() => Choose(
                new BirIsInstance { Type = refs.ArrayStorageType, E = Local() },
                PrimitiveElements(NativeCall("System.Object", "GetType", Local(), [])), BoolValue(true), Boolean);
            var dynamicTarget = operation.Classifier.HasValue;
            var predicate = dynamicTarget ? CopyExpression(operation.Predicate.Value) : null;
            BirConditional RuntimeMatches()
            {
                var classifier = CopyExpression(operation.Classifier.Value);
                var flags = CopyExpression(operation.Flags.Value);
                operation.Classifier = default;
                operation.Predicate = default;
                var typeType = refs.PlatformTypeNode("System.Type");
                var primitiveTarget = Choose(NativeCall("System.Type", "get_IsArray", classifier, []),
                    PrimitiveElements(classifier), BoolValue(false), Boolean);
                var instance = Choose(NativeCall("System.Type", "IsInstanceOfType", classifier, ["System.Object"], Local()),
                    Choose(primitiveTarget, AcceptPrimitiveArray(), BoolValue(true), Boolean), BoolValue(false), Boolean);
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
            var matches = dynamicTarget ? RuntimeMatches() : AcceptPrimitiveArray();
            var statements = new List<IBirStatement> { new BirVariable { Name = name, Type = NullableAny,
                Init = operation.Operand.HasValue ? OptionalField<IBirExpression>.Of(CopyExpression(operation.Operand.Value)) : OptionalField<IBirExpression>.Null } };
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
            return new BirValueBlock { Stmts = statements.ToArray(), Result = OptionalField<IBirExpression>.Of(result) };
        });
    }
}
