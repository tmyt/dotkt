using System.Collections;
using System.Reflection;
using DotKt.Bir;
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
            ? new ReferenceTypeKey(reference.Name, exact) : null;
    }

    // The exact TypeDef that declares a scanned reference member.
    internal ReferenceTypeKey DeclaringTypeKey(MemberBinding binding) =>
        binding.DeclaringReference is { } declaring && ScopedReference(declaring.AssemblyName) is { } reference
            ? new(reference.Name, declaring.MetadataName)
            : throw new InvalidOperationException($"Reference member '{binding.Owner}.{binding.Name}' has no scanned declaring reference");

    // A scoped owner decodes exactly; an unscoped one goes through the single unscoped entry point.
    internal ReferenceTypeKey? ReferenceTypeOf(TypeNode.Fqn owner, int? unscopedArity) =>
        owner == null ? null : owner.DeclarationAssembly != null ? SelectedTypeKey(owner) : Unscoped.Type(owner.Name, unscopedArity);

    // The TypeDef an owner names plus, when it declares a @ClrTypeAlias, the exact CLR TypeDef that alias binds.
    internal IEnumerable<ReferenceTypeKey> DeclaredAndAliasedTypes(TypeNode.Fqn owner)
    {
        if (ReferenceTypeOf(owner, owner.Args?.Length ?? 0) is not { } key)
        {
            if (owner.DeclarationAssembly == null && owner.ProducerRelative != true && !IsLocalEmittedType(owner.Name)
                && FoundationalRefAliases.TryGetValue(BareOwnerFqn(owner.Name), out var foundational)
                && TypeKeyOf(ResolveDeclaredAliasTarget(foundational, 0)) is { } bcl) yield return bcl;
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
            ? ResolveDeclaredAliasTarget(alias.Name, NullableFrameOf(key)?.SourceArity ?? TypeArity(key), alias)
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

    internal ReferenceTypeShape SemanticShapeOf(ReferenceTypeKey key) => Catalog(key).TypeShapes.GetValueOrDefault(key.MetadataName);

    internal ReferenceTypeShape PhysicalShapeOf(ReferenceTypeKey key) =>
        Catalog(key).PhysicalTypeShapes.GetValueOrDefault(key.MetadataName);

    internal (string Getter, string Conv)? InlineBackingOf(ReferenceTypeKey key) =>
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

    internal List<MemberBinding> SemanticMembersOf(ReferenceTypeKey key) => _membersBySemanticType.GetValueOrDefault(key);

    internal List<MemberBinding> DeclaredMembersOf(ReferenceTypeKey key) => _membersByTypeDef.GetValueOrDefault(key);

    UnscopedReferenceNames _unscoped;

    // The ONLY way to ask the reference catalog about a type by spelling alone. See UnscopedReferenceNames.
    internal UnscopedReferenceNames Unscoped => _unscoped ??= new(this);

    // The single unscoped entry point into the reference type catalog. Every caller arrives with a spelling whose
    // defining assembly it dropped (or never carried); owner-scope propagation is what retires each call site, and
    // with the last one this class. Two rules, and no others:
    //   - Type: a spelling resolves to the one exact TypeDef it names across every reference. Null means no reference
    //     declares it; two candidates are an error. It never picks a row.
    //   - Fact: a question about whatever the spelling names is answered only when every TypeDef it can name gives
    //     the same answer (so the answer cannot depend on which one was meant); otherwise it is an error. "Absent" is
    //     an answer like any other and is never returned for a spelling whose candidates disagree.
    internal sealed class UnscopedReferenceNames
    {
        readonly ReferenceMetadataIndex index;
        UnscopedSpellingView<string> aliases, semanticTypeDefs;
        UnscopedSpellingView<NullableRepresentationFrame> nullableFrames, constructorFrames;

        internal UnscopedReferenceNames(ReferenceMetadataIndex index) => this.index = index;

        internal static bool IsCompilerRuntimeSpelling(string spelling) =>
            spelling.StartsWith(CompilerRuntimeNamespace, StringComparison.Ordinal);

        IEnumerable<ReferenceTypeKey> Candidates(string spelling, int? arity)
        {
            if (spelling == null || !index._typeKeysBySpelling.TryGetValue(
                    ReferenceDotKtMetadata.CanonicalSpelling(spelling), out var keys))
                return Array.Empty<ReferenceTypeKey>();
            IEnumerable<ReferenceTypeKey> rows = keys;
            var stdlib = index.ScopedReference(index.CompileStdlibName)?.Name;
            // Source wins: a spelling this module emits names its local declaration. Only the module's own
            // reference twin (the compile stdlib, while compiling the stdlib) describes that same declaration.
            if (index.IsLocalEmittedType(spelling))
                rows = rows.Where(key => index.CompilesStdlib && key.Assembly == stdlib);
            // The compiler runtime namespace is the compile stdlib's: the compiler authors these spellings for its
            // own runtime, so another reference's namesake there is never what they name.
            else if (IsCompilerRuntimeSpelling(spelling))
                rows = rows.Where(key => key.Assembly == stdlib);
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
            new($"bir2cir: unscoped type spelling '{spelling}'{(arity is { } n ? "/" + n : "")} names several referenced "
                + $"TypeDefs that differ ({string.Join(", ", rows.Select(row => row.ToString()).OrderBy(row => row, StringComparer.Ordinal))}); "
                + "the consumer must carry the declaration's assembly");

        // Name-keyed views of one exact fact, for consumers that still speak spellings. A spelling of a TypeDef that
        // has the fact is a key when every TypeDef it can name agrees on the fact; otherwise reading that key, or
        // enumerating the view, throws.
        UnscopedSpellingView<T> View<T>(Func<ReferenceDotKtMetadata, IEnumerable<string>> definitions,
            Func<ReferenceDotKtMetadata, string, (bool Has, T Value)> factOf,
            Func<ReferenceDotKtMetadata, string, string, bool> spells = null)
            => View(definitions, factOf, value => value, spells);

        UnscopedSpellingView<TResult> View<T, TResult>(Func<ReferenceDotKtMetadata, IEnumerable<string>> definitions,
            Func<ReferenceDotKtMetadata, string, (bool Has, T Value)> factOf, Func<T, TResult> project,
            Func<ReferenceDotKtMetadata, string, string, bool> spells = null, bool requireUnique = false)
        {
            var unique = new Dictionary<string, TResult>(StringComparer.Ordinal);
            var ambiguous = new Dictionary<string, ReferenceTypeKey[]>(StringComparer.Ordinal);
            foreach (var reference in index._assemblies)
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
            return new UnscopedSpellingView<TResult>(unique, ambiguous);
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
        internal UnscopedSpellingView<string> SemanticTypeDefs => semanticTypeDefs ??= View(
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

// A read-only spelling view whose ambiguous spellings fail loudly instead of reading as absent.
sealed class UnscopedSpellingView<T> : IReadOnlyDictionary<string, T>
{
    readonly Dictionary<string, T> unique;
    readonly Dictionary<string, ReferenceTypeKey[]> ambiguous;

    internal UnscopedSpellingView(Dictionary<string, T> unique, Dictionary<string, ReferenceTypeKey[]> ambiguous)
    {
        this.unique = unique;
        this.ambiguous = ambiguous;
    }

    void RequireUnambiguous(string key)
    {
        if (key != null && ambiguous.TryGetValue(key, out var rows)) throw Ambiguous(key, rows);
    }

    // A view of the same spellings without the keys `drop` names and with `replace` in place of their facts. A
    // dropped spelling is no longer a key (ambiguous or not); a replaced one becomes unambiguous.
    internal UnscopedSpellingView<T> Derive(Func<string, bool> drop, IEnumerable<KeyValuePair<string, T>> replace)
    {
        var derivedUnique = unique.Where(row => !drop(row.Key)).ToDictionary(row => row.Key, row => row.Value, StringComparer.Ordinal);
        var derivedAmbiguous = ambiguous.Where(row => !drop(row.Key)).ToDictionary(row => row.Key, row => row.Value, StringComparer.Ordinal);
        foreach (var (key, value) in replace)
        {
            derivedAmbiguous.Remove(key);
            derivedUnique[key] = value;
        }
        return new UnscopedSpellingView<T>(derivedUnique, derivedAmbiguous);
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
        return unique.TryGetValue(key, out value);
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
sealed class SpellingOverlay<T> : IReadOnlyDictionary<string, T>
{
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
