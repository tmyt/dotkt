using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class GenericRepresentationPolicy
{
    sealed record NativePhysicalOccurrence(BirFileDeclaration File, BirGraphValue Owner, BirGraphValue Declaration,
        int FileIndex, int TypeIndex, int Index, bool Cell, int TypeCount, int StorageCount,
        string FileClass, string OwnerName, string OwnerKind, FieldDefinitionIdentity Identity);
    NativePhysicalOccurrence[] _refreshedNativeLocations;
    BirFileDeclaration[] _nativeRefreshRoots;
    sealed record NativeRefreshTypeVector(IBirTypeDeclaration[] Original, IBirTypeDeclaration[] Continuing);
    NativeRefreshTypeVector[] _nativeRefreshTypeVectors;

    // Only the producer of a replacement storage record can establish this
    // edge. It does not select a new origin or grant source carrier eligibility.
    internal void RegisterNativeStorageMaterialization(BirGraphValue origin, BirGraphValue physical)
    {
        if (!_sourceNativeStorage.Contains(origin)) return;
        var identity = origin.LocalFieldDefinition;
        if (_pendingNativeStorage == null || identity == null
            || !ReferenceEquals(_pendingNativeStorage.GetValueOrDefault(identity), origin))
            throw new InvalidOperationException("Native storage materialization has no pending selected source origin");
        if (physical == null || physical.LocalFieldDefinition != identity)
            throw new InvalidOperationException("Materialized native storage did not retain its selected FieldDef");
        _pendingNativeStorage[identity] = physical;
    }

    void ValidateOriginalNativeAdmission(NativePhysicalOccurrence occurrence)
    {
        if (_pendingNativeStorage.TryGetValue(occurrence.Identity, out var expected)
            && !ReferenceEquals(expected, occurrence.Declaration))
            throw new InvalidOperationException("Native physical admission replaced a selected original source occurrence");
    }

    // This is a physical admission at the complete pre-FBound clock. It must
    // not add source origins or reconsider source existential eligibility.
    internal void RefreshPhysicalNativeLocations(IReadOnlyList<BirFileDeclaration> roots)
    {
        if (!_sourceContinuationPending || _pendingNativeStorage == null)
            throw new InvalidOperationException("Physical native refresh requires the pending source frontier");
        if (_refreshedNativeLocations != null)
            throw new InvalidOperationException("Physical native locations were already refreshed");
        var fields = new Dictionary<FieldDefinitionIdentity, NativePhysicalOccurrence>();
        var owned = new HashSet<BirGraphValue>(ReferenceEqualityComparer.Instance);
        var selected = new HashSet<BirGraphValue>(ReferenceEqualityComparer.Instance);
        var occurrences = new List<NativePhysicalOccurrence>();
        void Select(NativePhysicalOccurrence occurrence)
        {
            ValidateOriginalNativeAdmission(occurrence);
            if (!selected.Add(occurrence.Declaration)) return;
            MarkNativeStorage(occurrence.Declaration);
            occurrences.Add(occurrence);
        }
        void Fields(BirFileDeclaration file, BirGraphValue owner, string name, string kind,
            BirFieldDeclaration[] declarations, int fileIndex, int typeIndex)
        {
            for (var index = 0; index < declarations.Length; index++)
            {
                var field = declarations[index];
                if (name == null || !field.Name.HasValue || !field.Type.HasValue) continue;
                if (!owned.Add(field)) throw new InvalidOperationException("Native physical storage has duplicate owning occurrences");
                var native = field._nativeLocation.OrDefault() || field.Attrs.OrEmpty().Any(attribute =>
                    attribute.Attr.OrDefault() is TypeNode.Fqn { Name: "kotlin.clr.ClrField" });
                var identity = native ? LocalFieldDefinitions.IdentityOf(field) : field.LocalFieldDefinition;
                if (identity == null) continue;
                var occurrence = new NativePhysicalOccurrence(file, owner, field, fileIndex, typeIndex, index, false,
                    file.Types.OrEmpty().Length, declarations.Length, file.FileClass.OrDefault(), name, kind, identity);
                fields.Add(identity, occurrence);
                if (native) Select(occurrence);
            }
        }
        for (var fileIndex = 0; fileIndex < roots.Count; fileIndex++)
        {
            var file = roots[fileIndex];
            Fields(file, file, file.FileClass.OrDefault(), null, file.Fields.OrEmpty(), fileIndex, -1);
            var cells = file.RefTypes.OrEmpty();
            for (var index = 0; index < cells.Length; index++)
            {
                var cell = cells[index];
                if (!cell.Name.HasValue) continue;
                if (!owned.Add(cell)) throw new InvalidOperationException("Native capture storage has duplicate owning occurrences");
                var native = cell._nativeLocation.OrDefault();
                var identity = native ? LocalFieldDefinitions.IdentityOf(cell) : cell.LocalFieldDefinition;
                if (identity == null) continue;
                var occurrence = new NativePhysicalOccurrence(file, file, cell, fileIndex, -1, index, true,
                    file.Types.OrEmpty().Length, cells.Length, file.FileClass.OrDefault(), file.FileClass.OrDefault(), null, identity);
                fields.Add(identity, occurrence);
                if (native) Select(occurrence);
            }
            var types = file.Types.OrEmpty();
            for (var index = 0; index < types.Length; index++)
                Fields(file, (BirGraphValue)types[index], types[index].Name.OrDefault(), types[index].Kind.OrDefault(),
                    types[index].Fields.OrEmpty(), fileIndex, index);
        }
        void Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            var (parameters, arguments) = NativeRefreshArguments(node);
            if (node is BirGraphNode operation && NativeRefreshCall(operation.Tag)
                && parameters != null && arguments != null && parameters.Length == arguments.Length)
                for (var index = 0; index < parameters.Length; index++)
                {
                    if (!NativeRefreshAddress(parameters[index])) continue;
                    if (NativeAddressOperand(arguments[index]) is not { } expression) continue;
                    if (expression.LocalFieldDefinition is { } identity && fields.TryGetValue(identity, out var occurrence))
                        Select(occurrence);
                    else if (!IsReferencedStorageAddress(expression)) continue;
                    MarkNativeAddress(expression);
                }
            node.VisitOwnChildSlots((field, role, slot) => {
                if (field != "attrs" && !NullableRepresentationViews.Frozen(role)) Walk(slot.Value);
            });
        }
        foreach (var root in roots) Walk(root);
        _nativeRefreshRoots = roots.ToArray();
        _nativeRefreshTypeVectors = roots.Select(file => {
            var original = file.Types.OrEmpty().ToArray();
            return new NativeRefreshTypeVector(original, original);
        }).ToArray();
        _refreshedNativeLocations = occurrences.ToArray();
    }

    // A later representation producer may append actual physical declarations.
    // This reports structure only: it neither reselects native storage nor
    // changes source origins, eligibility, fields or the captured type prefix.
    internal void AdmitMaterializedNativeTypes(BirFileDeclaration file, IReadOnlyList<IBirTypeDeclaration> appended)
    {
        if (!_sourceContinuationPending || _refreshedNativeLocations == null || _nativeRefreshRoots == null
            || _nativeRefreshTypeVectors == null || appended == null)
            throw new InvalidOperationException("Native materialized types have no pending physical refresh");
        var index = Array.FindIndex(_nativeRefreshRoots, root => ReferenceEquals(root, file));
        if (index < 0 || Array.FindLastIndex(_nativeRefreshRoots, root => ReferenceEquals(root, file)) != index)
            throw new InvalidOperationException("Native materialized types changed their owning file");
        var prior = _nativeRefreshTypeVectors[index];
        var continuing = prior.Continuing.Concat(appended).ToArray();
        if (continuing.Any(type => type == null)
            || !file.Types.OrEmpty().SequenceEqual(continuing, ReferenceEqualityComparer.Instance)
            || new HashSet<IBirTypeDeclaration>(continuing, ReferenceEqualityComparer.Instance).Count != continuing.Length)
            throw new InvalidOperationException("Native materialized types do not match their exact appended occurrences");
        _nativeRefreshTypeVectors[index] = prior with { Continuing = continuing };
    }

    internal void RetireMaterializedNativeTypes(BirFileDeclaration file, IReadOnlyList<IBirTypeDeclaration> removed)
    {
        if (!_sourceContinuationPending || _nativeRefreshRoots == null || _nativeRefreshTypeVectors == null)
            throw new InvalidOperationException("Native type retirement has no pending physical refresh");
        var index = Array.FindIndex(_nativeRefreshRoots, root => ReferenceEquals(root, file));
        if (index < 0) throw new InvalidOperationException("Native type retirement changed its owning file");
        var prior = _nativeRefreshTypeVectors[index];
        if (!file.Types.OrEmpty().SequenceEqual(prior.Continuing, ReferenceEqualityComparer.Instance)
            || removed.Distinct(ReferenceEqualityComparer.Instance).Count() != removed.Count
            || removed.Any(type => prior.Continuing.Count(actual => ReferenceEquals(actual, type)) != 1))
            throw new InvalidOperationException("Native type retirement changed its exact owning vector");
        _nativeRefreshTypeVectors[index] = prior with { Continuing = prior.Continuing.Where(type =>
            !removed.Any(actual => ReferenceEquals(actual, type))).ToArray() };
    }

    static (TypeNode[] Parameters, IBirExpression[] Arguments) NativeRefreshArguments(BirGraphValue node) => node switch {
        BirCallStatic value => (NativeRefreshParameters(value.ShapeTypes.OrDefault(), value.Sig.OrDefault(), value.MemberSignature.OrDefault(), value.ArgTypes.OrDefault()), value.Args.OrDefault()),
        BirCallInstance value => (NativeRefreshParameters(value.ShapeTypes.OrDefault(), value.Sig.OrDefault(), value.MemberSignature.OrDefault(), value.ArgTypes.OrDefault()), value.Args.OrDefault()),
        BirCallLocal value => (value.Sig.OrDefault(), value.Args.OrDefault()),
        BirNew value => (NativeRefreshParameters<TypeNode[]>(null, null, value.MemberSignature.OrDefault(), value.ArgTypes.OrDefault()), value.Args.OrDefault()),
        BirNewClr value => (NativeRefreshParameters<TypeNode[]>(null, null, value.MemberSignature.OrDefault(), value.ArgTypes.OrDefault()), value.Args.OrDefault()),
        BirConstrainedCall value => (NativeRefreshParameters<TypeNode[]>(null, value.Sig.OrDefault(), null, value.ArgTypes.OrDefault()), value.Args.OrDefault()),
        BirNativeStatic value => (NativeRefreshParameters<TypeNode[]>(null, value.Sig.OrDefault(), null, value.ArgTypes.OrDefault()), value.Args.OrDefault()),
        BirNativeInstance value => (NativeRefreshParameters<TypeNode[]>(null, value.Sig.OrDefault(), null, value.ArgTypes.OrDefault()), value.Args.OrDefault()),
        // Generic CLR calls carry resolvedMemberParams, not any of the four
        // vectors consumed by this clock. That descriptor is not a fallback.
        _ => (null, null),
    };

    void CompleteRefreshedNativeLocations(IReadOnlyList<BirFileDeclaration> roots,
        SourceDeclarationProjection declarations)
    {
        if (_refreshedNativeLocations == null) return;
        if (roots.Count != _nativeRefreshRoots.Length)
            throw new InvalidOperationException("Native physical admission changed module occurrences");
        for (var index = 0; index < roots.Count; index++)
            if (!ReferenceEquals(roots[index], _nativeRefreshRoots[index])
                || !_nativeRefreshRoots[index].Types.OrEmpty().SequenceEqual(
                    _nativeRefreshTypeVectors[index].Continuing, ReferenceEqualityComparer.Instance))
                throw new InvalidOperationException("Native physical admission changed its reported type occurrences");
        var admitted = new HashSet<BirGraphValue>(ReferenceEqualityComparer.Instance);
        foreach (var occurrence in _refreshedNativeLocations)
        {
            ValidateOriginalNativeAdmission(occurrence);
            var typeVector = _nativeRefreshTypeVectors[occurrence.FileIndex];
            if (!ReferenceEquals(roots[occurrence.FileIndex], occurrence.File)
                || occurrence.File.FileClass.OrDefault() != occurrence.FileClass
                || typeVector.Original.Length != occurrence.TypeCount)
                throw new InvalidOperationException("Native physical admission changed its owning file");
            declarations.RequireOccurrence(occurrence.File);
            if (occurrence.TypeIndex >= 0)
            {
                var position = Array.FindIndex(typeVector.Continuing, actual => ReferenceEquals(actual, occurrence.Owner));
                if (position >= 0)
                {
                    if (position >= occurrence.File.Types.OrEmpty().Length
                        || !ReferenceEquals(occurrence.File.Types.Value[position], occurrence.Owner))
                        throw new InvalidOperationException("Native physical admission lost its continuing owner");
                }
                else if (!declarations.IsRetired(occurrence.Owner))
                    throw new InvalidOperationException("Native physical admission has no reported owner retirement");
                var owner = (IBirTypeDeclaration)occurrence.Owner;
                if (!ReferenceEquals(typeVector.Original[occurrence.TypeIndex], occurrence.Owner)
                    || owner.Name.OrDefault() != occurrence.OwnerName || owner.Kind.OrDefault() != occurrence.OwnerKind)
                    throw new InvalidOperationException("Native physical admission changed its declaring occurrence");
            }
            declarations.RequireOccurrence(occurrence.Owner);
            BirGraphValue actual;
            if (occurrence.Cell)
            {
                var cells = occurrence.File.RefTypes.OrEmpty();
                if (cells.Length != occurrence.StorageCount || !ReferenceEquals(cells[occurrence.Index], occurrence.Declaration)
                    || !cells[occurrence.Index]._nativeLocation.OrDefault())
                    throw new InvalidOperationException("Native physical capture admission changed its storage occurrence");
                actual = cells[occurrence.Index];
            }
            else
            {
                var fields = occurrence.Owner is BirFileDeclaration file ? file.Fields.OrEmpty()
                    : ((IBirTypeDeclaration)occurrence.Owner).Fields.OrEmpty();
                if (fields.Length != occurrence.StorageCount || !ReferenceEquals(fields[occurrence.Index], occurrence.Declaration)
                    || !fields[occurrence.Index]._nativeLocation.OrDefault())
                    throw new InvalidOperationException("Native physical field admission changed its storage occurrence");
                actual = fields[occurrence.Index];
            }
            declarations.RequireOccurrence(actual);
            if (actual.LocalFieldDefinition != occurrence.Identity || !admitted.Add(actual))
                throw new InvalidOperationException("Native physical admission does not match the continuing declaration");
            // Type/Elem remains live on this SAME field/cell occurrence. There
            // is no second projected copy to compare or freeze; the exact owner,
            // vector, identity, origin and occurrence checks above still apply.
        }
        _refreshedNativeLocations = null;
        _nativeRefreshRoots = null;
        _nativeRefreshTypeVectors = null;
    }
}
