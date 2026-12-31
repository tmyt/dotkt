using System;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A generic value's storage type is not its Kotlin runtime classifier: Int? can be stored as Object.
// Keep the classifier beside the existing nullability/nominal flags in one declaration-owned ABI value.
static partial class KotlinRuntimeTypeWitness
{
    internal static TypeNode PredicateType => new TypeNode.Fn(false, new TypeNode.Fqn("System.Object"),
        new TypeNode[] { new TypeNode.Fqn("System.Object") }, Clr: "System.Func");
    internal static ValueRepresentationLowering ValueRepresentations { get; set; }
    internal static TypeNode.Fqn StorageType(ReferenceMetadataIndex refs) =>
        refs.PlatformTypeNode("System.ValueTuple`4", [
            new TypeNode.Fqn("System.Int32"), refs.PlatformTypeNode("System.Type"), PredicateType, new TypeNode.Fqn("System.Object"),
        ]);

    internal static IBirExpression FlagsValue(IBirExpression witness, ReferenceMetadataIndex refs) =>
        FieldValue(witness, 0, new TypeNode.Fqn("System.Int32"), refs);
    internal static IBirExpression ClassifierValue(IBirExpression witness, ReferenceMetadataIndex refs) =>
        FieldValue(witness, 1, refs.PlatformTypeNode("System.Type"), refs);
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
        var selected = BirMemberReference.FromPhysical(refs.CompilerValueTupleField(StorageType(refs), index));
        var read = new BirFieldGet {
            Name = selected.Name, Type = result, Sty = BirGraphValue.CopyType(result),
            Recv = OptionalField<IBirExpression>.Of((IBirExpression)((BirGraphValue)witness).DeepClone()),
        };
        ClrMemberResolution.StampSelectedField(read, ClrMemberResolution.ExactDeclaringOwner(selected), selected);
        return read;
    }

    internal static BirNew CreateValue(ReferenceMetadataIndex refs, IBirExpression flags, IBirExpression classifier, IBirExpression predicate,
        IBirExpression reflected = null)
    {
        var type = StorageType(refs);
        return new() {
            Type = type, Args = new[] { flags, classifier, predicate, reflected ?? new BirConstant { Type = new TypeNode.Fqn("System.Object"), Value = new BirLiteral.NullLiteral() } },
            ArgTypes = type.Args,
            ConstructorNativeKey = refs.CompilerValueTupleConstructorKey(type),
        };
    }

    // This is a CLR invocation, not a Kotlin call-site substitution. Keep
    // the closed runtime classifier separate from the declaration used by
    // KType, and always supply enough evidence for a replacement body.
    internal static IBirExpression ClrArgument(TypeNode argument, ReferenceMetadataIndex refs, TypeNode reflectedType)
    {
        var type = ClrMemberResolution.CoreOwner(refs, "System.Type");
        IBirExpression Read(string member, TypeNode result) => LocalRuntimeStaticCalls.Call(
            "DotKt.Runtime.CompilerServices.ReflectedTypeRuntimeKt", member, result, [type], null,
            new BirClassReference { Type = argument });
        return CreateValue(refs, Read("clrReifiedFlags", ClrMemberResolution.CoreOwner(refs, "System.Int32")),
            Read("clrReifiedClassifier", type),
            new BirConstant { Type = PredicateType, Value = new BirLiteral.NullLiteral() },
            Read("clrReifiedType", reflectedType));
    }

    internal static IBirExpression KnownValue(TypeNode type, ValueRepresentationLowering values, ReferenceMetadataIndex refs,
        IBirExpression reflected = null)
    {
        // A nullable value slot can use Nullable<V>, but its shared Kotlin
        // classifier (for both literals and tests) is still the classifier of V.
        var core = type;
        while (core is TypeNode.Nullable or TypeNode.Oblivious)
            core = core is TypeNode.Nullable nullable ? nullable.Of : ((TypeNode.Oblivious)core).Of;
        if (core is TypeNode.Fn function && BirTypeLowering.IsWideFunction(function))
            return CreateValue(refs, KotlinTypeWitness.ConstantValue(KotlinTypeWitness.WideFunctionFlags(function, type)),
                new BirClassReference { Type = refs.CompilerRuntimePhysicalDeclaration(BirTypeLowering.WideFunction) },
                new BirConstant { Type = PredicateType, Value = new BirLiteral.NullLiteral() }, reflected);
        return CreateValue(refs, KotlinTypeWitness.ConstantValue(KotlinTypeWitness.Flags(type)),
            new BirClassReference { Type = BirGraphValue.CopyType(values?.ClassifierType(core) ?? core), KotlinClassifierRef = true },
            values?.PredicateValue(core) ?? new BirConstant { Type = PredicateType, Value = new BirLiteral.NullLiteral() },
            reflected ?? (ReflectedKotlinType.CollectionLiteral(core, refs) is { } token ? new BirClassReference { Type = token } : null));
    }

    internal static IBirExpression NullableValue(IBirExpression witness, ReferenceMetadataIndex refs, SourceHelperBinder reflected = null) =>
        WithNullability(witness, refs, reflected, nullable: true);

    internal static IBirExpression DefinitelyNotNullValue(IBirExpression witness, ReferenceMetadataIndex refs, SourceHelperBinder reflected) =>
        WithNullability(witness, refs, reflected, nullable: false);

    static IBirExpression WithNullability(IBirExpression witness, ReferenceMetadataIndex refs, SourceHelperBinder reflected, bool nullable)
    {
        // An in-place construction is owned here. Move its arguments rather than
        // evaluating the entire reflection descriptor once for every tuple field.
        var items = (witness as BirNew)?.Args.OrDefault();
        var shape = items?[3] ?? ReflectedValue(witness, refs);
        var flags = KotlinTypeWitness.BinaryValue(nullable ? "|" : "&", items?[0] ?? FlagsValue(witness, refs),
            KotlinTypeWitness.ConstantValue(nullable ? 1 : ~1));
        if (reflected != null) shape = nullable ? ReflectedKotlinType.MarkNullable(shape, true, reflected)
            : ReflectedKotlinType.MarkDefinitelyNotNull(shape, reflected);
        return CreateValue(refs, flags,
            items?[1] ?? ClassifierValue(witness, refs), items?[2] ?? PredicateValue(witness, refs),
            shape);
    }

}
