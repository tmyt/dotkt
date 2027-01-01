using System.Reflection;
using DotKt.Bir;
using DotKt.Toolchain;
using static ReferenceMetadataReader;

sealed partial class ReferenceMetadataIndex
{
    // Only facts from the fixed reference set and its target belong here. A session
    // owns this snapshot, never a module index or a callback capturing one.
    internal sealed class Snapshot : IDisposable
    {
        internal readonly List<ReferenceAssembly> Assemblies;
        internal readonly Dictionary<string, ReferenceAssembly> AssembliesByName;
        internal readonly ManagedReferenceCatalog CompileRefs;
        internal readonly bool HasUnavailableTypes;
        internal readonly ReferenceMetadataUniverse Universe;
        internal readonly bool MetadataBuild;
        internal readonly bool RuntimeStdlibBuild;
        internal readonly NativeSignatureReader NativeSignatures;
        internal readonly NativeSignatureReader LinkSignatures;
        internal readonly BirTargetRuntime TargetRuntime;
        internal readonly DefinitionImports DefinitionImports;

        // Canonical spelling -> every exact TypeDef any reference registered under it. Only the unscoped entry point
        // reads it, and a spelling never selects one of its rows on its own.
        internal readonly Dictionary<string, List<ReferenceTypeKey>> TypeKeysBySpelling = new(StringComparer.Ordinal);
        // Members by the exact TypeDef of their Kotlin semantic owner (a generic owner's static-carrier rows join that
        // owner's TypeDef), and by the exact TypeDef that physically declares them.
        internal readonly Dictionary<ReferenceTypeKey, List<MemberBinding>> MembersBySemanticType = new();
        internal readonly Dictionary<ReferenceTypeKey, List<MemberBinding>> MembersByTypeDef = new();
        // Every per-type fact lives in its reference's own catalog under the TypeDef's exact metadata name; see
        // ReferenceMetadataIndex.TypeCatalog.cs. No index here merges rows of different references under one spelling.
        // A trusted G<*,...> representation on a compiler-generated non-generic interface is the explicit existential ABI
        // relation. No physical-name suffix participates in recognition.
        internal readonly ScopedOwnerFacts<string> ExistentialPhysicalBySemanticOwner = new();
        internal readonly Dictionary<(string Assembly, string Owner), string> ScopedExistentialCarriers = new();
        internal readonly Dictionary<(string Assembly, string Carrier), string> ScopedExistentialDeclarations = new();
        internal readonly Dictionary<(string Assembly, string Carrier), string> ScopedExistentialSemanticOwners = new();
        internal readonly Dictionary<string, List<(string Scope, string Owner, int[] Slots, string Declaration, ManagedReferenceMethods Methods)>> ManagedReferenceContracts = new(StringComparer.Ordinal);
        internal readonly ScopedOwnerFacts<string> ExistentialSemanticByPhysicalOwner = new();
        internal readonly ScopedOwnerFacts<bool> CompanionStaticByPhysicalOwner = new();
        internal readonly ScopedOwnerFacts<string> SingletonCompanionCarrierBySemanticOwner = new();
        internal readonly ScopedOwnerFacts<string> SemanticOwnerByCompanionCarrier = new();
        internal readonly ScopedOwnerFacts<string> CompanionCarrierByPhysicalOwner = new();
        internal readonly ScopedOwnerFacts<string> CompanionPhysicalOwnerBySemanticType = new();
        internal readonly ScopedOwnerFacts<string> GenericStaticCarrierBySemanticOwner = new();
        internal readonly ScopedOwnerFacts<string> GenericStaticCarriers = new();
        internal readonly ScopedOwnerFacts<string> CompanionSemanticTypeByPhysicalOwner = new();
        internal readonly HashSet<string> HelperTypes = new(StringComparer.Ordinal);             // emitted "dotkt$ClrH_*"
        internal readonly HashSet<(DeclaringReference Declaration, int MethodDef)> LogicalSuspendResults = new();
        // Exact ECMA MethodImpl declarations keyed by their compiler-authored body. The frontend says which inherited
        // Kotlin default implementation was selected; this index contributes only the referenced DLL's physical slot
        // allocation for a trusted accessor bridge. No hierarchy/default-body inference is performed here.
        internal readonly Dictionary<MethodDefOrigin, List<MethodImplBinding>> MethodImplsByBody = new();
        internal readonly Dictionary<string, MemberBinding> DeclarationById = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, UnavailableReferenceMethod> UnavailableSourceMethods = new(StringComparer.Ordinal);
        internal readonly Dictionary<MethodDefOrigin, UnavailableReferenceMethod> UnavailableMethods = new();
        internal readonly Dictionary<string, Dictionary<DeclaringReference, UnavailableReferenceMethod>> UnavailablePublishedMethods = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, string> DeclarationAssemblyById = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, Dictionary<DeclaringReference, MemberBinding>> PublishedMethodById = new(StringComparer.Ordinal);
        internal readonly Dictionary<string, DeclaringReference> ConstructorOwnerById = new(StringComparer.Ordinal);
        internal readonly HashSet<string> ConflictingConstructorOwners = new(StringComparer.Ordinal);
        // Kotlin ABI TypeDefs by exact identity. Reference-owner hierarchy shapes live in each reference's catalog.
        internal readonly Dictionary<(string Assembly, string Owner), ReferenceTypeShape> ScopedKotlinTypeShapes = new();
        internal readonly ReferenceExecutablePayloads ExecutablePayloads;

        // A reflected TypeSpec applies the reference TypeDef's full frame, even
        // inside a nested argument. Its Kotlin hierarchy edge applies an alias
        // only to the ordinary positions. Source carriers never enter here.
        internal TypeNode.Fqn ReflectedHierarchyEdge(TypeNode.Fqn edge) =>
            edge?.Args == null ? edge : (TypeNode.Fqn)SourceDeclarationSignature.RewriteType(edge, named => {
                if (named.KotlinAssembly is not { } scope || named.Args == null ||
                    !AssembliesByName.TryGetValue(scope, out var assembly)) return named;
                var catalog = assembly.DotKt;
                return catalog.AliasesByTypeDef.ContainsKey(named.Name)
                    && catalog.NullableFrames.TryGetValue(named.Name, out var frame)
                        ? named with { Args = frame.OrdinaryArguments(named.Args) } : named;
            });

        internal Snapshot(List<ReferenceAssembly> assemblies, ManagedReferenceCatalog compileRefs,
            NativeSignatureReader nativeSignatures = null, bool metadataBuild = false, bool runtimeStdlibBuild = false,
            ReferenceMetadataUniverse universe = null, BirTargetRuntime targetRuntime = null,
            DefinitionImports imports = null)
        {
            NativeSignatures = nativeSignatures ?? new NativeSignatureReader();
            Assemblies = assemblies;
            HasUnavailableTypes = assemblies.Any(assembly => assembly.DotKt.UnavailableTypes.Count != 0);
            AssembliesByName = assemblies.ToDictionary(assembly => assembly.Name, StringComparer.OrdinalIgnoreCase);
            CompileRefs = compileRefs;
            MetadataBuild = metadataBuild;
            RuntimeStdlibBuild = runtimeStdlibBuild;
            Universe = universe ?? new ReferenceMetadataUniverse(compileRefs);
            DefinitionImports = imports;
            TargetRuntime = targetRuntime;
            LinkSignatures = new NativeSignatureReader(nominal: LinkSignatureNominal);
            ExecutablePayloads = new ReferenceExecutablePayloads(assemblies.Select(assembly =>
                new ReferenceExecutablePayloads.ScanInput(assembly.DotKt.KotlinDefaultsByDeclarationId,
                    assembly.DotKt.InlinePayloadsByDeclarationId)));
            foreach (var asm in assemblies)
            {
                IndexTypeCatalog(asm);
                foreach (var (definition, carrier) in asm.DotKt.ExistentialPhysicalByDefinition)
                {
                    ScopedExistentialCarriers.Add((asm.Name, definition), carrier);
                    ScopedExistentialDeclarations.Add((asm.Name, carrier), definition);
                }
                foreach (var kv in asm.DotKt.ExistentialPhysicalBySemanticOwner)
                {
                    var semantic = StripGenericArity(DottedFqn(kv.Key));
                    var physical = StripGenericArity(DottedFqn(kv.Value));
                    ScopedExistentialSemanticOwners.Add((asm.Name, kv.Value), semantic);
                    ExistentialPhysicalBySemanticOwner.Add(asm.Name, semantic, physical);
                    ExistentialSemanticByPhysicalOwner.Add(asm.Name, physical, semantic);
                }
                foreach (var (semantic, contracts) in asm.DotKt.ManagedReferenceContracts)
                {
                    if (!ManagedReferenceContracts.TryGetValue(semantic, out var current))
                        ManagedReferenceContracts.Add(semantic, current = new());
                    current.AddRange(contracts.Select(contract => (asm.Name, contract.Owner, contract.Slots, contract.Declaration, contract.Methods)));
                }
                foreach (var kv in asm.DotKt.CompanionStaticByPhysicalOwner)
                {
                    var physicalOwner = StripGenericArity(DottedFqn(kv.Key));
                    CompanionStaticByPhysicalOwner.Add(asm.Name, physicalOwner, kv.Value);
                }
                foreach (var kv in asm.DotKt.SingletonCompanionCarrierBySemanticOwner)
                {
                    var semanticOwner = StripGenericArity(DottedFqn(kv.Key));
                    // Keep the reflected metadata spelling (`Outer`1+$Companion`) as the value. Keys use dotted Kotlin
                    // vocabulary, but consumers that resolve the physical TypeDef must not have to guess where a dotted
                    // source separator becomes CLR's nested `+` separator.
                    var carrier = kv.Value;
                    SingletonCompanionCarrierBySemanticOwner.Add(asm.Name, semanticOwner, carrier);
                }
                foreach (var kv in asm.DotKt.CompanionSemanticOwnerByCarrier)
                {
                    var carrierKey = StripGenericArity(DottedFqn(kv.Key));
                    var semanticOwner = StripGenericArity(DottedFqn(kv.Value));
                    SemanticOwnerByCompanionCarrier.Add(asm.Name, carrierKey, semanticOwner);
                }
                foreach (var kv in asm.DotKt.CompanionCarrierByPhysicalOwner)
                {
                    var physicalOwner = StripGenericArity(DottedFqn(kv.Key));
                    CompanionCarrierByPhysicalOwner.Add(asm.Name, physicalOwner, kv.Value);
                }
                foreach (var kv in asm.DotKt.CompanionPhysicalOwnerBySemanticType)
                {
                    var semanticType = StripGenericArity(DottedFqn(kv.Key));
                    var physicalOwner = kv.Value;
                    CompanionPhysicalOwnerBySemanticType.Add(asm.Name, semanticType, physicalOwner);
                    CompanionSemanticTypeByPhysicalOwner.Add(asm.Name,
                        StripGenericArity(DottedFqn(physicalOwner)), semanticType);
                }
                foreach (var kv in asm.DotKt.GenericStaticCarrierBySemanticOwner)
                {
                    var semantic = StripGenericArity(DottedFqn(kv.Key));
                    GenericStaticCarrierBySemanticOwner.Add(asm.Name, semantic, kv.Value);
                    GenericStaticCarriers.Add(asm.Name, CarrierKey(kv.Value), kv.Value);
                }
                foreach (var h in asm.DotKt.HelperTypes) HelperTypes.Add(h);
                foreach (var missing in asm.DotKt.UnavailableMethods)
                {
                    UnavailableMethods.Add(missing.Origin, missing);
                    if (missing.Identity is { PhysicalOnly: false } source)
                    {
                        if (DeclarationById.ContainsKey(source.Id) || !UnavailableSourceMethods.TryAdd(source.Id, missing))
                            throw new InvalidDataException($"Conflicting Kotlin declaration identity '{source.Id}'");
                    }
                    else if (missing.Identity is { } physical)
                    {
                        if (!UnavailablePublishedMethods.TryGetValue(physical.Id, out var definitions))
                            UnavailablePublishedMethods.Add(physical.Id, definitions = new());
                        definitions.Add(missing.Owner, missing);
                    }
                }
                foreach (var m in asm.DotKt.MemberBindings)
                {
                    if (m is { Suspend: true, SuspendReturnType: not null, DeclaringReference: { } declaration })
                        LogicalSuspendResults.Add((declaration, m.MetadataToken));
                    if (m.DeclarationId is string declarationId)
                    {
                        if (UnavailableSourceMethods.ContainsKey(declarationId))
                            throw new InvalidDataException($"Conflicting Kotlin declaration identity '{declarationId}'");
                        if (!DeclarationById.TryAdd(declarationId, m))
                        {
                            var prior = DeclarationById[declarationId];
                            // Repeated rows are equivalent only when they describe the same MethodDef.
                            // The catalog has already collapsed approved reference/runtime twins.
                            if (SameDeclarationBinding(prior, m))
                                continue;
                            throw new InvalidOperationException(
                                $"conflicting Kotlin declaration identity '{declarationId}': "
                                + $"'{prior.Owner}.{prior.Name}' and '{m.Owner}.{m.Name}'");
                        }
                        DeclarationAssemblyById[declarationId] = asm.Name;
                    }
                    if (m.PublishedPhysicalId is { } published && m.DeclaringReference is { } physicalDeclaring)
                    {
                        var rowKey = $"{physicalDeclaring.ModuleVersionId:N}:{m.MetadataToken:X8}";
                        if (rowKey != published) PublishedMethodById.TryAdd(rowKey, new() { [physicalDeclaring] = m });
                        if (!PublishedMethodById.TryGetValue(published, out var physicalDefinitions))
                            PublishedMethodById.Add(published, physicalDefinitions = new());
                        if (!physicalDefinitions.TryAdd(physicalDeclaring, m)
                            && !SameDeclarationBinding(physicalDefinitions[physicalDeclaring], m))
                            throw new InvalidOperationException($"Conflicting published MethodDef identity '{published}' on '{physicalDeclaring.MetadataName}'");
                    }
                }
                foreach (var implementation in asm.DotKt.MethodImplBindings)
                {
                    var key = implementation.Body;
                    if (!MethodImplsByBody.TryGetValue(key, out var implementations))
                        MethodImplsByBody[key] = implementations = new List<MethodImplBinding>();
                    implementations.Add(implementation);
                }
                foreach (var (id, declaration) in asm.DotKt.ConstructorOwners)
                    if (!ConstructorOwnerById.TryAdd(id, declaration) && ConstructorOwnerById[id] != declaration)
                        ConflictingConstructorOwners.Add(id);
                // A relocated declaration may already be named by its exact CLR identity when a containing collection
                // slot is projected. Both identities retain the same trusted generic-static and existential contracts.
                foreach (var (spelling, definitions) in asm.DotKt.TypeSpellings)
                    foreach (var exact in definitions.Where(row => row.Value).Select(row => row.Key))
                    {
                        var declaration = StripGenericArity(DottedFqn(exact));
                        if (declaration == spelling) continue;
                        if (asm.DotKt.GenericStaticCarrierBySemanticOwner.TryGetValue(spelling, out var staticCarrier))
                            GenericStaticCarrierBySemanticOwner.Add(asm.Name, declaration, staticCarrier);
                        if (asm.DotKt.ExistentialPhysicalBySemanticOwner.TryGetValue(spelling, out var existential))
                            ExistentialPhysicalBySemanticOwner.Add(asm.Name, declaration,
                                StripGenericArity(DottedFqn(existential)));
                    }
            }
        }

        internal void IndexTypeCatalog(ReferenceAssembly reference)
        {
            // A Kotlin-scoped owner walks the semantic graph, not the CLR
            // edges of the reference facade. The physical catalog stays intact.
            foreach (var (name, shape) in reference.DotKt.TypeShapes)
                if (shape.NativeDeclaration == null)
                    ScopedKotlinTypeShapes.Add((reference.Name, name), shape with {
                        Base = ReflectedHierarchyEdge(shape.Base),
                        Interfaces = shape.Interfaces?.Select(ReflectedHierarchyEdge).ToArray(),
                    });
            foreach (var (spelling, definitions) in reference.DotKt.TypeSpellings)
            {
                if (!TypeKeysBySpelling.TryGetValue(spelling, out var keys)) TypeKeysBySpelling.Add(spelling, keys = new());
                foreach (var exact in definitions.Keys) keys.Add(new(reference.Name, exact));
            }
            foreach (var member in reference.DotKt.MemberBindings)
            {
                var physical = member.DeclarationPhysicalOwner
                    ?? throw new InvalidOperationException($"Reference member '{member.Owner}.{member.Name}' has no declaring TypeDef");
                AddMember(MembersByTypeDef, new(reference.Name, physical), member);
                AddMember(MembersBySemanticType, new(reference.Name, member.SemanticOwnerTypeDef ?? physical), member);
            }

            static void AddMember(Dictionary<ReferenceTypeKey, List<MemberBinding>> index, ReferenceTypeKey key, MemberBinding member)
            {
                if (!index.TryGetValue(key, out var members)) index.Add(key, members = new());
                members.Add(member);
            }
        }

        internal TypeNode.Fqn LinkSignatureNominal(string scope, string name)
        {
            var declaration = Universe.ResolveTypeIn(name, scope);
            return new TypeNode.Fqn(declaration == null ? name : ExactPhysicalMetadataName(declaration)) {
                Assembly = LinkAssemblyName(CompileRefs, MetadataBuild, declaration?.Assembly.GetName().Name ?? new AssemblyName(scope).Name),
            };
        }

        StdlibLinkMap _stdlibLinks;

        internal StdlibLinkMap StdlibLinks(Module reference, Module runtime) =>
            _stdlibLinks ??= StdlibLinkMap.Load(StdlibLinkMap.PathFor(reference.FullyQualifiedName),
                Universe.ModuleMetadata(reference), Universe.ModuleMetadata(runtime));

        internal ReferenceMetadataIndex OpenModule() => new(this, ownsSnapshot: false);

        public void Dispose() => Universe.Dispose();
    }
}
