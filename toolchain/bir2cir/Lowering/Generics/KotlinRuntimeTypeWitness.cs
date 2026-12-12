using System;
using System.Linq;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A generic value's storage type is not its Kotlin runtime classifier: Int? can be stored as Object.
// Keep the classifier beside the existing nullability/nominal flags in one declaration-owned ABI value.
static partial class KotlinRuntimeTypeWitness
{
    internal const string OperandKey = "kotlinRuntimeTypeWitness";
    internal const string ClassifierKey = "kotlinClassifierRef";
    internal const string PredicateKey = "kotlinClassifierPredicate";
    internal static TypeNode PredicateType => new TypeNode.Fn(false, new TypeNode.Fqn("System.Object"),
        new TypeNode[] { new TypeNode.Fqn("System.Object") }, Clr: "System.Func");
    internal static ValueRepresentationLowering ValueRepresentations { get; set; }
    internal static TypeNode Type => new TypeNode.Fqn("System.ValueTuple", new TypeNode[] {
        new TypeNode.Fqn("System.Int32"), new TypeNode.Fqn("System.Type"), PredicateType, new TypeNode.Fqn("System.Object"),
    });
    internal static JsonNode TypeJsonNode() => TypeJson.Write(Type);

    internal static IBirExpression FlagsValue(IBirExpression witness, ReferenceMetadataIndex refs) =>
        FieldValue(witness, 0, new TypeNode.Fqn("System.Int32"), refs);
    internal static IBirExpression ClassifierValue(IBirExpression witness, ReferenceMetadataIndex refs) =>
        FieldValue(witness, 1, new TypeNode.Fqn("System.Type"), refs);
    internal static IBirExpression PredicateValue(IBirExpression witness, ReferenceMetadataIndex refs) =>
        FieldValue(witness, 2, PredicateType, refs);
    internal static IBirExpression ReflectedValue(IBirExpression witness, ReferenceMetadataIndex refs) =>
        FieldValue(witness, 3, new TypeNode.Fqn("System.Object"), refs);
    static IBirExpression FieldValue(IBirExpression witness, int index, TypeNode result, ReferenceMetadataIndex refs)
    {
        // These constructors are compiler-authored witnesses. Reading scalar facts must
        // not allocate the unused KType, even when the same method reflects elsewhere.
        if (witness is BirNew tuple)
            return (IBirExpression)((BirGraphValue)tuple.Args.Value[index]).DeepClone();
        var selected = BirMemberReference.FromPhysical(refs.CompilerValueTupleField((TypeNode.Fqn)Type, index));
        var read = new BirFieldGet {
            Name = selected.Name, Type = result, Sty = BirGraphValue.CopyType(result),
            Recv = OptionalField<IBirExpression>.Of((IBirExpression)((BirGraphValue)witness).DeepClone()),
        };
        ClrMemberResolution.StampSelectedField(read, ClrMemberResolution.ExactDeclaringOwner(selected), selected);
        return read;
    }

    internal static BirNew CreateValue(ReferenceMetadataIndex refs, IBirExpression flags, IBirExpression classifier, IBirExpression predicate,
        IBirExpression reflected = null) => new() {
        Type = Type, Args = new[] { flags, classifier, predicate, reflected ?? new BirConstant { Type = new TypeNode.Fqn("System.Object"), Value = new BirLiteral.NullLiteral() } },
        ArgTypes = ((TypeNode.Fqn)Type).Args,
        ConstructorNativeKey = refs.CompilerValueTupleConstructorKey(((TypeNode.Fqn)Type).Args.Length),
    };

    internal static IBirExpression KnownValue(TypeNode type, ValueRepresentationLowering values, ReferenceMetadataIndex refs,
        IBirExpression reflected = null) => CreateValue(refs,
        KotlinTypeWitness.ConstantValue(KotlinTypeWitness.Flags(type)),
        new BirClassReference { Type = BirGraphValue.CopyType(values?.ClassifierType(type) ?? type), KotlinClassifierRef = true },
        values?.PredicateValue(type) ?? new BirConstant { Type = PredicateType, Value = new BirLiteral.NullLiteral() },
        reflected ?? (ReflectedKotlinType.CollectionLiteral(type) is { } token ? new BirClassReference { Type = token } : null));

    internal static IBirExpression NullableValue(IBirExpression witness, ReferenceMetadataIndex refs, SourceHelperBinder reflected = null)
    {
        // An in-place construction is owned here. Move its arguments rather than
        // evaluating the entire reflection descriptor once for every tuple field.
        var items = (witness as BirNew)?.Args.OrDefault();
        var shape = items?[3] ?? ReflectedValue(witness, refs);
        return CreateValue(refs, KotlinTypeWitness.BinaryValue("|", items?[0] ?? FlagsValue(witness, refs), KotlinTypeWitness.ConstantValue(1)),
            items?[1] ?? ClassifierValue(witness, refs), items?[2] ?? PredicateValue(witness, refs),
            reflected == null ? shape : ReflectedKotlinType.MarkNullable(shape, true, reflected));
    }

}
