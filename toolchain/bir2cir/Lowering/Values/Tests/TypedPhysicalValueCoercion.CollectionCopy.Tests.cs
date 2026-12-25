using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class TypedPhysicalValueCoercion
{
    static void SelfTestCollectionCopy()
    {
        var element = new TypeNode.Tv("method", 2);
        var target = new TypeNode.Fqn("System.Collections.Generic.List", new TypeNode[] { element });
        var enumerable = new TypeNode.Fqn("System.Collections.Generic.IEnumerable", new TypeNode[] { element });
        var references = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location, typeof(Enumerable).Assembly.Location,
            System.Reflection.Assembly.Load("System.Runtime").Location });
        var selectedInput = ReferenceMetadataIndex.ClrDefinitionType(references.CoreType(RawEnumerable.Name));
        var selectedCollection = references.PlatformTypeNode("System.Collections.Generic.ICollection`1", [element]);
        // The application's namesake file class does not own the cursor helper.
        var document = new BirFileDeclaration { FileClass = CollectionCopyRuntime };
        references.SetLocalEmittedTypes(new HashSet<string> { CollectionCopyRuntime });
        var index = new Index(Array.Empty<BirFileDeclaration>(), () => throw new InvalidOperationException("Unexpected Unit")) {
            References = references, Document = document, Declarations = new PhysicalDelegateDeclarations(), ArrayNames = new BirTemporaryNames(document),
        };
        var sourceKey = new BirLocalBinding();
        var scope = new Scope(locals: new Dictionary<BirLocalBinding, TypeNode> { [sourceKey] = Object });
        BirNew Construction(IBirExpression argument, bool selected) => new() {
            Type = target, Args = new[] { argument }, KotlinCollectionCopy = selected ? OptionalField<bool>.Of(true) : default,
            MemberRef = new BirMemberReference { Kind = "ctor", Name = ".ctor", DeclaringType = target,
                ParameterTypes = new TypeNode[] { new TypeNode.Fqn("System.Collections.Generic.IEnumerable", new TypeNode[] { new TypeNode.Tv("type", 0) }) },
                ReturnType = Void, GenericArity = 0, CallingConvention = "instance" },
        };
        var source = new BirLocal { Binding = sourceKey, Sty = Object };
        var copy = Construction(source, true);
        CoerceConstructorArguments(copy, scope, index);
        if (copy.KotlinCollectionCopy.IsPresent || copy.Args.Value[0] is not BirValueBlock snapshot
            || snapshot.Stmts.Value.Single() is not BirVariable { Init.Value: BirCast input }
            || snapshot.Result.Value is not BirConditional { Cond.Value: BirBinaryOperation { Op.Value: "==" },
                Then.Value: BirCast, Else.Value: BirConditional { Cond.Value: BirIsInstance invariant,
                    Else.Value: BirGenericStatic { MemberRef.HasValue: true } view } }
            || view.TypeArgs.Value.Single() != element || view.Ret.Value != enumerable
            || invariant.Type.Value != selectedCollection
            || view.Args.Value.Single() is not BirCast { Type.Value: var raw,
                E.Value: BirCallStatic { Method.Value: "collectionCopySource", RuntimeStaticSlot.External: true } prepared }
            || view.MemberRef.Value.Assembly.Value != "System.Linq"
            || view.Type.Value != new TypeNode.Fqn("System.Linq.Enumerable") { Assembly = "System.Linq" }
            || view.MemberRef.Value.ParameterTypes.Value.Single() != selectedInput
            || raw != selectedInput || input.Type.Value != selectedInput
            || prepared.Args.Value is not [BirLocal, BirClassReference { Type.Value: var witness }]
            || witness != enumerable
            || !ReferenceEquals(input.E.Value, source))
            throw new InvalidOperationException("Selected copy did not MOVE the source into the exact physical element witness");
        if (document.Types.OrEmpty().Length != 0 || prepared.RuntimeStaticSlot.Owner.Name != CollectionCopyRuntime)
            throw new InvalidOperationException("Collection copy bypassed the shared runtime cursor selection or fabricated a local source facade");
        _ = new TypedCirProjection(new HashSet<string>(),
            new BirTypeLowering.PhysicalTypeContext(null)).ProjectCirFileDeclaration(document);
        var normalized = copy.DeepClone();
        CoerceConstructorArguments(copy, scope, index);
        if (!copy.StructurallyEquals(normalized)) throw new InvalidOperationException("Consumed copy fact was applied twice");

        var referenceCopy = Construction(source, true);
        var runtimeSnapshot = (BirNew)referenceCopy.DeepClone();
        index.ReferenceBuild = true;
        CoerceInputs(referenceCopy, scope, index);
        index.ReferenceBuild = false;
        if (referenceCopy.KotlinCollectionCopy.IsPresent || !ReferenceEquals(referenceCopy.Args.Value[0], source)
            || !runtimeSnapshot.KotlinCollectionCopy.OrDefault())
            throw new InvalidOperationException("Reference fact consumption adapted its source argument or modified an independent runtime snapshot");

        var ordinary = Construction(source, false);
        CoerceConstructorArguments(ordinary, scope, index);
        if (ordinary.Args.Value[0] is not BirCast cast || cast.Type.Value != enumerable || !ReferenceEquals(cast.E.Value, source))
            throw new InvalidOperationException("Ordinary native constructor acquired a Kotlin collection conversion");
        var explicitCast = new BirCast { Type = enumerable, E = source };
        var explicitCopy = Construction(explicitCast, true);
        CoerceConstructorArguments(explicitCopy, scope, index);
        var rawCast = (BirCast)((BirVariable)((BirValueBlock)explicitCopy.Args.Value[0]).Stmts.Value[0]).Init.Value;
        if (!ReferenceEquals(rawCast.E.Value, explicitCast))
            throw new InvalidOperationException("Selected copy suppressed a caller's explicit cast");
        var physicalCopy = new BirNewClr { Type = target, MemberRef = copy.MemberRef, Args = new IBirExpression[] { source },
            KotlinCollectionCopy = true };
        CoerceConstructorArguments(physicalCopy, scope, index);
        if (physicalCopy.KotlinCollectionCopy.IsPresent || physicalCopy.Args.Value[0] is not BirValueBlock
            || document.Types.OrEmpty().Length != 0)
            throw new InvalidOperationException("Physical alias-copy fact was not consumed using the same runtime selection contract");
        var comparerType = new TypeNode.Fqn("System.Collections.Generic.IEqualityComparer", new[] { element });
        var comparer = new BirCallStatic { Method = "comparer", Ret = comparerType, Args = Array.Empty<IBirExpression>() };
        var set = new TypeNode.Fqn("System.Collections.Generic.HashSet", new[] { element });
        var copyWithComparer = new BirNewClr { Type = set, KotlinCollectionCopy = true,
            Args = new IBirExpression[] { source, comparer },
            MemberRef = new BirMemberReference { Kind = "ctor", Name = ".ctor", DeclaringType = set,
                ParameterTypes = new TypeNode[] { enumerable, comparerType }, ReturnType = Void,
                GenericArity = 0, CallingConvention = "instance" } };
        CoerceConstructorArguments(copyWithComparer, scope, index);
        if (copyWithComparer.KotlinCollectionCopy.IsPresent || copyWithComparer.Args.Value[0] is not BirValueBlock
            || !ReferenceEquals(copyWithComparer.Args.Value[1], comparer))
            throw new InvalidOperationException("Collection copy moved or replaced an independent physical constructor operand");
    }
}
