using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SharedSyntheticSynthesis
{
    // Source declarations remain the actual owning occurrences. This pass only
    // appends representation declarations and consumes the explicit cell registry.
    public static void Apply(BirFileDeclaration file, ReferenceMetadataIndex refs,
        ICollection<CellStorage> sharedCells = null,
        Action<BirRefTypeDeclaration, BirFieldDeclaration> materializedStorage = null,
        HostedDefinitionOrigins origins = null)
    {
        if (!file.Types.HasValue) file.Types = Array.Empty<IBirTypeDeclaration>();
        var present = file.Types.Value.Where(type => type.Name.HasValue)
            .Select(type => type.Name.Value).ToHashSet(StringComparer.Ordinal);
        if (file.RefTypes.HasValue)
        {
            var specs = new Dictionary<string, RefCellSpec>(StringComparer.Ordinal);
            foreach (var declaration in file.RefTypes.Value)
                if (declaration.Name.HasValue && declaration.Elem.HasValue)
                {
                    var spec = new RefCellSpec(declaration);
                    spec.Bind(declaration.TypeParams.Value);
                    specs.Add(spec.Name, spec);
                }

            var live = CollectCellUses(file);
            foreach (var spec in specs.Values)
            {
                // A possible cell in an inline hint is not a live heap allocation.
                if (!live.Contains(spec.Name)
                    && FieldLegality.Classify(spec.Elem, refs.IsByRefLikeFqn, out _) == FieldRejection.ByRefLike)
                    continue;
                if (!present.Add(spec.Name)) continue;
                var cell = BuildRefCell(spec, out var storageField);
                origins?.MaterializeCell(spec.Declaration, cell, storageField, cell.Ctors.Value.Single());
                materializedStorage?.Invoke(spec.Declaration, storageField);
                var position = file.Pos.OrDefault();
                ClosureSynthesis.RecordCaptureLegality(spec.Name,
                    cell.Fields.Value.Select(field => (field.Name.Value, field.Type.Value)),
                    FieldLegality.PosPrefix(position?.F.OrDefault(), position?.L.HasValue == true ? position.L.Value : null),
                    "<file>", refs);
                file.Types = file.Types.Value.Append(cell).ToArray();
                sharedCells?.Add(new CellStorage(spec.Name, "v", 0));
            }
            file.RefTypes = default;
        }

        DropSyntheticTypeArgs(file);
    }

    // A cell is one physical declaration per producer. Every body that names it,
    // local or carried into another module, selects its single constructor and
    // its storage field by these identities.
    internal static string CellConstructorId(string cell) => DeclarationIdentityBinding.PhysicalOnlyId(cell, "cell-constructor");
    internal static string CellStorageId(string cell) => DeclarationIdentityBinding.PhysicalOnlyId(cell, "cell-storage");

    // kotc allocates a cell by naming the registry entry, and an inline capture
    // that may have to allocate one later names the same entry. Select the cell's
    // constructor at the input boundary, before a default or inline body is
    // captured, so a consumer of either never derives it from a cell's name.
    internal static void SelectCellConstructions(IEnumerable<BirFileDeclaration> files)
    {
        // An in-module default can construct a cell registered in a different file.
        var cells = files.SelectMany(file => file.RefTypes.OrEmpty()).Where(cell => cell.Name.HasValue)
            .Select(cell => cell.Name.Value).ToHashSet(StringComparer.Ordinal);
        if (cells.Count == 0) return;
        foreach (var file in files) file.Visit(node => {
            if (node is BirNew { Type.Value: TypeNode.Fqn { DeclarationAssembly: null } owner } construction
                && cells.Contains(owner.Name))
            {
                if (construction.ConstructorDeclarationId.HasValue || construction.LocalCtorIndex.HasValue)
                    throw new InvalidOperationException($"bir2cir: cell construction of '{owner.Name}' already selects a constructor");
                construction.ConstructorDeclarationId = CellConstructorId(owner.Name);
            }
            if (node is BirInlineCapture capture
                && capture.SharedCellType.OrDefault() is TypeNode.Fqn { DeclarationAssembly: null } shared
                && cells.Contains(shared.Name))
                capture.SharedCellConstructorId = CellConstructorId(shared.Name);
        });
    }

    internal static string CharSequenceSlotId(string slot)
        => DeclarationIdentityBinding.PhysicalOnlyId(CharSeq, "canonical-slot:" + slot);

    internal static void MaterializeCharSequence(IReadOnlyList<BirFileDeclaration> files, bool publishSharedDefinitions,
        ReferenceMetadataIndex references = null)
    {
        // There is one canonical TypeDef per image regardless of how many source
        // files use it. Do not leave the emitter to collapse duplicate templates.
        var owner = files.FirstOrDefault(ReferencesCharSequence);
        if (owner == null) return;
        if (files.SelectMany(file => file.Types.OrEmpty()).Any(type => type.Name.OrDefault() == CharSeq))
            throw new InvalidOperationException("bir2cir: the canonical CharSequence declaration is already present");
        var definition = BuildCharSequence(publishSharedDefinitions);
        owner.Types = owner.Types.OrEmpty().Append(definition).ToArray();
        var imported = !publishSharedDefinitions && references?.SelectSharedRuntimeType(CharSeq) != null;
        var slots = new Dictionary<string, (string Role, BirFunctionDeclaration Local, string Id, MemberRefNode Reference)>(
            StringComparer.Ordinal);
        foreach (var slot in definition.Methods.Value)
        {
            var role = RuntimeMethodDefinitions.IdentityOf(slot).CompilerOverrideKey;
            if (!imported)
            {
                slots.Add(role, (role, slot, null, null));
                continue;
            }
            var operation = slot.PropertyAccessor.OrDefault() is { } accessor
                ? KotlinPropertyAccessors.PhysicalName(slot.PropertyName.Value, accessor)
                : slot.Name.Value;
            var method = references.SelectStdlibExport(CharSeq, operation, isStatic: false)
                ?? throw new InvalidOperationException($"bir2cir: no selected shared interface slot for '{role}'");
            // Source calls carry the canonical role. Published inline bodies already
            // carry its MethodDef identity. Both select the same operation and CLR link.
            var id = ReferenceMetadataReader.ReadMethodDefinitionId(method);
            var reference = ClrMemberReferences.MethodOnPhysicalOwner(references, null, method, method.DeclaringType, []);
            slots.Add(role, (role, slot, id, reference));
            slots.Add(id, slots[role]);
        }
        foreach (var file in files) file.Visit(node => {
            if (imported && node is BirOverride edge
                && edge.PhysicalDeclarationId.OrDefault() is { } key && slots.TryGetValue(key, out var target))
                edge.PhysicalDeclarationId = target.Id;
            if (node is not BirCallInstance call || call.DeclarationId.OrDefault() is not { } id
                || !slots.TryGetValue(id, out var selected)) return;
            if (imported)
                call.MemberRef = BirMemberReference.FromPhysical(selected.Reference);
            else call.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(selected.Local);
            call.Target = call.Target.ConsumeDeclaration() with { TextSlot = selected.Role };
        });
    }

    readonly record struct TvKey(string Scope, int Index);

    sealed class RefCellSpec
    {
        internal BirRefTypeDeclaration Declaration { get; }
        internal string Name { get; }
        internal TypeNode Elem { get; }
        internal OptionalField<SourceTypeFacts> KotlinFacts { get; }
        internal OptionalField<bool> NativeLocation { get; }
        internal List<TvKey> Free { get; } = new();
        internal Dictionary<TvKey, TypeNode[]> Bounds { get; } = new();

        internal RefCellSpec(BirRefTypeDeclaration declaration)
        {
            Declaration = declaration;
            Name = declaration.Name.Value;
            Elem = BirGraphValue.CopyType(declaration.Elem.Value);
            KotlinFacts = declaration.KotlinSupertypesPre.HasValue ? declaration.KotlinSupertypesPre : default;
            NativeLocation = declaration._nativeLocation;
            AddFreeTvs(Elem, Free);
            Sort();
        }

        internal void Bind(BirTypeParameter[] parameters)
        {
            for (var index = 0; index < parameters.Length; index++)
                if (!Free.Contains(new TvKey("type", index))) Free.Add(new("type", index));
            if (KotlinFacts.OrDefault()?.NullableFrame is { } frame && frame.PhysicalArity != parameters.Length)
                throw new InvalidOperationException("Ref-cell frame does not match its physical parameters");
            for (var index = 0; index < Free.Count; index++)
            {
                var key = Free[index];
                if (key.Scope != "type" || key.Index < 0 || key.Index >= parameters.Length)
                    throw new InvalidOperationException(
                        $"ref-cell `{Name}` cannot resolve declared {key.Scope} type parameter #{key.Index}");
                var bounds = parameters[key.Index].Constraints.OrEmpty().Select(BirGraphValue.CopyType).ToArray();
                Bounds.Add(key, bounds);
                foreach (var bound in bounds) AddFreeTvs(bound, Free);
            }
            Sort();
        }

        void Sort() => Free.Sort((left, right) => {
            var scope = StringComparer.Ordinal.Compare(left.Scope, right.Scope);
            return scope != 0 ? scope : left.Index.CompareTo(right.Index);
        });

        internal TypeNode ElementInFrame() => RemapTvs(Elem, Positions());
        internal Dictionary<TvKey, int> Positions() => Free.Select((key, index) => (key, index))
            .ToDictionary(entry => entry.key, entry => entry.index);
    }

    static void AddFreeTvs(TypeNode type, List<TvKey> free)
        => BirGraphNameFields.VisitTypeNodes(type, node => {
            if (node is not TypeNode.Tv variable) return;
            var key = new TvKey(variable.Scope, variable.I);
            if (!free.Contains(key)) free.Add(key);
        });

    static TypeNode RemapTvs(TypeNode type, IReadOnlyDictionary<TvKey, int> positions)
        => TypedExecutableFrames.RewriteType(type, variable => positions.TryGetValue(new(variable.Scope, variable.I), out var index)
            ? new TypeNode.Tv("type", index) : null);

    static BirClassDefinition BuildRefCell(RefCellSpec spec, out BirFieldDeclaration storageField)
    {
        var positions = spec.Positions();
        var parameters = spec.Free.Select((key, index) => {
            var parameter = new BirTypeParameter { Name = "T" + index };
            if (spec.Bounds[key].Length != 0)
                parameter.Constraints = spec.Bounds[key].Select(bound => RemapTvs(bound, positions)).ToArray();
            return parameter;
        }).ToArray();
        var self = new TypeNode.Fqn(spec.Name, spec.Free.Count == 0 ? null : Enumerable.Range(0, spec.Free.Count)
            .Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray());
        storageField = new BirFieldDeclaration {
            Name = "v", Type = spec.ElementInFrame(), _nativeLocation = spec.NativeLocation,
            LocalFieldDefinition = spec.Declaration.LocalFieldDefinition,
        };
        var initialValue = new BirParameter { Name = "v", Type = spec.ElementInFrame() };
        return new BirClassDefinition {
            Name = spec.Name, Kind = "class", Generated = true, Abstract = false, Vis = "public",
            TypeParams = parameters, Base = OptionalField<TypeNode>.Null, Interfaces = Array.Empty<TypeNode>(),
            KotlinSupertypesPre = spec.KotlinFacts,
            Fields = new[] { storageField },
            Ctors = new[] { new BirConstructor {
                DeclarationId = CellConstructorId(spec.Name),
                Params = new[] { initialValue },
                BaseArgs = OptionalField<IBirExpression[]>.Null, ThisArgs = OptionalField<IBirExpression[]>.Null, Vis = "public",
                Body = new IBirStatement[] { LocalFieldDefinitions.Select(new BirSetField {
                    OwnerType = self, Recv = new BirThis(), Name = "v", Value = new BirLocal { Binding = initialValue.Binding },
                }, storageField) },
            } },
            Methods = Array.Empty<BirFunctionDeclaration>(),
        };
    }

    static BirInterfaceDefinition BuildCharSequence(bool publishSharedDefinitions)
    {
        var integer = new TypeNode.Fqn("kotlin.Int");
        BirFunctionDeclaration Method(string name, TypeNode result, params BirParameter[] parameters) => new() {
            Name = name, Static = false, Override = false, Virtual = true, Abstract = true,
            Vis = "public", Params = parameters, Ret = result, Body = Array.Empty<IBirStatement>(),
        };
        var length = Method("length", integer);
        length.PropertyName = "length";
        length.PropertyAccessor = "get";
        length.PropertyAssociation = "charsequence-length";
        var definition = new BirInterfaceDefinition {
            Name = CharSeq, Kind = "interface", Generated = true, Base = OptionalField<TypeNode>.Null,
            Fields = Array.Empty<BirFieldDeclaration>(), Ctors = Array.Empty<BirConstructor>(),
            Methods = new[] {
                length,
                Method("get", new TypeNode.Fqn("kotlin.Char"), new BirParameter { Name = "index", Type = integer }),
                Method("subSequence", new TypeNode.Fqn(CharSeq), new BirParameter { Name = "startIndex", Type = integer },
                    new BirParameter { Name = "endIndex", Type = integer }),
            },
            Properties = new[] { new BirPropertyDeclaration {
                Name = "length", Type = integer, KotlinAccessors = new[] { "get" }, PropertyAssociation = "charsequence-length",
            } },
            KotlinType = new TypeNode.Fqn("kotlin.CharSequence"),
        };
        foreach (var method in definition.Methods.Value)
        {
            var key = CharSequenceSlotId(method.Name.Value);
            RuntimeMethodDefinitions.IdentityOf(method).CompilerOverrideKey = key;
            if (publishSharedDefinitions) RoundtripMetadata.PublishPhysicalMethodDefinition(method, key);
        }
        if (publishSharedDefinitions)
        {
            // This compiler-owned interface is authored independently in both
            // stdlib images. Publish the same definition roles without admitting
            // these synthesized slots to the Kotlin declaration table.
            RoundtripMetadata.RecordTypeDefinition(definition, CharSeq, "canonical-interface");
        }
        return definition;
    }

    static HashSet<string> CollectCellUses(BirFileDeclaration file)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        Walk(file);
        return names;
        void Walk(BirGraphValue node)
        {
            if (node is BirRefTypeDeclaration) return;
            node.VisitOwnTypeFields((field, type) => {
                // This is a possible capture-cell hint, not an allocation/use.
                if (field == "sharedCellType") return;
                BirGraphNameFields.VisitTypeNodes(type, typeNode => {
                    if (typeNode is TypeNode.Fqn named) names.Add(named.Name);
                });
            });
            node.VisitChildren(Walk);
        }
    }

    static bool ReferencesCharSequence(BirFileDeclaration file)
    {
        var found = false;
        foreach (var method in file.Methods.OrEmpty()) Walk(method);
        foreach (var field in file.Fields.OrEmpty()) Walk(field);
        foreach (var type in file.Types.OrEmpty()) Walk((BirGraphValue)type);
        return found;
        void Walk(BirGraphValue node)
        {
            if (found) return;
            node.VisitStringFields(value => found |= value == CharSeq);
            node.VisitChildren(Walk);
        }
    }

    public static void DropSyntheticTypeArgs(BirGraphValue node)
    {
        node.ClearSyntheticFrameFacts();
        node.VisitChildren(DropSyntheticTypeArgs);
    }
}
