using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using static KotlinRuntimeTypeWitness;

// A compiler-provided CLR storage face is not evidence of Kotlin MutableCollection membership.
// Apply the declaration-owned nominal guard while the tested Kotlin classifier is still explicit.
static partial class KotlinCollectionClassifierLowering
{
    internal const string RuntimeOwner = "DotKt.Runtime.CompilerServices.StarProjectionRuntimeKt";
    const string Matches = "kotlinCollectionMatches";
    const string CastCandidate = "kotlinCollectionCastCandidate";

    internal static bool IsSourceRecoveryCall(BirGraphValue node)
    {
        if (node.CollectionSourceRecovery) return true;
        var member = ForeignDeclarationFacts.Read(node)?.MemberRef;
        return member?.DeclaringType.OrDefault() is TypeNode.Fqn owner
            && DotKt.Toolchain.ManagedReferenceCatalog.PhysicalAssemblyName(member.Assembly.OrDefault()) == "DotKt.Stdlib"
            && (owner.Name == RuntimeOwner && member.Name.OrDefault() is CastCandidate or "kotlinCollectionStorageCastCandidate" or "kotlinCollectionSourceValue"
                || owner.Name == BottomCollectionNativeViews.Runtime && member.Name.OrDefault() == "Source");
    }

    internal static void Apply(BirFileDeclaration root, ReferenceMetadataIndex refs, bool externalRuntime)
    {
        var names = ClassifierNames(root);
        var next = 0;
        var mapStorage = refs.KotlinMapStorageDefinitions();
        RewriteClassifierOperations(root, operation => Rewrite(operation, names, mapStorage, refs, externalRuntime, ref next));
    }

    static BirGraphValue Rewrite(ClassifierOperation operation, HashSet<string> names, IReadOnlyList<TypeNode.Fqn> mapStorage,
        ReferenceMetadataIndex refs, bool externalRuntime, ref int next)
    {
        if (!operation.Operand.HasValue) return operation.Node;
        var operand = operation.Operand.Value;
        var operandType = operation.Type.OrDefault();
        while (operandType is TypeNode.Nullable or TypeNode.Oblivious)
            operandType = operandType is TypeNode.Nullable n ? n.Of : ((TypeNode.Oblivious)operandType).Of;
        // Reified array components and ordinary generic erasure belong to later
        // owners. Consume only the source marker this classifier stage owns.
        var ordinaryVariable = operandType is TypeNode.Tv && operation.Reified.HasValue && !operation.Reified.Value;
        if (operandType is not TypeNode.Array && !ordinaryVariable) operation.Reified = default;
        var witness = operation.Flags.HasValue ? CopyExpression(operation.Flags.Value) : null;
        operation.Flags = default;
        if (witness == null)
        {
            var flags = KotlinTypeWitness.Flags(operation.Type.OrDefault());
            if ((flags & ~1) == 0) return operation.Node;
            witness = KotlinTypeWitness.ConstantValue(flags);
        }
        var nullableObject = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any"));
        var opaqueAlias = operandType is TypeNode.Fqn alias && AliasVarianceRepresentation.RequiresErasure(alias, refs);
        // A nominal/storage guard owns Kotlin membership. Its physical test
        // must use that same opaque alias ABI, not demand a new closed native face.
        void Project(ClassifierOperation test)
        {
            if (opaqueAlias) test.ProjectPhysicalType(OpaqueTestType(test.Type.OrDefault()));
        }
        var runtimeType = refs.PlatformTypeNode("System.Type");
        var integer = new TypeNode.Fqn("System.Int32");
        var boolean = new TypeNode.Fqn("System.Boolean");
        var obj = new TypeNode.Fqn("System.Object");
        BirClassReference ClassRef(string name) => new() {
            Type = ReferenceMetadataIndex.ClrDefinitionType(refs.CoreType(name)
                ?? throw new InvalidOperationException($"The target framework has no collection type '{name}'")),
        };
        BirCallStatic RuntimeCall(string helper, TypeNode result, IBirExpression value, params BirClassReference[] types) =>
            LocalRuntimeStaticCalls.Call(RuntimeOwner, helper, result,
                new TypeNode[] { obj, integer }.Concat(Enumerable.Repeat<TypeNode>(runtimeType, types.Length)).ToArray(),
                externalRuntime, new IBirExpression[] { CopyExpression(value), CopyExpression(witness) }.Concat(types).ToArray());
        BirCallStatic Call(string helper, TypeNode result, IBirExpression value) =>
            RuntimeCall(helper, result, value,
                ClassRef("System.Collections.Generic.IDictionary`2"), ClassRef("System.Collections.Generic.IReadOnlyDictionary`2"),
                ClassRef("System.Collections.Generic.ISet`1"), ClassRef("System.Collections.Generic.IReadOnlySet`1"),
                ClassRef("System.Collections.IList"), ClassRef("System.Collections.Generic.IList`1"),
                ClassRef("System.Collections.Generic.IReadOnlyList`1"), ClassRef("System.Collections.Generic.ICollection`1"),
                ClassRef("System.Collections.Generic.IReadOnlyCollection`1"));
        BirCallStatic StorageCall(string helper, TypeNode result, IBirExpression value, TypeNode.Fqn storage) =>
            RuntimeCall(helper, result, value, new BirClassReference { Type = storage },
                ClassRef("System.Collections.IList"), ClassRef("System.Collections.Generic.IList`1"),
                ClassRef("System.Collections.Generic.IReadOnlyList`1"), ClassRef("System.Collections.Generic.ISet`1"),
                ClassRef("System.Collections.Generic.IReadOnlySet`1"));
        if (operation.IsCast)
        {
            if (operand is BirCallStatic { Method.Value: CastCandidate, Owner.HasValue: true } candidateCall
                && candidateCall.Owner.Value is TypeNode.Fqn { Name: RuntimeOwner }) return operation.Node;
            var candidate = operand;
            foreach (var storage in mapStorage)
                candidate = StorageCall("kotlinCollectionStorageCastCandidate", obj, candidate, storage);
            operation.Operand = OptionalField<IBirExpression>.Of(Call(CastCandidate, obj, candidate));
            Project(operation);
            return operation.Node;
        }

        // A sentinel would itself satisfy erased T=object. Guard membership
        // separately and spill the original operand so its effects execute once.
        string temp;
        do temp = "dotkt$collectionClassifier$value$" + next++; while (!names.Add(temp));
        var local = new BirLocal { Name = temp };
        IBirExpression testedValue = (IBirExpression)local.DeepClone();
        var physical = operation.CopyWithOperand(testedValue);
        Project(physical);
        IBirExpression matches = Call(Matches, boolean, local);
        foreach (var storage in mapStorage)
            matches = new BirConditional {
                Cond = StorageCall("kotlinCollectionStorageMatches", boolean, local, storage),
                Then = OptionalField<IBirExpression>.Of(matches),
                Else = new BirConstant { Type = boolean, Value = new BirLiteral.BooleanLiteral(false) },
            };
        var target = physical.Type.OrDefault();
        var safeResult = target is TypeNode.Nullable ? target : new TypeNode.Nullable(target);
        // Nullable erasure has already run; a new T? result must use boxed
        // storage rather than merging an unboxed value with a null reference.
        safeResult = NullableGenericErasure.EraseNullableTv(safeResult, _ => false);
        var result = new BirConditional {
            Type = operation.IsTest ? default : OptionalField<TypeNode>.Of(safeResult),
            Cond = OptionalField<IBirExpression>.Of(matches), Then = OptionalField<IBirExpression>.Of((IBirExpression)physical.Node),
            Else = OptionalField<IBirExpression>.Of(operation.IsTest
                ? new BirConstant { Type = boolean, Value = new BirLiteral.BooleanLiteral(false) }
                : new BirConstant { Type = nullableObject, Value = new BirLiteral.NullLiteral() }),
        };
        return new BirValueBlock { Stmts = new IBirStatement[] {
            // Recover through the witness-conditioned object ABI before the
            // spill. Any witnesses preserve the native view itself; collection
            // witnesses recover its source without first erasing a native result.
            new BirVariable { Name = temp, Type = nullableObject, Init = OptionalField<IBirExpression>.Of(operation.IsTest
                ? CopyExpression(operand) : RuntimeCall("kotlinCollectionSourceValue", obj, operand)
                    with { CollectionSourceRecovery = true }) },
        }, Result = result };
    }

    static TypeNode OpaqueTestType(TypeNode source) => source switch {
        TypeNode.Nullable n => new TypeNode.Nullable(OpaqueTestType(n.Of)),
        TypeNode.Oblivious o => new TypeNode.Oblivious(OpaqueTestType(o.Of)),
        _ => new TypeNode.Fqn("kotlin.Any"),
    };
}
