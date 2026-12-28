using DotKt.Bir;
using DotKt.Bir.Lowering;

// Synthetic reference catalogs for self-tests. A fixture records exactly the per-TypeDef facts a reference scan
// records, so a test exercises the same exact-keyed index the compiler reads.
static class ReferenceCatalogFixture
{
    // Declare one referenced TypeDef by its exact metadata name. `kotlin` marks a DotKt declaration (a Kotlin ABI
    // owner); `sourceName` is its relocated Kotlin source spelling, when it has one.
    internal static ReferenceDotKtMetadata Declare(this ReferenceDotKtMetadata metadata, string exact,
        string kind = "class", int arity = 0, bool kotlin = false, string sourceName = null, string alias = null,
        NullableRepresentationFrame frame = null, NullableRepresentationFrame constructorFrame = null,
        ReferenceTypeShape shape = null, ReferenceTypeShape physicalShape = null,
        BirTypeParameter[] typeParameters = null, bool byRefLike = false)
    {
        shape ??= new ReferenceTypeShape(arity, kind, null, Array.Empty<TypeNode.Fqn>());
        metadata.PhysicalTypeKinds[exact] = shape.Kind;
        metadata.TypeShapes[exact] = shape;
        metadata.PhysicalTypeShapes[exact] = physicalShape ?? shape;
        metadata.AddTypeSpelling(exact, exact, semantic: kotlin);
        if (kotlin)
        {
            metadata.KotlinAbiTypeDefs.Add(exact);
            if (sourceName != null) metadata.AddTypeSpelling(sourceName, exact, semantic: true);
        }
        if (alias != null) metadata.AliasesByTypeDef[exact] = new(alias);
        if (frame != null) metadata.NullableFrames[exact] = frame;
        if (constructorFrame != null) metadata.KotlinConstructorOwnerFrames[exact] = constructorFrame;
        if (typeParameters != null) metadata.TypeParamDeclarationsByTypeDef[exact] = typeParameters;
        if (byRefLike) metadata.ByRefLikePhysicalOwners.Add(exact);
        return metadata;
    }

    // Record a member row declared by the exact TypeDef `exact` (and semantically owned by it unless the row says
    // otherwise). An undeclared TypeDef is declared as an ordinary class.
    internal static ReferenceDotKtMetadata Member(this ReferenceDotKtMetadata metadata, string exact, MemberBinding member)
    {
        if (!metadata.PhysicalTypeKinds.ContainsKey(exact)) metadata.Declare(exact);
        metadata.MemberBindings.Add(member with {
            DeclarationPhysicalOwner = exact,
            SemanticOwnerTypeDef = member.SemanticOwnerTypeDef ?? exact,
        });
        return metadata;
    }
}

sealed partial class ReferenceMetadataIndex
{
    // An index over synthetic catalogs only, one reference assembly per catalog.
    internal static ReferenceMetadataIndex CatalogTestIndex(params (string Name, ReferenceDotKtMetadata Metadata)[] catalogs) => new(
        catalogs.Select(catalog => new ReferenceAssembly(catalog.Name + ".dll", catalog.Name, "1", catalog.Metadata)).ToList(),
        DotKt.Toolchain.ManagedReferenceCatalog.Create(Array.Empty<string>(), "bir2cir"));

    // Replace one scanned member row, in both member views, with a test variant.
    internal void ReplaceFixtureMember(MemberBinding row, MemberBinding replacement)
    {
        foreach (var rows in _snapshot.MembersBySemanticType.Values.Concat(_snapshot.MembersByTypeDef.Values))
        {
            var index = rows.FindIndex(binding => ReferenceEquals(binding, row));
            if (index >= 0) rows[index] = replacement;
        }
    }

    // Replace the semantic or the declared member rows of one TypeDef with a test list.
    internal void SetFixtureSemanticMembers(ReferenceTypeKey key, List<MemberBinding> members) => _snapshot.MembersBySemanticType[key] = members;
    internal void SetFixtureDeclaredMembers(ReferenceTypeKey key, List<MemberBinding> members) => _snapshot.MembersByTypeDef[key] = members;

    // Replace every member row a scanned TypeDef holds with a test list.
    internal void SetFixtureMembers(string assembly, string exact, List<MemberBinding> members)
    {
        var reference = ScopedReference(assembly);
        var key = new ReferenceTypeKey(reference.Name, exact);
        if (!reference.DotKt.PhysicalTypeKinds.ContainsKey(exact))
        {
            reference.DotKt.Declare(exact, kotlin: true);
            foreach (var (spelling, _) in reference.DotKt.TypeSpellings.Where(row => row.Value.ContainsKey(exact)))
            {
                if (!_snapshot.TypeKeysBySpelling.TryGetValue(spelling, out var keys)) _snapshot.TypeKeysBySpelling.Add(spelling, keys = new());
                if (!keys.Contains(key)) keys.Add(key);
            }
            _vocabulary = null;
        }
        _snapshot.MembersBySemanticType[key] = members;
        _snapshot.MembersByTypeDef[key] = members;
    }

    string _fixtureCompileStdlib;
    bool _fixtureCompilesStdlib;

    // Let a synthetic reference play the compile stdlib, whose unscoped spellings are compiler vocabulary. With
    // `compiling`, the module under test is that stdlib: its local declarations read their twin's facts.
    internal ReferenceMetadataIndex AsFixtureCompileStdlib(string name, bool compiling = false)
    {
        _fixtureCompileStdlib = name;
        _fixtureCompilesStdlib = compiling;
        _vocabulary = null;
        return this;
    }

    // Make `declarations` this module's own @ClrTypeAlias declarations, as while the stdlib compiles: the module emits
    // them, and an alias target is selected from each declaration's own binding. A synthetic reference plays the
    // stdlib twin unless the test already named one.
    internal ReferenceMetadataIndex WithFixtureLocalAliases(params IBirTypeDeclaration[] declarations)
    {
        if (_fixtureCompileStdlib == null)
            WithFixtureReference("fixture-local-aliases", new ReferenceDotKtMetadata()).AsFixtureCompileStdlib("fixture-local-aliases");
        _fixtureCompilesStdlib = true;
        _vocabulary = null;
        SetLocalEmittedTypes(_localEmittedTypes.Concat(declarations.Select(declaration => declaration.Name.Value))
            .ToHashSet(StringComparer.Ordinal));
        CaptureCompilerRuntimeDeclarations([new BirFileDeclaration { Types = declarations }]);
        return this;
    }

    // Re-read one reference's catalog after a test added synthetic declarations or member rows to it.
    internal ReferenceMetadataIndex ReindexFixtureReference(string name)
    {
        var reference = _snapshot.AssembliesByName[name];
        foreach (var keys in _snapshot.TypeKeysBySpelling.Values) keys.RemoveAll(key => key.Assembly == reference.Name);
        foreach (var members in new[] { _snapshot.MembersBySemanticType, _snapshot.MembersByTypeDef })
            foreach (var key in members.Keys.Where(key => key.Assembly == reference.Name).ToArray()) members.Remove(key);
        _snapshot.IndexTypeCatalog(reference);
        foreach (var key in _snapshot.ScopedKotlinTypeShapes.Keys.Where(key => key.Assembly == reference.Name).ToArray())
            _snapshot.ScopedKotlinTypeShapes.Remove(key);
        foreach (var (exact, shape) in reference.DotKt.PhysicalTypeShapes)
            if (shape.NativeDeclaration == null) _snapshot.ScopedKotlinTypeShapes.Add((reference.Name, exact), shape);
        _vocabulary = null;
        _physicalTypeNamesSnapshot = null;
        return this;
    }

    // Append one synthetic reference catalog to an index built from real assemblies.
    internal ReferenceMetadataIndex WithFixtureReference(string name, ReferenceDotKtMetadata metadata)
    {
        var reference = new ReferenceAssembly(name + ".dll", name, "1", metadata);
        _snapshot.Assemblies.Add(reference);
        _snapshot.AssembliesByName.Add(name, reference);
        _snapshot.IndexTypeCatalog(reference);
        foreach (var key in _snapshot.ScopedKotlinTypeShapes.Keys.Where(key => key.Assembly == reference.Name).ToArray())
            _snapshot.ScopedKotlinTypeShapes.Remove(key);
        foreach (var (exact, shape) in reference.DotKt.PhysicalTypeShapes)
            if (shape.NativeDeclaration == null) _snapshot.ScopedKotlinTypeShapes.Add((reference.Name, exact), shape);
        _vocabulary = null;
        _physicalTypeNamesSnapshot = null;
        return this;
    }
}
