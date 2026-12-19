using System.Collections;
using System.Reflection;
using DotKt.Bir;
using DotKt.Toolchain;
using DotKt.Bir.Lowering;
using static ReferenceMetadataReader;

// The exact identity of a referenced TypeDef: the reference assembly that defines it plus its exact metadata name
// (reflection `+` nesting and every `N arity suffix). Every reference-metadata fact about a type is keyed by this.
readonly record struct ReferenceTypeKey(string Assembly, string MetadataName)
{
    public override string ToString() => $"[{Assembly}]{MetadataName}";
}

sealed partial class ReferenceMetadataIndex
{
    // Canonical spelling -> every exact TypeDef any reference registered under it. Only the unscoped entry point
    // reads it, and a spelling never selects one of its rows on its own.
    readonly Dictionary<string, List<ReferenceTypeKey>> _typeKeysBySpelling = new(StringComparer.Ordinal);
    // Members by the exact TypeDef of their Kotlin semantic owner (a generic owner's static-carrier rows join that
    // owner's TypeDef), and by the exact TypeDef that physically declares them.
    readonly Dictionary<ReferenceTypeKey, List<MemberBinding>> _membersBySemanticType = new();
    readonly Dictionary<ReferenceTypeKey, List<MemberBinding>> _membersByTypeDef = new();

    void IndexTypeCatalog(ReferenceAssembly reference)
    {
        foreach (var (spelling, definitions) in reference.DotKt.TypeSpellings)
        {
            if (!_typeKeysBySpelling.TryGetValue(spelling, out var keys)) _typeKeysBySpelling.Add(spelling, keys = new());
            foreach (var exact in definitions.Keys) keys.Add(new(reference.Name, exact));
        }
        foreach (var member in reference.DotKt.MemberBindings)
        {
            var physical = member.DeclarationPhysicalOwner
                ?? throw new InvalidOperationException($"Reference member '{member.Owner}.{member.Name}' has no declaring TypeDef");
            AddMember(_membersByTypeDef, new(reference.Name, physical), member);
            AddMember(_membersBySemanticType, new(reference.Name, member.SemanticOwnerTypeDef ?? physical), member);
        }

        static void AddMember(Dictionary<ReferenceTypeKey, List<MemberBinding>> index, ReferenceTypeKey key, MemberBinding member)
        {
            if (!index.TryGetValue(key, out var members)) index.Add(key, members = new());
            members.Add(member);
        }
    }

    ReferenceDotKtMetadata Catalog(ReferenceTypeKey key) => _assembliesByName[key.Assembly].DotKt;

    ReferenceTypeKey RequireAvailableType(ReferenceTypeKey key)
    {
        if (_hasUnavailableTypes && Catalog(key).UnavailableTypes.TryGetValue(key.MetadataName, out var missing))
            throw new InvalidDataException($"Selected TypeDef '{key}' requires an unavailable compile reference: {missing.Message}", missing);
        return key;
    }

    readonly bool _hasUnavailableTypes;

    // The catalog entry of a scope name. The reference reader may hold the compiler stdlib's reference twin while a
    // scope names its runtime twin; both denote the one scanned reference.
    ReferenceAssembly ScopedReference(string assembly)
    {
        if (assembly == null) return null;
        if (_assembliesByName.TryGetValue(assembly, out var reference)) return reference;
        return _compileRefs.TryGet(new AssemblyName { Name = assembly }, out var selected)
            && _assembliesByName.TryGetValue(selected.Identity.Name, out reference) ? reference : null;
    }

    // Mechanical decoding of an already selected TypeDef. Null only when its assembly is not a scanned reference.
    internal ReferenceTypeKey? TypeKeyOf(Type definition)
    {
        if (definition == null) return null;
        if (definition.IsConstructedGenericType) definition = definition.GetGenericTypeDefinition();
        return ScopedReference(definition.Assembly.GetName().Name) is { } reference
            ? new ReferenceTypeKey(reference.Name, ExactPhysicalMetadataName(definition)) : null;
    }

    // The exact TypeDef a scoped owner names. Its scope is the selection; the spelling is only decoded inside it.
    // A scope that is not a scanned reference (the module being compiled, for one) holds no reference TypeDef.
    internal ReferenceTypeKey? SelectedTypeKey(TypeNode.Fqn owner)
    {
        if (owner.Assembly != null) return TypeKeyOf(FindSelectedType(owner));
        if (owner.KotlinAssembly is not { } scope) throw new ArgumentException("An unscoped owner has no selected TypeDef", nameof(owner));
        return ScopedReference(scope) is { } reference && KotlinMetadataName(reference.DotKt, owner) is { } exact
            ? RequireAvailableType(new ReferenceTypeKey(reference.Name, exact)) : null;
    }

    // The exact TypeDef that declares a scanned reference member.
    internal ReferenceTypeKey DeclaringTypeKey(MemberBinding binding) =>
        binding.DeclaringReference is { } declaring && ScopedReference(declaring.AssemblyName) is { } reference
            ? new(reference.Name, declaring.MetadataName)
            : throw new InvalidOperationException($"Reference member '{binding.Owner}.{binding.Name}' has no scanned declaring reference");

    // A scoped owner decodes exactly; an unscoped one goes through the single unscoped entry point.
    internal ReferenceTypeKey? ReferenceTypeOf(TypeNode.Fqn owner, int? unscopedArity) =>
        owner == null ? null : owner.DeclarationAssembly != null ? SelectedTypeKey(owner)
            : owner.ProducerRelative == true ? null : Vocabulary.Type(owner.Name, unscopedArity);

    // A fact about the TypeDef an owner node names. A scoped owner decodes exactly in its scope; an unscoped owner is
    // read by the vocabulary rule (VocabularyNames.Fact), which rejects a spelling whose reference scope was dropped.
    internal T TypeFact<T>(TypeNode.Fqn owner, int? unscopedArity, Func<ReferenceTypeKey, T> fact, T absent = default)
    {
        if (owner == null) return absent;
        if (owner.DeclarationAssembly != null) return SelectedTypeKey(owner) is { } key ? fact(key) : absent;
        if (owner.ProducerRelative == true) return absent;
        return Vocabulary.Fact(owner.Name, unscopedArity, fact, absent);
    }

    // The TypeDef an owner names plus, when it declares a @ClrTypeAlias, the exact CLR TypeDef that alias binds.
    internal IEnumerable<ReferenceTypeKey> DeclaredAndAliasedTypes(TypeNode.Fqn owner)
    {
        if (ReferenceTypeOf(owner, owner.Args?.Length ?? 0) is not { } key)
        {
            if (owner.DeclarationAssembly == null && owner.ProducerRelative != true && !IsLocalEmittedType(owner.Name)
                && FoundationalRefAliases.TryGetValue(BareOwnerFqn(owner.Name), out var foundational)
                && TypeKeyOf(DeclaredAliasDefinition(owner.Name, new ClrAliasBinding(foundational), 0)) is { } bcl) yield return bcl;
            yield break;
        }
        yield return key;
        if (AliasTypeKey(key) is { } alias && alias != key) yield return alias;
    }

    // The exact CLR TypeDef a @ClrTypeAlias declaration binds, or null for a TypeDef without one.
    internal ReferenceTypeKey? AliasTypeKey(ReferenceTypeKey key) =>
        TypeKeyOf(ResolveAliasDefinition(key));

    Type ResolveAliasDefinition(ReferenceTypeKey key) =>
        ClrAliasOf(key) is { } alias
            ? DeclaredAliasDefinition(key.MetadataName, alias, NullableFrameOf(key)?.SourceArity ?? TypeArity(key))
            : null;

    // ---- Exact facts. Each takes the declaration's identity; none accepts a spelling. ----

    internal int TypeArity(ReferenceTypeKey key) =>
        Catalog(key).PhysicalTypeShapes.TryGetValue(key.MetadataName, out var shape) ? shape.TypeParamCount : 0;

    internal string TypeKindOf(ReferenceTypeKey key) => Catalog(key).PhysicalTypeKinds.GetValueOrDefault(key.MetadataName);

    // Index-owned read-only copies: the catalog's rows are never handed out.
    readonly Dictionary<ReferenceTypeKey, IReadOnlyList<BirTypeParameter>> _typeParameterRows = new();

    internal IReadOnlyList<BirTypeParameter> TypeParameterRows(ReferenceTypeKey key)
    {
        if (_typeParameterRows.TryGetValue(key, out var rows)) return rows;
        var declared = Catalog(key).TypeParamDeclarationsByTypeDef.GetValueOrDefault(key.MetadataName);
        return _typeParameterRows[key] = declared == null ? null : Array.AsReadOnly(CloneReferencedTypeParameters(declared));
    }

    internal NullableRepresentationFrame NullableFrameOf(ReferenceTypeKey key) =>
        Catalog(key).NullableFrames.GetValueOrDefault(key.MetadataName);

    internal NullableRepresentationFrame ConstructorFrameOf(ReferenceTypeKey key) =>
        Catalog(key).KotlinConstructorOwnerFrames.GetValueOrDefault(key.MetadataName);

    internal ClrAliasBinding ClrAliasOf(ReferenceTypeKey key) => Catalog(key).AliasesByTypeDef.GetValueOrDefault(key.MetadataName);

    internal bool IsKotlinAbiType(ReferenceTypeKey key) => Catalog(key).KotlinAbiTypeDefs.Contains(key.MetadataName);

    internal bool IsByRefLike(ReferenceTypeKey key) => Catalog(key).ByRefLikePhysicalOwners.Contains(key.MetadataName);

    internal ReferenceTypeShape SemanticShapeOf(ReferenceTypeKey key) =>
        Catalog(RequireAvailableType(key)).TypeShapes.GetValueOrDefault(key.MetadataName);

    internal ReferenceTypeShape PhysicalShapeOf(ReferenceTypeKey key) =>
        Catalog(RequireAvailableType(key)).PhysicalTypeShapes.GetValueOrDefault(key.MetadataName);

    internal (string Property, string GetterId, string Conv)? InlineBackingOf(ReferenceTypeKey key) =>
        Catalog(key).InlineBacking.TryGetValue(key.MetadataName, out var backing) ? backing : null;

    // A referenced Kotlin inner TypeDef: its captured outer width and the exact TypeDef that declares it.
    internal bool TryInnerCapture(ReferenceTypeKey key, out int count, out ReferenceTypeKey declaring)
    {
        declaring = default;
        var catalog = Catalog(key);
        if (!catalog.InnerCapturedCount.TryGetValue(key.MetadataName, out count)) return false;
        if (!catalog.InnerSemanticOwner.TryGetValue(key.MetadataName, out var parent))
            throw new InvalidOperationException($"Referenced Kotlin inner type '{key}' has no declaring TypeDef");
        declaring = key with { MetadataName = parent };
        return true;
    }

    internal List<MemberBinding> SemanticMembersOf(ReferenceTypeKey key) =>
        _membersBySemanticType.GetValueOrDefault(RequireAvailableType(key));

    internal List<MemberBinding> DeclaredMembersOf(ReferenceTypeKey key) =>
        _membersByTypeDef.GetValueOrDefault(RequireAvailableType(key));

    VocabularyNames _vocabulary;

    // The ONLY way to ask the reference catalog about a type by spelling alone. See VocabularyNames.
    internal VocabularyNames Vocabulary => _vocabulary ??= new(this);

    // How bir2cir reads a type spelling that carries no assembly. It never searches the compile references for one:
    //   - an ECMA primitive token names the core assembly's TypeDef;
    //   - a spelling this module declares names its own declaration, so reference namesakes are neither consulted
    //     nor ambiguous with it (CS0436). The only reference that describes a local declaration is the stdlib's own
    //     reference twin while the stdlib compiles;
    //   - any other unscoped spelling is compiler vocabulary, which belongs to the compile stdlib or the target
    //     platform: kotc leaves the scalar vocabulary (`kotlin.Int`, `kotlin.String`, arrays, the `kotlin.clr`
    //     intrinsics) unscoped by design, and bir2cir authors stdlib, `DotKt.Runtime.CompilerServices` and framework
    //     spellings for its own operations. Both are configured assemblies, so reading their TypeDef is an initial
    //     selection, and no other compile reference can capture the spelling.
    // Every declaration of another reference arrives scoped (fqn.assembly / fqn.kotlinAssembly). A spelling that
    // only another reference declares therefore lost its scope on the way here, and reading it fails.
    //   - Type: the one exact TypeDef the spelling names under these rules. Null means it names no reference TypeDef.
    //   - Fact: a question about whatever the spelling names, answered only when every TypeDef it can name gives the
    //     same answer; otherwise it is an error. "Absent" is an answer like any other.
    internal sealed class VocabularyNames
    {
        readonly ReferenceMetadataIndex index;
        VocabularySpellingView<string> aliases, semanticTypeDefs;
        VocabularySpellingView<NullableRepresentationFrame> nullableFrames, constructorFrames;

        internal VocabularyNames(ReferenceMetadataIndex index) => this.index = index;

        internal static bool IsCompilerRuntimeSpelling(string spelling) =>
            spelling.StartsWith(CompilerRuntimeNamespace, StringComparison.Ordinal);

        string Stdlib => index.ScopedReference(index.CompileStdlibName)?.Name;

        internal IEnumerable<ReferenceTypeKey> Candidates(string spelling, int? arity)
        {
            if (spelling == null) return Array.Empty<ReferenceTypeKey>();
            if (arity is null or 0 && ExactReferenceTypeName.PrimitiveShorthand(spelling) is { } primitive)
                spelling = primitive;
            if (arity is null or 0 && ExactReferenceTypeName.IsPrimitiveName(spelling))
                return index.TypeKeyOf(index._universe.CoreType(spelling)) is { } core ? [core] : Array.Empty<ReferenceTypeKey>();
            if (!index._typeKeysBySpelling.TryGetValue(ReferenceDotKtMetadata.CanonicalSpelling(spelling), out var keys))
                return Array.Empty<ReferenceTypeKey>();
            var stdlib = Stdlib;
            IEnumerable<ReferenceTypeKey> rows;
            if (index.IsLocalEmittedType(spelling))
                rows = index.CompilesStdlib ? keys.Where(key => key.Assembly == stdlib) : Array.Empty<ReferenceTypeKey>();
            // The compiler runtime namespace is the compile stdlib's: the compiler authors these spellings for its
            // own runtime and synthesizes their module-private carriers, so another reference's namesake there is
            // never what they name.
            else if (IsCompilerRuntimeSpelling(spelling))
                rows = keys.Where(key => key.Assembly == stdlib);
            else
            {
                rows = keys.Where(key => key.Assembly == stdlib || index.IsPlatformAssembly(key.Assembly)).ToArray();
                if (!rows.Any()) throw Dropped(spelling, arity, keys);
            }
            if (ReferenceDotKtMetadata.HasMetadataPunctuation(spelling))
            {
                var exact = rows.Where(key => key.MetadataName == spelling).ToArray();
                if (exact.Length != 0) rows = exact;
            }
            if (arity is { } count)
                rows = rows.Where(key => index.Catalog(key).ArityMatches(key.MetadataName, count));
            else if (!ReferenceDotKtMetadata.HasMetadataPunctuation(spelling))
            {
                // A CLR arity family's generic members are spelled with their exact metadata name (`Task`1`,
                // docs/dotkt-semantics.md 8d), so an arity-free spelling of a family with a non-generic member
                // denotes that member. A family without one (Func`1..`17) stays ambiguous.
                var all = rows.Distinct().ToArray();
                // Kotlin's semantic spelling can itself name an open generic TypeDef. The CLR rule
                // does not apply to that spelling, even if another assembly has a non-generic namesake.
                if (all.Any(key => index.Catalog(key).TypeDefsSpelled(spelling, semanticOnly: true).Contains(key.MetadataName)))
                    return all;
                var nonGeneric = all.Where(key => index.TypeArity(key) == 0).ToArray();
                return nonGeneric.Length != 0 && nonGeneric.Length != all.Length ? nonGeneric : all;
            }
            return rows.Distinct();
        }

        static InvalidOperationException Dropped(string spelling, int? arity, IEnumerable<ReferenceTypeKey> rows) =>
            new($"bir2cir: unscoped type spelling '{spelling}'{(arity is { } n ? "/" + n : "")} names a declaration of "
                + $"another reference ({string.Join(", ", rows.Select(row => row.ToString()).Distinct().OrderBy(row => row, StringComparer.Ordinal))}) "
                + "and no local or compiler-vocabulary type; the producer dropped its assembly scope");

        // `arity` is the CLR or Kotlin source arity the spelling states, when it states one.
        internal ReferenceTypeKey? Type(string spelling, int? arity = null)
        {
            var rows = Candidates(spelling, arity).ToArray();
            return rows.Length switch
            {
                0 => null,
                1 => rows[0],
                _ => throw Ambiguous(spelling, arity, rows),
            };
        }

        // The answer every TypeDef `spelling` can name agrees on; `absent` when no reference declares the spelling.
        internal T Fact<T>(string spelling, int? arity, Func<ReferenceTypeKey, T> fact, T absent = default)
        {
            var rows = Candidates(spelling, arity).ToArray();
            if (rows.Length == 0) return absent;
            var answer = fact(rows[0]);
            foreach (var row in rows.Skip(1))
                if (!EqualityComparer<T>.Default.Equals(answer, fact(row))) throw Ambiguous(spelling, arity, rows);
            return answer;
        }

        static InvalidOperationException Ambiguous(string spelling, int? arity, IEnumerable<ReferenceTypeKey> rows) =>
            new($"bir2cir: unscoped type spelling '{spelling}'{(arity is { } n ? "/" + n : "")} names several compiler-vocabulary "
                + $"TypeDefs that differ ({string.Join(", ", rows.Select(row => row.ToString()).OrderBy(row => row, StringComparer.Ordinal))}); "
                + "the consumer must carry the declaration's assembly");

        // Name-keyed views of one exact fact, for consumers that still speak spellings. A spelling of a TypeDef that
        // has the fact is a key when every TypeDef it can name agrees on the fact; otherwise reading that key, or
        // enumerating the view, throws.
        VocabularySpellingView<T> View<T>(Func<ReferenceDotKtMetadata, IEnumerable<string>> definitions,
            Func<ReferenceDotKtMetadata, string, (bool Has, T Value)> factOf,
            Func<ReferenceDotKtMetadata, string, string, bool> spells = null)
            => View(definitions, factOf, value => value, spells);

        VocabularySpellingView<TResult> View<T, TResult>(Func<ReferenceDotKtMetadata, IEnumerable<string>> definitions,
            Func<ReferenceDotKtMetadata, string, (bool Has, T Value)> factOf, Func<T, TResult> project,
            Func<ReferenceDotKtMetadata, string, string, bool> spells = null, bool requireUnique = false)
        {
            var unique = new Dictionary<string, TResult>(StringComparer.Ordinal);
            var ambiguous = new Dictionary<string, ReferenceTypeKey[]>(StringComparer.Ordinal);
            // The views read the same references Candidates admits for an unscoped spelling: stdlib and platform.
            var stdlib = Stdlib;
            foreach (var reference in index._assemblies.Where(reference =>
                         reference.Name == stdlib || index.IsPlatformAssembly(reference.Name)))
                foreach (var exact in definitions(reference.DotKt))
                    foreach (var spelling in reference.DotKt.SpellingsOf(exact))
                    {
                        if (spells != null && !spells(reference.DotKt, spelling, exact)) continue;
                        if (unique.ContainsKey(spelling) || ambiguous.ContainsKey(spelling)) continue;
                        var rows = Candidates(spelling, null).ToArray();
                        if (rows.Length == 0 && (index.IsLocalEmittedType(spelling)
                            || IsCompilerRuntimeSpelling(spelling) && reference.Name != index.ScopedReference(index.CompileStdlibName)?.Name))
                            continue;
                        if (rows.Length == 0)
                            throw new InvalidOperationException($"bir2cir: reference '{reference.Name}' records a fact for undeclared TypeDef '{exact}'");
                        var answers = rows.Select(row => factOf(index.Catalog(row), row.MetadataName)).ToArray();
                        if ((!requireUnique || rows.Length == 1)
                            && answers.All(answer => answer.Has && EqualityComparer<T>.Default.Equals(answer.Value, answers[0].Value)))
                            unique.Add(spelling, project(answers[0].Value));
                        else ambiguous.Add(spelling, rows);
                    }
            return new VocabularySpellingView<TResult>(unique, ambiguous, spelling => Candidates(spelling, null).Any(),
                owner => index.SelectedTypeKey(owner) is { } key && factOf(index.Catalog(key), key.MetadataName) is (true, var value)
                    ? (true, project(value)) : (false, default));
        }

        static (bool, T) Row<T>(Dictionary<string, T> facts, string exact) =>
            facts.TryGetValue(exact, out var value) ? (true, value) : (false, default);

        // Spelling -> the @ClrTypeAlias CLR target of the TypeDef it names.
        // Agreement is on the binding (including provider), not the projected name.
        internal IReadOnlyDictionary<string, string> Aliases => aliases ??= View(
            metadata => metadata.AliasesByTypeDef.Keys, (metadata, exact) => Row(metadata.AliasesByTypeDef, exact),
            binding => binding.Name);

        // Spelling -> the Kotlin representation frame of the TypeDef it names.
        internal IReadOnlyDictionary<string, NullableRepresentationFrame> NullableFrames => nullableFrames ??= View(
            metadata => metadata.NullableFrames.Keys, (metadata, exact) => Row(metadata.NullableFrames, exact));

        internal IReadOnlyDictionary<string, NullableRepresentationFrame> ConstructorFrames => constructorFrames ??= View(
            metadata => metadata.KotlinConstructorOwnerFrames.Keys,
            (metadata, exact) => Row(metadata.KotlinConstructorOwnerFrames, exact));

        // Trusted Kotlin source spelling -> the exact metadata name of the DotKt TypeDef it names.
        internal VocabularySpellingView<string> SemanticTypeDefs => semanticTypeDefs ??= View(
            metadata => metadata.TypeSpellings.Values.SelectMany(row => row).Where(row => row.Value)
                .Select(row => row.Key).Distinct(StringComparer.Ordinal),
            (metadata, exact) => (true, exact), exact => exact,
            (metadata, spelling, exact) => spelling != exact
                && metadata.TypeDefsSpelled(spelling, semanticOnly: true).Contains(exact),
            requireUnique: true);

        // SemanticTypeDefs minus local declarations, with this module's own carriers in place of their reference
        // twins. Reference mappings are complete at construction; replacing the local inventory starts a new snapshot.
        internal IReadOnlyDictionary<string, string> PhysicalTypeNames =>
            index._physicalTypeNamesSnapshot ??= index.PhysicalBindings();
    }
}

// A spelling-keyed fact view that also answers for a type node. A scoped node reads the fact of the TypeDef its
// assembly selects; only an unscoped node (a local declaration or compiler vocabulary) is read by its spelling.
interface IOwnerFactView<T>
{
    bool TryGetOwner(TypeNode.Fqn owner, out T value);
}

// Reading a spelling-keyed view for a type node. A node's name is never a key on its own: a scoped node is read
// through its selected TypeDef, so two references' namesakes never meet in one spelling.
static class OwnerFactViews
{
    // A local declaration table owns unscoped module type occurrences only.
    // A scoped reference or an occurrence still relative to its producer
    // cannot get representation or slot facts from a same-named local.
    internal static bool TryGetLocalOwner<T>(this IReadOnlyDictionary<string, T> locals, TypeNode.Fqn owner, out T value)
    {
        if (owner is { DeclarationAssembly: null, ProducerRelative: not true })
            return locals.TryGetValue(owner.Name, out value);
        value = default;
        return false;
    }

    internal static bool TryGetOwner<T>(this IReadOnlyDictionary<string, T> view, TypeNode.Fqn owner, out T value)
    {
        if (view is IOwnerFactView<T> facts) return facts.TryGetOwner(owner, out value);
        if (owner?.DeclarationAssembly == null && owner != null) return view.TryGetValue(owner.Name, out value);
        value = default;
        return false;
    }

    internal static bool ContainsOwner<T>(this IReadOnlyDictionary<string, T> view, TypeNode.Fqn owner) =>
        view.TryGetOwner(owner, out _);

    internal static T GetOwnerOrDefault<T>(this IReadOnlyDictionary<string, T> view, TypeNode.Fqn owner) =>
        view.TryGetOwner(owner, out var value) ? value : default;

    // An unscoped node is read by its arity-free spelling; a scoped one by its selected TypeDef.
    internal static TypeNode.Fqn BareSpelling(TypeNode.Fqn owner) => owner?.DeclarationAssembly != null ? owner
        : owner with { Name = ReferenceMetadataIndex.BareOwnerFqn(owner.Name) };
}

// A read-only view of one compiler-vocabulary fact by spelling. Its ambiguous spellings fail loudly instead of
// reading as absent, and reading a spelling that lost its reference scope fails (`validate` asks the vocabulary).
// A scoped type node reads the same fact on its selected TypeDef (`scoped`).
sealed class VocabularySpellingView<T> : IReadOnlyDictionary<string, T>, IOwnerFactView<T>
{
    readonly Dictionary<string, T> unique;
    readonly Dictionary<string, ReferenceTypeKey[]> ambiguous;
    readonly Func<string, bool> validate;
    readonly Func<TypeNode.Fqn, (bool Has, T Value)> scoped;

    internal VocabularySpellingView(Dictionary<string, T> unique, Dictionary<string, ReferenceTypeKey[]> ambiguous,
        Func<string, bool> validate, Func<TypeNode.Fqn, (bool Has, T Value)> scoped)
    {
        this.unique = unique;
        this.ambiguous = ambiguous;
        this.validate = validate;
        this.scoped = scoped;
    }

    public bool TryGetOwner(TypeNode.Fqn owner, out T value)
    {
        if (owner == null) { value = default; return false; }
        if (owner.DeclarationAssembly == null) return TryGetValue(owner.Name, out value);
        (var has, value) = scoped(owner);
        return has;
    }

    void RequireUnambiguous(string key)
    {
        if (key != null && ambiguous.TryGetValue(key, out var rows)) throw Ambiguous(key, rows);
    }

    // A view of the same spellings without the keys `drop` names and with `replace` in place of their facts. A
    // dropped spelling is no longer a key (ambiguous or not); a replaced one becomes unambiguous.
    internal VocabularySpellingView<T> Derive(Func<string, bool> drop, IEnumerable<KeyValuePair<string, T>> replace)
    {
        var derivedUnique = unique.Where(row => !drop(row.Key)).ToDictionary(row => row.Key, row => row.Value, StringComparer.Ordinal);
        var derivedAmbiguous = ambiguous.Where(row => !drop(row.Key)).ToDictionary(row => row.Key, row => row.Value, StringComparer.Ordinal);
        foreach (var (key, value) in replace)
        {
            derivedAmbiguous.Remove(key);
            derivedUnique[key] = value;
        }
        return new VocabularySpellingView<T>(derivedUnique, derivedAmbiguous, validate, scoped);
    }

    void RequireNoAmbiguity()
    {
        foreach (var (key, rows) in ambiguous) throw Ambiguous(key, rows);
    }

    static InvalidOperationException Ambiguous(string key, IEnumerable<ReferenceTypeKey> rows) =>
        new($"bir2cir: unscoped type spelling '{key}' names several referenced TypeDefs "
            + $"({string.Join(", ", rows.Select(row => row.ToString()).OrderBy(row => row, StringComparer.Ordinal))}); "
            + "the consumer must carry the declaration's assembly");

    public bool TryGetValue(string key, out T value)
    {
        RequireUnambiguous(key);
        if (unique.TryGetValue(key, out value)) return true;
        if (key != null) validate(key);
        return false;
    }

    public bool ContainsKey(string key) => TryGetValue(key, out _);

    public T this[string key] => TryGetValue(key, out var value) ? value : throw new KeyNotFoundException(key);

    public IEnumerable<string> Keys { get { RequireNoAmbiguity(); return unique.Keys; } }

    public IEnumerable<T> Values { get { RequireNoAmbiguity(); return unique.Values; } }

    public int Count { get { RequireNoAmbiguity(); return unique.Count; } }

    public IEnumerator<KeyValuePair<string, T>> GetEnumerator()
    {
        RequireNoAmbiguity();
        return unique.GetEnumerator();
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

// A module's own spelling facts layered over a reference spelling view. A local key answers locally; any other key
// is read from the reference view, so an ambiguous reference spelling still fails instead of reading as absent.
// The module's own facts are unscoped; a scoped node reads the reference view's fact of its selected TypeDef.
sealed class SpellingOverlay<T> : IReadOnlyDictionary<string, T>, IOwnerFactView<T>
{
    public bool TryGetOwner(TypeNode.Fqn owner, out T value)
    {
        if (owner?.DeclarationAssembly == null && owner != null) return TryGetValue(owner.Name, out value);
        return references.TryGetOwner(owner, out value);
    }

    readonly IReadOnlyDictionary<string, T> references;
    readonly Dictionary<string, T> local = new(StringComparer.Ordinal);
    readonly HashSet<string> removed = new(StringComparer.Ordinal);

    // A reference spelling view is an immutable snapshot and is read in place; a caller's plain dictionary is copied
    // so later changes to it cannot leak into this overlay.
    internal SpellingOverlay(IReadOnlyDictionary<string, T> references) =>
        this.references = references switch {
            null => new Dictionary<string, T>(StringComparer.Ordinal),
            Dictionary<string, T> mutable => new Dictionary<string, T>(mutable, mutable.Comparer),
            _ => references,
        };

    public T this[string key]
    {
        get => TryGetValue(key, out var value) ? value : throw new KeyNotFoundException(key);
        set { removed.Remove(key); local[key] = value; }
    }

    // The module shadows this spelling without a fact of its own.
    internal void Remove(string key)
    {
        local.Remove(key);
        removed.Add(key);
    }

    public bool TryGetValue(string key, out T value)
    {
        if (local.TryGetValue(key, out value)) return true;
        if (removed.Contains(key)) { value = default; return false; }
        return references.TryGetValue(key, out value);
    }

    public bool ContainsKey(string key) => TryGetValue(key, out _);

    IEnumerable<KeyValuePair<string, T>> Rows() =>
        local.Concat(references.Where(row => !local.ContainsKey(row.Key) && !removed.Contains(row.Key)));

    public IEnumerable<string> Keys => Rows().Select(row => row.Key);

    public IEnumerable<T> Values => Rows().Select(row => row.Value);

    public int Count => Rows().Count();

    public IEnumerator<KeyValuePair<string, T>> GetEnumerator() => Rows().GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
