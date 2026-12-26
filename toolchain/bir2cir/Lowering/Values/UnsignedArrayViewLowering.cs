using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

internal sealed record UnsignedArrayCallableBoundary(UnsignedArrayView Result, UnsignedArrayView[] Parameters);

static class UnsignedArrayViewLowering
{
    // Source producers state when a checked semantic result should be read in
    // its native form. The final physical pass owns the actual getter call.
    internal static BirCast NativeValue(UnsignedArrayView view, IBirExpression nominal) => new() {
        Type = view.Native, E = OptionalField<IBirExpression>.Of(nominal),
        DirectUnsignedArrayView = view, UnsignedArrayExtraction = view,
    };

    internal static void RecordDirectValues(BirFileDeclaration root, ReferenceMetadataIndex refs)
    {
        if (refs == null) return;
        SourceGraphRewrite.Rewrite(root, (node, locals) => {
            if (node is IBirExpression value && node.DirectUnsignedArrayView == null &&
                BirGraphStaticType.Surface(value, locals) is TypeNode source &&
                refs.UnsignedView(source) is { } selected && !IsPhysicalCarrier(source))
                node.DirectUnsignedArrayView = selected;
            // The outer Array owns its component contract, even when later
            // widened to Array<*>. Never tag the shared primitive vector.
            var element = node switch {
                BirNewArray literal => literal.Elem.OrDefault(),
                BirNewArrayInit init => init.Elem.OrDefault(),
                BirNewArraySized sized => sized.Elem.OrDefault(),
                BirSpreadConcat pack => pack.Elem.OrDefault(),
                _ => null,
            };
            if (element != null && refs.UnsignedView(element) is { } row)
                return new BirValueBlock {
                    FreshArrayWitness = true, Type = new TypeNode.Array(element),
                    Stmts = new IBirStatement[] { new BirExpressionStatement {
                        Expr = new BirClassReference { Type = refs.UnsignedCarrier(row, false) } } },
                    Result = OptionalField<IBirExpression>.Of((IBirExpression)node),
                };
            return node;
        });
    }

    // The declaration still owns its physical frame here. Capture only the
    // Kotlin value witness: the exact CLR location comes from the managed
    // reference itself and may use an independent physical witness.
    internal static void RecordManagedArrayReads(BirFileDeclaration root, ReferenceMetadataIndex refs)
    {
        void Walk(BirGraphValue node, IReadOnlyList<BirTypeParameter> owners, NullableRepresentationFrame ownerFrame,
            IReadOnlyList<BirTypeParameter> methods, NullableRepresentationFrame methodFrame)
        {
            if (node is IBirExecutablePayload) return;
            if (node is IBirTypeDeclaration owner)
            {
                owners = TypeParameterFrame.Declarations(owner).ToArray();
                ownerFrame = NullableRepresentationViews.TypeFacts(node)?.NullableFrame;
                methods = null; methodFrame = null;
            }
            else if (node is BirFunctionDeclaration method)
            {
                methods = method.TypeParams.OrEmpty();
                methodFrame = method.NullableRepresentationFrame.OrDefault();
            }
            if (node is BirByRefLoad load && load.Elem.OrDefault() is TypeNode.Tv item)
            {
                var frame = item.Scope == "type" ? ownerFrame : methodFrame;
                var rows = item.Scope == "type" ? owners : methods;
                if (item.I >= 0 && item.I < (frame?.PhysicalArity ?? rows?.Count ?? 0))
                {
                    var source = frame?.PhysicalSlot(item.I).SourceIndex ?? item.I;
                    var ordinary = item with { I = frame?.SourcePosition(source) ?? source };
                    if (rows?.ElementAtOrDefault(ordinary.I) is { } row && !row.SpecialConstraints.OrEmpty().Contains("allowsRefStruct"))
                    {
                        var arrayBound = HasNativeArrayBound(ordinary, owners, methods, refs);
                        var storage = frame?.StorageIndices.Contains(source) == true
                            ? frame.Variable(item with { I = source }, NullableRepresentationFrame.Role.Storage) : null;
                        if (!arrayBound || storage != null)
                            load.ManagedArrayReadWitness = (ordinary, storage ?? ordinary, arrayBound);
                    }
                }
            }
            node.VisitChildren(child => Walk(child, owners, ownerFrame, methods, methodFrame));
        }
        Walk(root, null, null, null, null);
    }

    internal static bool HasNativeArrayBound(TypeNode.Tv variable, IReadOnlyList<BirTypeParameter> owners,
        IReadOnlyList<BirTypeParameter> methods, ReferenceMetadataIndex refs)
    {
        var visited = new HashSet<(string Scope, int Index)>();
        bool Proof(TypeNode type)
        {
            while (type is TypeNode.Nullable or TypeNode.Oblivious)
                type = type is TypeNode.Nullable nullable ? nullable.Of : ((TypeNode.Oblivious)type).Of;
            if (refs.IsArrayStorageType(type)) return true;
            if (type is not TypeNode.Tv tv || !visited.Add((tv.Scope, tv.I))) return false;
            var parameters = tv.Scope == "type" ? owners : methods;
            return tv.I >= 0 && tv.I < parameters?.Count
                && parameters[tv.I].Constraints.OrEmpty().Concat(parameters[tv.I].ErasedInnerConstraints.OrEmpty()).Any(Proof);
        }
        return Proof(variable);
    }

    static bool IsPhysicalCarrier(TypeNode type) => type switch {
        TypeNode.Mod modifier => IsPhysicalCarrier(modifier.Of),
        TypeNode.Nullable nullable => IsPhysicalCarrier(nullable.Of),
        TypeNode.Oblivious oblivious => IsPhysicalCarrier(oblivious.Of),
        TypeNode.Fqn { Assembly: not null } or TypeNode.Fqn { LocalDefinition: true } => true,
        _ => false,
    };
}
