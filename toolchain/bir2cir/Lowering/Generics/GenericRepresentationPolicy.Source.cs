using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class GenericRepresentationPolicy
{
    readonly HashSet<BirGraphValue> _sourceNativeStorage = new(ReferenceEqualityComparer.Instance);
    readonly HashSet<string> _managedSourceOwners = new(StringComparer.Ordinal);
    Dictionary<FieldDefinitionIdentity, BirGraphValue> _pendingNativeStorage;

    internal static GenericRepresentationPolicy CreateSource(IReadOnlyList<BirFileDeclaration> roots,
        IReadOnlyDictionary<string, string> aliases, ReferenceMetadataIndex references,
        Func<TypeNode, bool> erasesRuntimeBound = null)
    {
        var policy = new GenericRepresentationPolicy(aliases, references, sourceOwned: true, erasesRuntimeBound);
        policy._sourceHierarchy = SupertypeGraph.CollectSource(roots);
        foreach (var root in roots)
        {
            foreach (var declaration in root.Types.OrEmpty())
            {
                if (declaration.Name.OrDefault() is not string name || !declaration.Kind.HasValue) continue;
                policy._localOwners.Add(name);
                if (declaration is BirInterfaceDefinition || declaration is BirClassDefinition { Kind.Value: "class" } ordinary
                    && ordinary.Mods.OrDefault()?.Value.OrDefault() != true && !ordinary.Underlying.HasValue)
                    policy._managedSourceOwners.Add(name);
                policy._sourceVisibility[name] = (PublishedApiTypeVisibilityLowering.ResolveVisibility(declaration),
                    declaration.SemanticOwner.OrDefault() ?? declaration.NestedIn.OrDefault());
                if (declaration is BirClassDefinition native && native.ClrClassAbi.OrDefault())
                {
                    policy._localNativeSlotOwners.Add(name);
                    native.Final = true;
                    foreach (var accessor in native.Methods.OrEmpty())
                    {
                        accessor._physicalDeclarationSignature = true;
                        if (accessor.PropertyAccessor.HasValue) accessor.SpecialName = true;
                    }
                }
                else if (policy.CanOwnExistentialCarrier(declaration))
                    policy._existentialOwners.Add(name);
            }
            foreach (var cell in root.RefTypes.OrEmpty())
                if (cell.Name.HasValue) policy._localOwners.Add(cell.Name.Value);
        }
        if (policy._localNativeSlotOwners.Count != 0) policy.ValidateClrClassSlots(roots);
        policy.RecordSourceNativeFields(roots);
        return policy;
    }

    // Reference storage is a property of the selected type, independently
    // of whether Kotlin or CLR owns its declaration slots. A scoped alias
    // must be classified by its physical target, not its Kotlin class shell.
    internal bool IsManagedStorageType(TypeNode.Fqn type)
    {
        if (type.ProducerRelative == true) return false;
        if (type.DeclarationAssembly != null)
            return _references?.PhysicalOwnerDefinition(type) is { IsValueType: false } definition
                && (definition.IsClass || definition.IsInterface);
        return _managedSourceOwners.Contains(type.Name) && UnscopedStorageOwner(type.Name).Alias == null;
    }

    internal bool CanOwnExistentialCarrier(IBirTypeDeclaration declaration) =>
        FBoundStarProjectionErasure.IsSourceGeneric(declaration, _references);

    void RecordSourceNativeFields(IReadOnlyList<BirFileDeclaration> roots)
    {
        var fields = new Dictionary<FieldDefinitionIdentity, BirGraphValue>();
        void Fields(string owner, IEnumerable<BirFieldDeclaration> declarations)
        {
            foreach (var field in declarations)
            {
                if (owner == null || !field.Name.HasValue || !field.Type.HasValue) continue;
                if (UsesLocalNativeSlots(owner)
                    || field.Attrs.OrEmpty().Any(attribute => attribute.Attr.OrDefault() is TypeNode.Fqn { Name: "kotlin.clr.ClrField" }))
                {
                    MarkNativeStorage(field);
                    _sourceNativeStorage.Add(field);
                }
                if (field.LocalFieldDefinition is { } identity) fields.Add(identity, field);
            }
        }
        foreach (var root in roots)
        {
            Fields(root.FileClass.OrDefault(), root.Fields.OrEmpty());
            foreach (var cell in root.RefTypes.OrEmpty())
                if (cell.LocalFieldDefinition is { } identity) fields.Add(identity, cell);
            foreach (var declaration in root.Types.OrEmpty())
                Fields(declaration.Name.OrDefault(), declaration.Fields.OrEmpty());
        }
        void Record(BirGraphValue expression)
        {
            if (expression.LocalFieldDefinition is { } identity && fields.TryGetValue(identity, out var declaration))
            {
                MarkNativeStorage(declaration);
                _sourceNativeStorage.Add(declaration);
            }
            else if (!IsReferencedStorageAddress(expression)) return;
            MarkNativeAddress(expression);
        }
        Action<BirGraphValue> record = Record;
        void Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            VisitAddressedFields(node, _references, record);
            node.VisitChildren(Walk);
        }
        foreach (var root in roots) Walk(root);
    }

    internal static void VisitAddressedFields(BirGraphValue node, ReferenceMetadataIndex references,
        Action<BirGraphValue> record, bool refresh = false)
    {
        bool ValueOwner(TypeNode owner) => SignatureValueTypes.Of(owner) is TypeNode.Fqn named
            && references?.IsValueType(named) == true;
        void StoragePath(IBirExpression location, TypeNode throughOwner = null)
        {
            // A struct field receiver is itself a location; a reference
            // receiver is only read. Never address a property's result or an
            // operand hidden behind an arbitrary conversion.
            while (true)
                switch (location)
                {
                    case BirByRefOf address: location = address.Inner.OrDefault(); continue;
                    case BirByRefLoad { Ptr.Value: BirByRefOf address }: location = address.Inner.OrDefault(); continue;
                    case BirFieldGet field when field.Member.OrDefault() != "accessor":
                        // A call's source owner need not denote a CLR type.
                        // Ask about value semantics only for a field on the
                        // path, never for arbitrary receivers or singletons.
                        if (throughOwner != null && !ValueOwner(throughOwner)) return;
                        record(field);
                        throughOwner = field.OwnerType.OrDefault();
                        location = field.Recv.OrDefault();
                        continue;
                    case BirStaticFieldGet field:
                        if (throughOwner == null || ValueOwner(throughOwner)) record(field);
                        return;
                    default: return;
                }
        }
        if (node is BirByRefOf address) StoragePath(address.Inner.OrDefault());
        // A planned argument is read through a binding token at the call;
        // its location belongs to the plan, not to the token.
        if (node is BirCallBinding { Kind.Value: "address" } binding) StoragePath(binding.Expr.OrDefault());
        var (owner, receiver) = node switch {
            BirSetField value => (value.OwnerType.OrDefault(), value.Recv.OrDefault()),
            BirFieldSetExpression value => (value.OwnerType.OrDefault(), value.Recv.OrDefault()),
            BirPropertySet value => (value.Type.OrDefault(), value.Recv.OrDefault()),
            BirCallInstance value => (value.OwnerType.OrDefault(), value.Recv.OrDefault()),
            BirNativeInstance value => (value.Type.OrDefault(), value.Recv.OrDefault()),
            BirGenericInstance value => (value.Type.OrDefault(), value.Recv.OrDefault()),
            _ => (null, null),
        };
        if (receiver != null && owner != null) StoragePath(receiver, owner);
        if (refresh && (node is not BirGraphNode operation || !NativeRefreshCall(operation.Tag))) return;
        var (parameters, arguments) = refresh ? NativeRefreshArguments(node) : Arguments(node);
        if (parameters != null && arguments != null && parameters.Length == arguments.Length)
            for (var i = 0; i < parameters.Length; i++)
                if (NativeRefreshAddress(parameters[i])) StoragePath(arguments[i]);
    }

    bool IsReferencedStorageAddress(BirGraphValue expression)
    {
        if (expression.LocalFieldDefinition != null || _references == null) return false;
        var (owner, nativeKey, reference, isStatic) = expression switch {
            BirFieldGet field => (field.OwnerType.OrDefault(), field.NativeFieldKey.OrDefault(), field.MemberRef.OrDefault(), false),
            BirStaticFieldGet field => (field.OwnerType.OrDefault(), field.NativeFieldKey.OrDefault(), field.FieldRef.OrDefault(), true),
            _ => (null, null, null, false),
        };
        // The source clock sees the portable key; the physical clock can see
        // an authored FieldRef instead. Query the same selection at either
        // clock, without admitting a namesake or a literal as live storage.
        var selected = reference != null ? _references.ResolveSelectedField(reference, isStatic)
            : nativeKey != null ? NetInteropBinding.SelectedProjectedField(_references, owner, nativeKey, isStatic, out _, out _)
            : owner is TypeNode.Fqn scope && LocalFieldDefinitions.PublishedFieldId(expression, scope) is { } id
            ? _references.ReadPublishedField(_references.ResolveSelectedType(scope), id, isStatic)
            : null;
        return selected is { IsLiteral: false };
    }

    static void MarkNativeAddress(BirGraphValue expression)
    {
        switch (expression)
        {
            case BirFieldGet field: field._nativeFieldAddress = true; field._nativeLocation = true; break;
            case BirStaticFieldGet field: field._nativeFieldAddress = true; field._nativeLocation = true; break;
        }
    }

    // Only these current operation shapes carry both the old pass's selected
    // parameter-vector vocabulary and an argument vector. Other CLR bound
    // members/delegates have no such vector and were not address-use sites.
    static (TypeNode[] Parameters, IBirExpression[] Arguments) Arguments(BirGraphValue node) => node switch {
        BirCallStatic value => (value.ShapeTypes.OrDefault() ?? value.Sig.OrDefault() ?? value.MemberSignature.OrDefault() ?? value.ArgTypes.OrDefault(), value.Args.OrDefault()),
        BirCallInstance value => (value.ShapeTypes.OrDefault() ?? value.Sig.OrDefault() ?? value.MemberSignature.OrDefault() ?? value.ArgTypes.OrDefault(), value.Args.OrDefault()),
        BirCallLocal value => (value.Sig.OrDefault(), value.Args.OrDefault()),
        BirNew value => (value.MemberSignature.OrDefault() ?? value.ArgTypes.OrDefault(), value.Args.OrDefault()),
        BirNewClr value => (value.MemberSignature.OrDefault() ?? value.ArgTypes.OrDefault(), value.Args.OrDefault()),
        BirConstrainedCall value => (value.Sig.OrDefault() ?? value.ArgTypes.OrDefault(), value.Args.OrDefault()),
        BirNativeStatic value => (value.Sig.OrDefault() ?? value.ArgTypes.OrDefault(), value.Args.OrDefault()),
        BirNativeInstance value => (value.Sig.OrDefault() ?? value.ArgTypes.OrDefault(), value.Args.OrDefault()),
        _ => (null, null),
    };

    // Placement changes a physical owner/name, not the source decision about
    // which storage needs a native slot. Follow the selected owning records;
    // neither carrier spelling nor a newly generated field can select an origin.
    internal void PrepareSourceLocations(IReadOnlyList<BirFileDeclaration> roots)
    {
        if (!_sourceContinuationPending) throw new InvalidOperationException("Source generic policy already completed its owning continuation");
        if (_pendingNativeStorage != null) throw new InvalidOperationException("Source native locations are already prepared for their owning continuation");
        var storage = new Dictionary<FieldDefinitionIdentity, BirGraphValue>();
        foreach (var declaration in NativeStorageOccurrences(roots))
        {
            if (!_sourceNativeStorage.Contains(declaration)) continue;
            if (declaration.LocalFieldDefinition is not { } identity || !IsNativeField(declaration))
                throw new InvalidOperationException("Selected native storage lost its physical declaration");
            storage.Add(identity, declaration);
        }
        if (storage.Count != _sourceNativeStorage.Count)
            throw new InvalidOperationException("Placement discarded a selected native source declaration");
        _pendingNativeStorage = storage;
    }

    static IEnumerable<BirGraphValue> NativeStorageOccurrences(IReadOnlyList<BirFileDeclaration> roots)
        => roots.SelectMany(root => root.Fields.OrEmpty().Cast<BirGraphValue>()
            .Concat(root.Types.OrEmpty().SelectMany(type => type.Fields.OrEmpty()))
            .Concat(root.RefTypes.OrEmpty()));

    // Complete custody on the SAME current/explicitly retired occurrences.
    // Native selection, physical refresh, materialization and renaming already
    // happened at their owning clocks. This is validation, never re-admission.
    internal void CompleteSourceContinuation(IReadOnlyList<BirFileDeclaration> roots,
        AliasDeclarationTransitions aliases, SourceDeclarationProjection declarations)
    {
        ArgumentNullException.ThrowIfNull(declarations);
        if (!_sourceContinuationPending)
            throw new InvalidOperationException("Source generic policy already completed its owning continuation");
        var expected = _pendingNativeStorage
            ?? throw new InvalidOperationException("Source native locations were not prepared for their continuation");
        foreach (var root in roots) declarations.RequireOccurrence(root);
        aliases?.ValidateSourceContinuations(roots);
        if (aliases?.HasTransitions == true)
            foreach (var field in _sourceNativeStorage.OfType<BirFieldDeclaration>()) aliases.ValidateNativeField(field);
        var matched = new HashSet<FieldDefinitionIdentity>();
        void BindNative(BirGraphValue actual)
        {
            if (actual.LocalFieldDefinition is not { } identity || !expected.TryGetValue(identity, out var selected)) return;
            if (!ReferenceEquals(selected, actual))
                throw new InvalidOperationException("Native source storage changed its exact continuing origin");
            declarations.RequireOccurrence(actual);
            if (!IsNativeField(actual) || !matched.Add(identity))
                throw new InvalidOperationException("Native storage selection was not carried through its owning continuation");
        }
        foreach (var actual in NativeStorageOccurrences(roots)) BindNative(actual);
        foreach (var owner in declarations.RetiredTypes)
        {
            var actual = (BirGraphValue)owner;
            declarations.RequireOccurrence(actual);
            if (!declarations.IsRetired(actual))
                throw new InvalidOperationException("Native owner is not inside its reported retired forest");
            foreach (var field in owner.Fields.OrEmpty()) BindNative(field);
        }
        if (aliases != null)
            foreach (var (_, field) in aliases.RetiredFields)
            {
                if (!_sourceNativeStorage.Contains(field)) continue;
                declarations.RequireOccurrence(field);
                if (!declarations.IsRetired(field))
                    throw new InvalidOperationException("Native field is not inside its reported retired forest");
                BindNative(field);
            }
        if (matched.Count != expected.Count)
            throw new InvalidOperationException("A selected native source declaration is absent from its owning continuation");
        CompleteRefreshedNativeLocations(roots, declarations);
        _sourceNativeStorage.Clear();
        _pendingNativeStorage = null;
        _sourceContinuationPending = false;
    }
}
