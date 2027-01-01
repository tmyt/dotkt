using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Toolchain;

// One binding-owned policy for both demand analysis and type materialization. Compiler-owned generic
// applications use their declared frame; readonly aliases retain the same face in ordinary and nested slots.
sealed partial class GenericRepresentationPolicy
{
    internal const string PhysicalDeclarationSignatureKey = "_physicalDeclarationSignature";
    // The reference alias spellings, read key by key, under this module's own overrides (null: the module emits the
    // owner, so it has no alias).
    readonly IReadOnlyDictionary<string, string> _referenceAliases;
    readonly Dictionary<string, string> _aliasOverrides = new(StringComparer.Ordinal);
    readonly ReferenceMetadataIndex _references;
    internal TypeNode.Fqn ArrayStorageType => (_references
        ?? throw new InvalidOperationException("Array storage requires the configured CLR platform")).ArrayStorageType;
    readonly HashSet<string> _localOwners = new(StringComparer.Ordinal);
    readonly HashSet<string> _localNativeSlotOwners = new(StringComparer.Ordinal);
    readonly Dictionary<string, (string Visibility, string Enclosing)> _sourceVisibility = new(StringComparer.Ordinal);
    IReadOnlyDictionary<string, SupertypeGraph.Def> _sourceHierarchy = new Dictionary<string, SupertypeGraph.Def>();
    readonly HashSet<string> _existentialOwners = new(StringComparer.Ordinal);
    readonly HashSet<FieldDefinitionIdentity> _nativeFields = new();
    readonly Func<TypeNode, bool> _erasesRuntimeBound;
    bool _sourceContinuationPending;

    GenericRepresentationPolicy(IReadOnlyDictionary<string, string> aliases,
        ReferenceMetadataIndex references, bool sourceOwned, Func<TypeNode, bool> erasesRuntimeBound = null)
    {
        _referenceAliases = aliases;
        _references = references;
        _sourceContinuationPending = sourceOwned;
        _erasesRuntimeBound = erasesRuntimeBound;
    }

    public GenericRepresentationPolicy(IReadOnlyDictionary<string, string> aliases,
        ReferenceMetadataIndex references = null)
        : this(aliases, references, sourceOwned: false) { }

    // The current physical inventory can grow without granting source carrier
    // eligibility. Source preparation and its owning continuation share this set.
    internal void RegisterCurrentPhysicalOwners(IEnumerable<string> names, IReadOnlyDictionary<string, string> aliases)
    {
        foreach (var name in names)
            if (_localOwners.Add(name)) _aliasOverrides[ReferenceMetadataIndex.BareOwnerFqn(name)] = null;
        foreach (var (name, target) in aliases) _aliasOverrides[name] = target;
    }

    // The alias of an unscoped owner spelling: a local declaration or compiler vocabulary. A scoped owner node reads
    // its selected declaration through BindingAlias(TypeNode.Fqn).
    string UnscopedBindingAlias(string owner) => owner == null ? null
        : _aliasOverrides.TryGetValue(ReferenceMetadataIndex.BareOwnerFqn(owner), out var local) ? local
        : _referenceAliases.GetValueOrDefault(ReferenceMetadataIndex.BareOwnerFqn(owner));

    internal string BindingAlias(TypeNode.Fqn owner) => owner switch {
        { Assembly: null, KotlinAssembly: not null, ProducerRelative: not true } => _references?.SelectedKotlinType(owner).Alias,
        { DeclarationAssembly: null, ProducerRelative: not true } => UnscopedBindingAlias(owner.Name),
        _ => null,
    };

    internal NullableRepresentationFrame ScopedApplicationFrame(TypeNode.Fqn owner, bool retainPhysicalOrder) =>
        _references?.ScopedApplicationFrame(owner, retainPhysicalOrder);

    // The late refresh consumes selected declaration vectors, not inferred
    // operand types. Keep its precedence independent of the early source reader.
    static T NativeRefreshParameters<T>(T shapes, T signature, T memberSignature, T argumentTypes) where T : class
        => shapes ?? signature ?? memberSignature ?? argumentTypes;

    static bool NativeRefreshCall(string kind) => kind is "callStatic" or "callInstance" or "constrainedCall"
        or "callLocal" or "new" || ClrBoundNode.IsAny(kind);

    static bool NativeRefreshAddress(TypeNode parameter) => SignatureValueTypes.Of(parameter) is TypeNode.ByRef;

    bool IsNativeFieldUse(BirGraphValue field) =>
        field.LocalFieldDefinition is { } identity && _nativeFields.Contains(identity);

    internal bool IsNativeField(BirGraphValue node) => node switch {
        BirFieldDeclaration field => field._nativeLocation.OrDefault(),
        BirRefTypeDeclaration cell => cell._nativeLocation.OrDefault(),
        BirFieldGet field => field._nativeLocation.OrDefault() || IsNativeFieldUse(field),
        BirStaticFieldGet field => field._nativeLocation.OrDefault() || IsNativeFieldUse(field),
        BirSetField field => IsNativeFieldUse(field),
        _ => false,
    };

    void MarkNativeStorage(BirGraphValue declaration)
    {
        switch (declaration)
        {
            case BirFieldDeclaration field: field._nativeLocation = true; break;
            case BirRefTypeDeclaration cell: cell._nativeLocation = true; break;
            default: throw new InvalidOperationException("Native storage requires a field or capture declaration");
        }
        _nativeFields.Add(LocalFieldDefinitions.IdentityOf(declaration));
    }



    internal bool UsesLocalNativeSlots(string owner) => owner != null && _localNativeSlotOwners.Contains(owner);
    internal bool HasLocalNativeSlots => _localNativeSlotOwners.Count != 0;


    readonly record struct StorageOwnerFacts(bool KotlinSlots, bool NativeSlots, bool Local, Type Definition, string Alias);

    // Resolve the declaration before consulting any representation policy. In
    // particular neither a local namesake nor a binding alias may supply facts
    // for an exact reference. Assembly is already a physical type application;
    // KotlinAssembly still denotes the producer's semantic surface.
    StorageOwnerFacts StorageOwner(TypeNode.Fqn owner)
    {
        if (owner.DeclarationAssembly != null)
        {
            if (_references == null) return default;
            var selected = _references.DescribeSelectedType(owner);
            var alias = owner.KotlinAssembly != null ? selected.ClrAlias : null;
            var kotlinSlots = selected.KotlinAbi && alias == null;
            return new(kotlinSlots, !kotlinSlots, false, selected.Definition, alias);
        }
        return UnscopedStorageOwner(owner.Name);
    }

    StorageOwnerFacts UnscopedStorageOwner(string name)
    {
        var localOwner = _localOwners.Contains(name);
        var physical = UnscopedBindingAlias(name);
        if (physical == null && _references?.TryResolveClrOwner(new TypeNode.Fqn(name), out var target, out _) == true)
            physical = target;
        var nativeSlots = UsesLocalNativeSlots(name) || physical != null;
        return new(!nativeSlots && (localOwner || _references?.HasDotKtOwner(name) == true), nativeSlots,
            localOwner, null, physical);
    }

    internal bool OwnsValueSlots(TypeNode.Fqn owner) => owner != null && StorageOwner(owner).KotlinSlots;

    internal bool UsesNativeOwnerSlots(TypeNode.Fqn owner) => owner != null && StorageOwner(owner).NativeSlots;

    internal bool HasNativeConstraint(TypeNode.Fqn bound) => HasNativeConstraint(bound, StorageOwner(bound));

    bool HasNativeConstraint(TypeNode.Fqn bound, StorageOwnerFacts facts) => facts.NativeSlots || bound.Assembly != null
        || bound.DeclarationAssembly == null && !facts.Local && _references?.ResolveNetType(bound) != null;

    internal bool UsesNativeSupertypeSlots(TypeNode.Fqn application)
    {
        var facts = StorageOwner(application);
        return !facts.KotlinSlots && HasNativeConstraint(application, facts);
    }

    // A binding alias accepts Kotlin storage arguments. Its contravariant
    // input face already accepts the ordinary view: storage either keeps the
    // argument (including value types) or widens a reference to its carrier.
    // An invariant or output face needs the ordinary argument independently.
    // An explicitly implemented CLR construction always keeps its exact slots.
    internal IEnumerable<int> NominalSupertypeInputs(TypeNode.Fqn application)
    {
        if (application.Args is not { Length: > 0 } arguments || !UsesNativeSupertypeSlots(application)) yield break;
        var formals = IsBindingAlias(application) ? _references?.PhysicalOwnerDefinition(application)?.GetGenericArguments() : null;
        for (var i = 0; i < arguments.Length; i++)
            if (arguments[i] is TypeNode.Tv { Scope: "type" } slot
                && (formals?.Length != arguments.Length ||
                    (formals[i].GenericParameterAttributes & System.Reflection.GenericParameterAttributes.Contravariant) == 0))
                yield return slot.I;
    }

    internal TypeNode StorageConstraint(TypeNode.Fqn bound)
    {
        if (bound.Assembly != null) return bound;
        var facts = StorageOwner(bound);
        if (facts.KotlinSlots && bound.Args is { Length: > 0 })
            return bound with { Args = bound.Args.Select(_ => (TypeNode)new TypeNode.Star()).ToArray() };
        return facts.KotlinSlots || HasNativeConstraint(bound, facts) ? bound : null;
    }

    // The storage witness for a semantic generic Kotlin application is an
    // existential interface even when the authored declaration is a class.
    bool IsNominalStorageBound(TypeNode bound)
    {
        if (bound is not TypeNode.Fqn named) return false;
        var facts = StorageOwner(named);
        if (named.Assembly == null && facts.KotlinSlots && named.Args is { Length: > 0 }) return false;
        // An aliased owner's kind is its declared CLR target's, selected in the declaration's provider.
        if (facts.Alias != null) return _references?.PhysicalOwnerDefinition(named) is { IsClass: true };
        if (facts.Definition != null) return facts.Definition.IsClass;
        return _sourceHierarchy.TryGetValue(named.Name, out var local) ? local.Kind == "class"
            : _references?.IsClassType(named) == true;
    }

    // A native generic argument needs one witness for the conjunction, even
    // when the Kotlin declaration has only interface bounds. Publish that
    // storage demand so a generic caller can forward it without a value operand.
    internal bool HasJointStorageBounds(TypeNode[] bounds, bool nativeApplication = false)
    {
        var proofs = bounds.OfType<TypeNode.Fqn>().Where(b => !IsNominalStorageBound(b) &&
            CanReferenceStorageProof(b)).Distinct().Take(2).Count();
        return proofs != 0 && (bounds.Any(IsNominalStorageBound) || nativeApplication && proofs == 2);
    }

    // A virtual implementation may be compiled after the declaring assembly. When a
    // class bound is separated from multiple storage-safe interface proofs, publish
    // one storage witness for their conjunction independently of the current body.
    internal bool NeedsVirtualStorageWitness(IEnumerable<TypeNode.Fqn> constraints)
    {
        var bounds = constraints.Select(StorageConstraint)
            .Where(bound => bound != null).Distinct().ToArray();
        if (!bounds.Any(IsNominalStorageBound)) return false;
        // An interface can supply both proofs through inheritance. The virtual
        // convention must not depend on whether its parents were spelled out.
        var contracts = bounds.OfType<TypeNode.Fqn>().Where(b => !IsNominalStorageBound(b)
            && !NeedsNativeWitness(b) && CanReferenceStorageProof(b)).ToArray();
        return SupertypeGraph.Reachable(new SupertypeGraph.Def { Interfaces = contracts }, _sourceHierarchy, _references, sourceFrames: true)
            .Where(edge => edge.isInterface).Select(edge => StorageConstraint(edge.spec)).OfType<TypeNode.Fqn>()
            .Where(proof => !NeedsNativeWitness(proof) && CanReferenceStorageProof(proof))
            .Distinct().Take(2).Count() == 2;
    }

    // Only the platform Enum and ValueType class constraints admit value
    // arguments. A namesake in another assembly is an ordinary class bound.
    internal bool AdmitsValueArgument(TypeNode.Fqn classBound) =>
        classBound.Name is "System.Enum" or "System.ValueType" &&
        (classBound.DeclarationAssembly != null || !_localOwners.Contains(classBound.Name)) &&
        _references?.ResolvesToCoreType(classBound.Name, classBound.DeclarationAssembly) == true;

    // A source constraint can survive in metadata without belonging to the
    // shipped callable's proof frame. Classify roles using the selected CLR
    // representation, without changing the constraint emitted in either image.
    internal bool IsMethodProofBound(TypeNode bound) => _erasesRuntimeBound?.Invoke(bound) != true;

    // An entry cannot know which native application its next implementation
    // will construct. A projected value can be unrelated to its nominal class
    // witness. Even a single storage-safe interface can require a material
    // argument when a dependent virtual slot is reached through that bound.
    internal bool NeedsOpenMethodStorage(IEnumerable<TypeNode.Fqn> constraints)
    {
        foreach (var constraint in constraints)
        {
            if (!IsMethodProofBound(constraint) || StorageConstraint(constraint) is not TypeNode.Fqn bound) continue;
            if (FBoundStarProjectionErasure.IsReferenceRoot(bound, _references) || AdmitsValueArgument(bound))
                continue;
            if (IsNominalStorageBound(bound) || HasOpenStorageInterfaceProof(bound)) return true;
        }
        return false;
    }

    internal bool HasOpenStorageInterfaceProof(TypeNode.Fqn bound)
    {
        bool InterfaceProof(TypeNode.Fqn candidate)
        {
            if (!IsMethodProofBound(candidate)) return false;
            var facts = StorageOwner(candidate);
            var isInterface = candidate.DeclarationAssembly != null || facts.Alias != null
                ? _references?.PhysicalOwnerDefinition(candidate)?.IsInterface == true
                : _sourceHierarchy.TryGetValue(candidate.Name, out var source) ? source.Kind == "interface"
                    : _references?.IsInterfaceType(candidate) == true;
            return isInterface && !NeedsNativeWitness(candidate) && CanReferenceStorageProof(candidate);
        }
        return InterfaceProof(bound) || StorageAncestors(bound).Any(parent => parent.IsInterface
            && StorageConstraint(parent.Type) is TypeNode.Fqn proof && InterfaceProof(proof));
    }

    // Closed native interfaces (and invariant native applications even when open)
    // are proven by the native argument, not by the Kotlin value's storage type.
    internal bool NeedsNativeWitness(TypeNode proof)
    {
        if (proof is not TypeNode.Fqn { Args.Length: > 0 } named || !HasNativeConstraint(named)
            || _references?.IsInterfaceType(named) != true || !CanReferenceStorageProof(named)) return false;
        if (_references.IsInvariantForeignConstruction(named)) return true;
        var dependent = false;
        BirGraphNameFields.VisitTypeNodes(named, t => dependent |= t is TypeNode.Tv or TypeNode.Star or TypeNode.Projection);
        return !dependent;
    }

    internal IEnumerable<TypeNode> InheritedNativeWitnesses(TypeNode bound)
    {
        if (bound is not TypeNode.Fqn named) yield break;
        var start = new SupertypeGraph.Def { Base = named };
        foreach (var (parent, isInterface) in SupertypeGraph.Reachable(start, _sourceHierarchy, _references, sourceFrames: true))
            if (isInterface && NeedsNativeWitness(parent)) yield return parent;
    }

    internal bool JoinsNativeWitness(TypeNode bound) => NeedsNativeWitness(bound)
        || CanReferenceStorageProof(bound) && InheritedNativeWitnesses(bound).Any();

    internal IEnumerable<TypeNode> NativeProofsFromClass(TypeNode[] bounds) =>
        bounds.Where(IsNominalStorageBound).SelectMany(InheritedNativeWitnesses);

    // A planned local carrier has no TypeDef yet. Follow only the same edges
    // carrier realization retains, in the declaration's open frame. A closed
    // interface remains itself; a scoped imported carrier supplies CLR facts.
    IEnumerable<(TypeNode.Fqn Type, bool IsInterface)> StorageAncestors(TypeNode.Fqn bound)
    {
        if (bound.Assembly != null || !OwnsValueSlots(bound) || bound.Args is not { Length: > 0 }
            || SelectCarrier(bound) is not { } carrier)
            return SupertypeGraph.Reachable(new SupertypeGraph.Def { Base = bound }, _sourceHierarchy,
                _references, sourceFrames: true);
        return WalkCarrier(carrier, new HashSet<string>(StringComparer.Ordinal));

        TypeNode.Fqn SelectCarrier(TypeNode.Fqn type) =>
            type.DeclarationAssembly == null && _localOwners.Contains(type.Name)
                ? _existentialOwners.Contains(type.Name) ? type : null
                : _references?.TryReferenceExistentialCarrier(type, out var physical) == true ? physical : null;

        IEnumerable<(TypeNode.Fqn, bool)> WalkCarrier(TypeNode.Fqn type, HashSet<string> localVisited)
        {
            if (type.DeclarationAssembly != null || !_sourceHierarchy.TryGetValue(type.Name, out var local))
            {
                foreach (var edge in SupertypeGraph.Reachable(new SupertypeGraph.Def { Interfaces = [type] },
                    _sourceHierarchy, _references))
                    if (edge.spec != type) yield return edge;
                yield break;
            }
            if (!localVisited.Add(type.Name)) yield break;
            var baseContracts = SupertypeGraph.Reachable(new SupertypeGraph.Def { Base = local.Base }, _sourceHierarchy, _references);
            foreach (var (candidate, isInterface, copiedReferenceInterface) in
                FBoundStarProjectionErasure.CarrierAncestorCandidates(local.Base, local.Interfaces, baseContracts))
            {
                if (FBoundStarProjectionErasure.SelectCarrierAncestor(candidate, isInterface, copiedReferenceInterface,
                    this, SelectCarrier) is not { } selected) continue;
                if (selected.Existential)
                {
                    yield return (selected.Type, true);
                    foreach (var edge in WalkCarrier(selected.Type, localVisited)) yield return edge;
                }
                else
                    foreach (var edge in SupertypeGraph.Reachable(new SupertypeGraph.Def { Interfaces = [selected.Type] },
                        _sourceHierarchy, _references, sourceFrames: true)) yield return edge;
            }
        }
    }

    internal IEnumerable<(TypeNode Bound, bool Erased)> StorageBoundRows(TypeNode bound) =>
        StorageBoundRows(bound, includeInherited: false);

    internal IEnumerable<(TypeNode Bound, bool Erased)> StorageBoundRows(TypeNode bound, bool includeInherited)
    {
        // A CLR array witness and its Kotlin value need not have the same
        // interfaces. Keep the exact Array bound on the ordinary argument;
        // storage retains it for native dispatch, not as a CLR proof.
        if (_references?.IsArrayStorageType(bound) == true)
        {
            yield return (bound, true);
            yield break;
        }
        // A Kotlin value can use an existential storage type that implements no single
        // closed construction of this native interface. Its proof belongs to the native use.
        bool StorageProof(TypeNode proof) => CanReferenceStorageProof(proof) && !NeedsNativeWitness(proof);
        if (!IsNominalStorageBound(bound) && StorageProof(bound))
        {
            yield return (bound, false);
            if (!includeInherited) yield break;
        }
        else yield return (bound, true);
        if (bound is not TypeNode.Fqn named) yield break;
        foreach (var (parent, isInterface) in StorageAncestors(named))
            if (isInterface && StorageConstraint(parent) is { } proof && StorageProof(proof)) yield return (proof, false);
    }

    internal void SetStorageBounds(BirTypeParameter parameter, TypeNode[] bounds)
    {
        var rows = bounds.SelectMany(StorageBoundRows).ToArray();
        if (rows.Any(row => !row.Erased)) parameter.Constraints = rows.Where(row => !row.Erased).Select(row => row.Bound).Distinct().ToArray();
        if (rows.Any(row => row.Erased)) parameter.ErasedInnerConstraints = rows.Where(row => row.Erased).Select(row => row.Bound).ToArray();
    }

    // Published compiler-derived contracts must be usable by clients in
    // another assembly, including the arguments of a constructed type.
    internal bool CanReferenceStorageProof(TypeNode proof)
    {
        var accessible = true;
        BirGraphNameFields.VisitTypeNodes(proof, node => {
            if (!accessible || node is not TypeNode.Fqn named) return;
            if (named.DeclarationAssembly != null || !_localOwners.Contains(named.Name))
            {
                if (_references?.IsNonPublicStorageType(named) == true) accessible = false;
                return;
            }
            for (var owner = named.Name; owner != null && _sourceVisibility.TryGetValue(owner, out var scope); owner = scope.Enclosing)
                if (scope.Visibility is not (null or "public")) { accessible = false; break; }
        });
        return accessible;
    }

    internal bool OwnsMethodValueSlots(bool intrinsic, IEnumerable<TypeNode> overrideOwners) =>
        !intrinsic && !overrideOwners.Any(owner => !OwnsValueSlots(owner as TypeNode.Fqn));

    // A Kotlin binding alias owns its own value projection; merely overriding that
    // semantic surface does not select an exact imported CLR method signature.
    internal bool HasNativeMethodSignature(JsonObject declaration) =>
        HasNativeMethodSignature(declaration[PhysicalDeclarationSignatureKey]?.GetValue<bool>() == true,
            (declaration["attrs"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .Any(attribute => TypeJson.OwnerName(attribute["attr"]) == "kotlin.clr.ClrIntrinsic"),
            (declaration["overrides"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
                .Select(edge => TypeJson.Read(edge["owner"])));

    internal bool HasNativeMethodSignature(bool physicalSignature, bool intrinsic, IEnumerable<TypeNode> overrideOwners) =>
        physicalSignature || intrinsic || overrideOwners.Any(type => type is TypeNode.Fqn owner
                && !IsBindingAlias(owner)
                && !OwnsValueSlots(owner));

    internal bool IsBindingAlias(TypeNode.Fqn owner) => BindingAlias(owner) != null;

    // IR can copy an ancestor's attributes onto a fake override. They describe the
    // original intrinsic, not the native calling convention of the Kotlin declaration.
    internal bool HasNativeMethodSignature(BirFunctionDeclaration method) =>
        HasNativeMethodSignature(method._physicalDeclarationSignature.OrDefault(),
            !method.FakeOverride.OrDefault() && (method.Attrs.OrDefault() ?? []).Any(a => a.Attr.OrDefault() is TypeNode.Fqn { Name: "kotlin.clr.ClrIntrinsic" }),
            (method.Overrides.OrDefault() ?? []).Select(edge => edge.Owner.OrDefault()));

    internal static bool IsMutableListStorage(string binding) => binding == "System.Collections.Generic.List";

    static bool IsElementStorageBinding(string binding) =>
        IsMutableListStorage(binding) || binding == "System.Collections.ObjectModel.ReadOnlyCollection";
    internal bool UsesElementArguments(TypeNode.Fqn owner) => IsElementStorageBinding(BindingAlias(owner));

    internal NullableRepresentationFrame.Role ApplicationRole(TypeNode.Fqn owner, NullableRepresentationFrame.Role role) =>
        ApplicationRoleFor(BindingAlias(owner), role);

    static NullableRepresentationFrame.Role ApplicationRoleFor(string binding, NullableRepresentationFrame.Role role) =>
        IsElementStorageBinding(binding) ? role switch {
            NullableRepresentationFrame.Role.Ordinary => NullableRepresentationFrame.Role.Element,
            NullableRepresentationFrame.Role.Nullable => NullableRepresentationFrame.Role.NullableElement,
            _ => role,
        } : role;

    // Frame expansion must retain the source owner until declaration matching is complete. Lowering only a
    // call's type arguments here would compare CLR IReadOnlyList<T> with a selected Kotlin List<T> descriptor.
    // BirTypeLowering owns the eventual alias substitution for both positions.
    public TypeNode ProjectArgumentHead(TypeNode.Fqn source, bool storage)
    {
        // Generic storage (including collection elements) must hold both native
        // text and real implementers. Keep the ordinary classifier witness intact.
        if (!storage) return source;
        if (LogicalText.IsLogical(source) && source.ProducerRelative != true
            && (source.DeclarationAssembly != null || !_localOwners.Contains(source.Name) || _references?.CompilesStdlib == true))
            return new TypeNode.Fqn("object");
        return source.Assembly == null && OwnsValueSlots(source) && source.Args is { Length: > 0 }
            && (source.DeclarationAssembly == null && _localOwners.Contains(source.Name) ? _existentialOwners.Contains(source.Name)
                : _references?.TryReferenceExistentialCarrier(source, out _) == true)
            ? source with { Args = source.Args.Select(_ => (TypeNode)new TypeNode.Star()).ToArray() }
            : source;
    }

    public static void SelfTest()
    {
        SourcePolicySelfTest();
        NativeRefreshSelfTest();
        var heads = BirGraphDom.ReadBirFileDeclaration(JsonNode.Parse("""
        {"types":[
          {"kind":"class","name":"SourceHead","typeParams":[{"name":"T"}]},
          {"kind":"class","name":"GeneratedHead","generated":true,"typeParams":[{"name":"T"}]}]}
        """));
        var headPolicy = CreateSource(new[] { heads }, new Dictionary<string, string>(), null);
        var sequence = new TypeNode.Fqn("kotlin.CharSequence");
        var namesake = sequence with { Assembly = "Foreign" };
        if (headPolicy.ProjectArgumentHead(sequence, true) != new TypeNode.Fqn("object")
            || headPolicy.ProjectArgumentHead(sequence, false) != sequence
            || headPolicy.ProjectArgumentHead(namesake, true) != namesake)
            throw new InvalidOperationException("Only Kotlin CharSequence storage accepts native text and implementers");
        var headArguments = new TypeNode[] { new TypeNode.Tv("method", 0) };
        var sourceHead = new TypeNode.Fqn("SourceHead", headArguments);
        headPolicy.RegisterCurrentPhysicalOwners([sequence.Name], new Dictionary<string, string>());
        if (headPolicy.ProjectArgumentHead(sequence, true) != sequence)
            throw new InvalidOperationException("An unrelated local namesake must keep its own storage representation");
        var generatedHead = new TypeNode.Fqn("GeneratedHead", headArguments);
        if (headPolicy.ProjectArgumentHead(sourceHead, true)
                != new TypeNode.Fqn("SourceHead", new TypeNode[] { new TypeNode.Star() })
            || headPolicy.ProjectArgumentHead(sourceHead, false) != sourceHead
            || headPolicy.ProjectArgumentHead(generatedHead, true) != generatedHead)
            throw new InvalidOperationException("Storage heads must use only declaration-owned existential views");

        var fieldRoot = BirGraphDom.ReadBirFileDeclaration(JsonNode.Parse("""
        {"fileClass":"FieldFrames","types":[{"kind":"class","name":"FieldFrame","typeParams":[{"name":"T"}],
          "fields":[{"name":"native","sourceFieldId":"native-storage","type":{"t":"tv","scope":"type","i":0},
                     "attrs":[{"attr":{"t":"fqn","name":"kotlin.clr.ClrField"},"args":[]}]},
                    {"name":"ordinary","type":{"t":"tv","scope":"type","i":0}}],
          "methods":[{"name":"pass","params":[],"ret":{"t":"fqn","name":"kotlin.Unit"},"body":[
            {"k":"exprStmt","expr":{"k":"callStatic","target":{"kind":"kotlin","owner":null,"declarationId":"probe"},"sig":[{"t":"byRef","of":{"t":"tv","scope":"method","i":0}}],
             "typeArgs":[{"t":"tv","scope":"type","i":0}],"args":[
              {"k":"field","ownerType":{"t":"fqn","name":"FieldFrame","args":[{"t":"tv","scope":"type","i":0}]},
               "recv":{"k":"this"},"name":"native","sourceFieldId":"native-storage","memberType":{"t":"tv","scope":"type","i":0},
               "memberOwnerTypeParams":[{"name":"T"}]}]}}]}]}]}
        """));
        fieldRoot.Types = fieldRoot.Types.Value.Append(new BirClassDefinition {
            Kind = "class", Name = "FieldSingleton", Fields = new[] {
                new BirFieldDeclaration { Name = "INSTANCE", Static = true, Vis = "private", Type = new TypeNode.Fqn("kotlin.String") },
                new BirFieldDeclaration { Name = "INSTANCE", Static = true, Type = new TypeNode.Fqn("FieldSingleton") },
            },
        }).ToArray();
        LocalFieldDefinitions.BindSource(new[] { fieldRoot }, out _);
        var fieldPolicy = CreateSource(new[] { fieldRoot }, new Dictionary<string, string>(), null);
        NullableRepresentationMaterialization.Apply(new[] { fieldRoot }, _ => false, policy: fieldPolicy);
        var fieldOwner = (BirClassDefinition)fieldRoot.Types.Value[0];
        var addressedField = (BirFieldGet)((BirCallStatic)((BirExpressionStatement)fieldOwner.Methods.Value[0].Body.Value[0]).Expr.Value).Args.Value[0];
        if (fieldOwner.Fields.Value[0].Type.Value != new TypeNode.Tv("type", 0)
            || fieldOwner.Fields.Value[1].Type.Value != new TypeNode.Tv("type", 1)
            || addressedField.MemberType.Value != new TypeNode.Tv("type", 0)
            || ((TypeNode.Fqn)addressedField.OwnerType.Value).Args.Length != 2)
            throw new InvalidOperationException("Native field allocation changed an unrelated field or lost declaration correspondence");
        var importedAddressRoot = BirGraphDom.ReadBirFileDeclaration(JsonNode.Parse("""
          {"fileClass":"ImportedFieldAddresses","methods":[{"name":"pass","typeParams":[{"name":"T"}],
            "params":[{"name":"box","binding":0,"type":{"t":"fqn","name":"System.Runtime.CompilerServices.StrongBox`1","args":[{"t":"tv","scope":"method","i":0}]}}],"body":[
            {"k":"exprStmt","expr":{"k":"callStatic","target":{"kind":"kotlin","owner":null,"declarationId":"probe"},"shapeTypes":[{"t":"byRef","of":{"t":"tv","scope":"method","i":0}}],"args":[
              {"k":"field","ownerType":{"t":"fqn","name":"System.Runtime.CompilerServices.StrongBox`1","args":[{"t":"tv","scope":"method","i":0}]},
               "name":"Value","recv":{"k":"local","binding":0},"ret":{"t":"tv","scope":"method","i":0}}]}},
            {"k":"exprStmt","expr":{"k":"field","ownerType":{"t":"fqn","name":"System.Runtime.CompilerServices.StrongBox`1","args":[{"t":"tv","scope":"method","i":0}]},
             "name":"Value","recv":{"k":"local","binding":0},"ret":{"t":"tv","scope":"method","i":0}}}]}]}
          """));
        var importedBody = importedAddressRoot.Methods.Value[0].Body.Value;
        var addressedImport = (BirFieldGet)((BirCallStatic)((BirExpressionStatement)importedBody[0]).Expr.Value).Args.Value[0];
        var strongBox = typeof(System.Runtime.CompilerServices.StrongBox<>);
        var strongBoxAssembly = strongBox.Assembly;
        using var fieldReferences = ReferenceMetadataIndex.Build([strongBoxAssembly.Location]);
        using var fieldImage = new PEReader(System.IO.File.OpenRead(strongBoxAssembly.Location));
        addressedImport.OwnerType = ((TypeNode.Fqn)addressedImport.OwnerType.Value) with { Assembly = strongBoxAssembly.GetName().Name };
        addressedImport.NativeFieldKey = RawSignatureTypeProvider<object>.FieldKey(fieldImage.GetMetadataReader(),
            (FieldDefinitionHandle)MetadataTokens.Handle(strongBox.GetField("Value").MetadataToken));
        addressedImport.Name = "display-only";
        var importedPolicy = CreateSource(new[] { importedAddressRoot }, new Dictionary<string, string>(), fieldReferences);
        if (!importedPolicy.IsNativeField(addressedImport) || !addressedImport._nativeFieldAddress.OrDefault()
            || importedPolicy.IsNativeField((BirGraphValue)((BirExpressionStatement)importedBody[1]).Expr.Value))
            throw new InvalidOperationException("A selected referenced FieldDef address was lost or changed an ordinary value read");
        NullableRepresentationMaterialization.Apply(new[] { importedAddressRoot }, _ => false, policy: importedPolicy);
        if (addressedImport.Ret.Value != new TypeNode.Tv("method", 0))
            throw new InvalidOperationException("Referenced field address result lost its native witness frame");
        importedPolicy.PrepareSourceLocations([importedAddressRoot]);
        NetInteropBinding.BindProjectedField(addressedImport, fieldReferences, static owner => owner);
        if (addressedImport.NativeFieldKey.IsPresent || !addressedImport.MemberRef.HasValue)
            throw new InvalidOperationException("Projected field did not hand off to its bound FieldRef");
        var lateAddress = addressedImport with { _nativeFieldAddress = default, _nativeLocation = default };
        var intOwner = ReferenceMetadataIndex.ClrDefinitionType(typeof(int));
        var intDef = fieldReferences.ResolveSelectedType(intOwner);
        var literal = new BirStaticFieldGet { OwnerType = intOwner, Name = "display-only",
            FieldRef = BirMemberReference.FromPhysical(
                ClrMemberReferences.MetadataDeclaration(fieldReferences, intDef.GetField("MaxValue"), intOwner)) };
        var lateCall = new BirCallStatic { ShapeTypes = new TypeNode[] { new TypeNode.ByRef(new TypeNode.Tv("method", 0)),
            new TypeNode.ByRef(new TypeNode.Fqn("kotlin.Int")) }, Args = new IBirExpression[] { lateAddress, literal } };
        var importMethod = importedAddressRoot.Methods.Value[0];
        importMethod.Body = importMethod.Body.Value.Append(new BirExpressionStatement { Expr = lateCall }).ToArray();
        importedPolicy.RefreshPhysicalNativeLocations([importedAddressRoot]);
        if (!lateAddress._nativeFieldAddress.OrDefault() || literal._nativeFieldAddress.IsPresent)
            throw new InvalidOperationException("Physical address admission lost the selected field or admitted a literal");
        var companionFields = BirGraphDom.ReadBirFileDeclaration(JsonNode.Parse("""
        {"fileClass":"CompanionFieldFrames","fields":[
          {"name":"slot","static":true,"type":{"t":"fqn","name":"kotlin.String"},
           "companionReceiver":"{\"t\":\"fqn\",\"name\":\"First\"}",
           "attrs":[{"attr":{"t":"fqn","name":"kotlin.clr.ClrField"}}]},
          {"name":"slot","sourceFieldId":"second-storage","static":true,"type":{"t":"fqn","name":"kotlin.String"},
           "companionReceiver":"{\"t\":\"fqn\",\"name\":\"Second\"}"},
          {"name":"slot","static":true,"type":{"t":"fqn","name":"kotlin.String"},
           "companionReceiver":"{\"t\":\"fqn\",\"name\":\"Third\"}"},
          {"name":"slot","static":true,"type":{"t":"fqn","name":"kotlin.String"}}],
         "methods":[{"body":[{"k":"exprStmt","expr":{"k":"callStatic","target":{"kind":"kotlin","owner":null,"declarationId":"probe"},"sig":[{"t":"byRef","of":{"t":"fqn","name":"kotlin.String"}}],
          "args":[{"k":"byrefOf","inner":{"k":"staticField","ownerType":{"t":"fqn","name":"CompanionFieldFrames"},
           "name":"slot","sourceFieldId":"second-storage","companionReceiver":"{\"t\":\"fqn\",\"name\":\"Second\"}"}}]}}]}]}
        """));
        LocalFieldDefinitions.BindSource(new[] { companionFields }, out _);
        var companionPolicy = CreateSource(new[] { companionFields }, new Dictionary<string, string>(), null);
        foreach (var (index, native) in new[] { (0, true), (1, true), (2, false), (3, false) })
        {
            var field = companionFields.Fields.Value[index];
            var use = LocalFieldDefinitions.Select(new BirStaticFieldGet { OwnerType = new TypeNode.Fqn("CompanionFieldFrames"),
                Name = "slot", CompanionReceiver = field.CompanionReceiver }, field);
            if (companionPolicy.IsNativeField(field) != native || companionPolicy.IsNativeField(use) != native)
                throw new InvalidOperationException("Native companion storage selection leaked into a sibling field");
        }
        var nullableRead = BirGraphDom.ReadBirFileDeclaration(JsonNode.Parse("""
        {"types":[{"name":"NativeNullableRead","kind":"class","typeParams":[{"name":"T"}],"fields":[
          {"name":"value","sourceFieldId":"nullable-storage","type":{"t":"nullable","of":{"t":"tv","scope":"type","i":0}},
           "attrs":[{"attr":{"t":"fqn","name":"kotlin.clr.ClrField"}}]}],"methods":[
          {"name":"read","params":[],"ret":{"t":"nullable","of":{"t":"fqn","name":"kotlin.Any"}},
           "body":[{"k":"return","value":{"k":"field","ownerType":{"t":"fqn","name":"NativeNullableRead","args":[{"t":"tv","scope":"type","i":0}]},
             "name":"value","sourceFieldId":"nullable-storage","recv":{"k":"this"},"ret":{"t":"nullable","of":{"t":"tv","scope":"type","i":0}},
             "sty":{"t":"nullable","of":{"t":"tv","scope":"type","i":0}}}}]}]}]}
        """));
        LocalFieldDefinitions.BindSource(new[] { nullableRead }, out _);
        var readPolicy = CreateSource(new[] { nullableRead }, new Dictionary<string, string>(), null);
        NullableRepresentationMaterialization.Apply(new[] { nullableRead }, _ => false, policy: readPolicy);
        var readOwner = (BirClassDefinition)nullableRead.Types.Value[0];
        var physicalRead = (BirFieldGet)((BirReturn)readOwner.Methods.Value[0].Body.Value[0]).Value.Value;
        var physicalField = readOwner.Fields.Value[0].Type.Value;
        if (physicalField is not TypeNode.Tv || physicalRead.Ret.Value != physicalField || physicalRead.Sty.Value != physicalField)
            throw new InvalidOperationException("Native nullable field read lost its physical result frame");
        var policy = new GenericRepresentationPolicy(new Dictionary<string, string> {
            ["kotlin.collections.Map"] = "System.Collections.Generic.IDictionary",
            ["kotlin.collections.Collection"] = "System.Collections.Generic.IReadOnlyCollection",
            ["MutableStorage"] = "System.Collections.Generic.List",
            ["ReadOnlyStorage"] = "System.Collections.ObjectModel.ReadOnlyCollection",
        });
        if (!policy.UsesNativeOwnerSlots(new TypeNode.Fqn("kotlin.collections.Map`2"))
            || !policy.UsesNativeOwnerSlots(new TypeNode.Fqn("kotlin.collections.Collection`1"))
            || policy.UsesNativeOwnerSlots(new TypeNode.Fqn("Unrelated`1")))
            throw new InvalidOperationException("Native owner roles must use the selected alias identity, including exact metadata owners");
        if (!policy.UsesElementArguments(new TypeNode.Fqn("MutableStorage")) || !policy.UsesElementArguments(new TypeNode.Fqn("ReadOnlyStorage"))
            || policy.UsesElementArguments(new TypeNode.Fqn("kotlin.collections.Collection"))
            || policy.ApplicationRole(new TypeNode.Fqn("ReadOnlyStorage"), NullableRepresentationFrame.Role.Ordinary) != NullableRepresentationFrame.Role.Element
            || policy.ApplicationRole(new TypeNode.Fqn("ReadOnlyStorage"), NullableRepresentationFrame.Role.Nullable) != NullableRepresentationFrame.Role.NullableElement)
            throw new InvalidOperationException("Mutable and readonly native list storage must share element frames, not all collection interfaces");
        var arrayBacked = new ReferenceDotKtMetadata().Declare("Probe.Buffer`1", arity: 1, kotlin: true,
            sourceName: "Probe.Buffer", alias: "System.Collections.Generic.List");
        var nominal = new ReferenceDotKtMetadata().Declare("Probe.Buffer`1", arity: 1, kotlin: true,
            sourceName: "Probe.Buffer");
        using (var refs = ReferenceMetadataIndex.CatalogTestIndex(("ArrayBacked", arrayBacked), ("Nominal", nominal)))
        {
            var scopedPolicy = new GenericRepresentationPolicy(refs.Vocabulary.Aliases, refs);
            var buffer = new TypeNode.Fqn("Probe.Buffer", [new TypeNode.Fqn("System.String")]);
            var selected = buffer with { KotlinAssembly = "ArrayBacked" };
            if (!scopedPolicy.UsesElementArguments(selected)
                || scopedPolicy.UsesElementArguments(buffer with { KotlinAssembly = "Nominal" })
                || scopedPolicy.UsesElementArguments(buffer with { Assembly = "ArrayBacked" })
                || scopedPolicy.ApplicationRole(selected, NullableRepresentationFrame.Role.Ordinary) != NullableRepresentationFrame.Role.Element)
                throw new InvalidOperationException("An element representation policy borrowed a namesake's alias");
        }
        var root = BirGraphDom.ReadBirFileDeclaration(JsonNode.Parse("""
        {"fileClass":"BindingRoles","methods":[
          {"name":"choose","declarationId":"choose","typeParams":[{"name":"T"}],"params":[
            {"name":"array","binding":0,"type":{"t":"array","elem":{"t":"tv","scope":"method","i":0}}},
            {"name":"map","binding":1,"type":{"t":"fqn","name":"kotlin.collections.Map","args":[
              {"t":"fqn","name":"kotlin.String"},{"t":"tv","scope":"method","i":0}]}}],
           "ret":{"t":"tv","scope":"method","i":0},"body":[{"k":"return","value":
             {"k":"arrayGet","array":{"k":"local","binding":0},"index":{"k":"const","type":{"t":"fqn","name":"kotlin.Int"},"value":0},
              "elem":{"t":"tv","scope":"method","i":0}}}]},
          {"name":"use","params":[],"ret":{"t":"fqn","name":"kotlin.Unit"},"body":[
            {"k":"exprStmt","expr":{"k":"callStatic","target":{"kind":"kotlin","owner":null,"declarationId":"choose"},"typeArgs":[
              {"t":"fqn","name":"kotlin.collections.Collection","args":[{"t":"fqn","name":"kotlin.String"}]}],"args":[]}}]}]}
        """));
        NullableRepresentationMaterialization.Apply(new[] { root }, _ => false, policy: policy);
        var choose = root.Methods.Value[0];
        if (choose.TypeParams.Value.Length != 3
            || !choose.NullableRepresentationFrame.Value.ElementIndices.SequenceEqual([0])
            || choose.Ret.Value != new TypeNode.Tv("method", 1)
            || choose.Params.Value[0].Type.Value != new TypeNode.Array(new TypeNode.Tv("method", 0))
            || choose.Params.Value[1].Type.Value is not TypeNode.Fqn { Args: { } mapArguments }
            || mapArguments[1] != new TypeNode.Tv("method", 0))
            throw new InvalidOperationException("Binding policy changed a native array or map element's canonical representation");
        var arguments = ((BirCallStatic)((BirExpressionStatement)root.Methods.Value[1].Body.Value[0]).Expr.Value).TypeArgs.Value;
        if (arguments.Length != 3 || arguments.Any(argument => argument is not TypeNode.Fqn { Name: "kotlin.collections.Collection" }))
            throw new InvalidOperationException("Frame expansion changed a collection's source declaration identity");

        var sourceOverride = new TypeNode.Fqn("Outer.Inner", new TypeNode[] { new TypeNode.Tv("type", 0) });
        var overrideEdge = new BirOverride { Owner = sourceOverride, Member = "run", Kind = "method", Arity = 0 };
        BirTypeParameter[] OwnerParameters() => new[] {
            new BirTypeParameter { Name = "T" }, new BirTypeParameter { Name = "$storage0" },
        };
        var innerRoot = new BirFileDeclaration { FileClass = "InnerRoles", Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Kind = "class", Name = "Outer", TypeParams = OwnerParameters() },
            new BirClassDefinition { Kind = "class", Name = "Outer.Inner", SemanticOwner = "Outer",
                TypeParams = OwnerParameters(), OuterTypeParamCount = 2, Mods = new BirModifiers { Inner = true },
                Methods = new[] { new BirFunctionDeclaration { Name = "run", Params = Array.Empty<BirParameter>(),
                    Ret = new TypeNode.Fqn("kotlin.Unit"), Overrides = new[] { overrideEdge } } } },
        } };
        TypeOwnershipLowering.ProjectInnerApplications(new[] { innerRoot }, null);
        if (!ReferenceEquals(overrideEdge.Owner.Value, sourceOverride)
            || overrideEdge.Owner.Value is not TypeNode.Fqn { Args: [TypeNode.Tv { Scope: "type", I: 0 }] })
            throw new InvalidOperationException("Physical inner capture projection rewrote a source override edge");
        Console.WriteLine("[generic binding roles] self-test OK (array root, map storage, exact source override frames)");
    }
}
