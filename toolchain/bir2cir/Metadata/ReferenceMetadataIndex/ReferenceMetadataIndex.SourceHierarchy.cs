using System;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Text.Json.Nodes;
using DotKt.Bir;

sealed partial class ReferenceMetadataIndex
{
    // A late semantic-supertype query starts with a materialized physical application. Select its authored
    // ordinary arguments before following source edges; subsequent source applications already have source arity.
    internal TypeNode[] SourceArgumentsOfPhysicalOwner(TypeNode.Fqn owner) =>
        SourceHierarchyFrame(owner)?.OrdinaryArguments(owner.Args ?? Array.Empty<TypeNode>())
            ?? owner.Args ?? Array.Empty<TypeNode>();

    // Source carriers use declaration-relative TVs; a Kotlin inner application is own-first.
    // Close those TVs through the authored declaration/application correspondence, before representation lowering.
    public JsonArray SourceDeclarationArguments(JsonNode ownerNode)
        => SourceDeclarationArguments(TypeJson.Read(ownerNode)) is { } arguments ? new JsonArray(arguments.Select(TypeJson.Write).ToArray()) : null;

    internal TypeNode[] SourceDeclarationArguments(TypeNode ownerNode)
    {
        if (ownerNode is not TypeNode.Fqn { Args: { Length: > 0 } args } owner) return null;
        var lookup = owner with { Name = SourceHierarchyName(owner) };
        var application = SourceHierarchyFrame(lookup);
        if (application == null) return args.ToArray();
        if (args.Length != application.SourceArity)
            throw new InvalidOperationException($"Source carrier owner '{lookup.Name}' has an inconsistent argument frame");
        var declaration = OwnerRepresentationFrame(lookup);
        return Enumerable.Range(0, application.SourceArity).Select(index => {
            var physical = declaration?.SourcePosition(index) ?? index;
            var source = (TypeNode.Tv)application.SemanticVariable(new TypeNode.Tv("type", physical));
            return args[source.I];
        }).ToArray();
    }

    // Early owner projection consumes Kotlin applications; the late MemberRef binder still
    // uses TryReferenceTypeShape's physical graph. Frame roles and source edge carriers
    // are declaration facts, not hints to infer from generated names or argument counts.
    public bool TryReferenceSourceTypeShape(TypeNode.Fqn owner, out int typeParamCount,
        out TypeNode.Fqn baseType, out TypeNode.Fqn[] interfaces,
        Action<TypeNode.Fqn, TypeNode.Fqn, bool> linkedEdge = null)
    {
        typeParamCount = 0;
        baseType = null;
        interfaces = Array.Empty<TypeNode.Fqn>();
        if (owner == null || IsAliasedOwner(owner)) return false;
        var lookup = owner with { Name = SourceHierarchyName(owner) };
        if (!TryReferenceTypeShapeValue(lookup, out var physical)) return false;
        var ownerFrame = SourceHierarchyFrame(lookup);
        var declarationFrame = OwnerRepresentationFrame(lookup);
        // Carriers retain declaration-relative source TVs, whereas the caller supplies
        // own-first Kotlin applications. Physical edges additionally need role restoration.
        TypeNode RestoreVariable(TypeNode.Tv variable, bool source) => ownerFrame == null ? variable
            : ownerFrame.SemanticVariable(source && declarationFrame != null
                ? new TypeNode.Tv(variable.Scope, declarationFrame.SourcePosition(variable.I)) : variable);
        typeParamCount = ownerFrame?.SourceArity ?? physical.TypeParamCount;
        TypeNode Restore(TypeNode type, bool source) => type switch
        {
            null => null,
            TypeNode.Tv { Scope: "type" } tv => RestoreVariable(tv, source),
            TypeNode.Fqn named => RestoreNamed(named, source),
            TypeNode.Nullable nullable => new TypeNode.Nullable(Restore(nullable.Of, source)),
            TypeNode.Oblivious oblivious => new TypeNode.Oblivious(Restore(oblivious.Of, source)),
            TypeNode.Projection projection => new TypeNode.Projection(projection.Variance, Restore(projection.Of, source)),
            TypeNode.Array array => new TypeNode.Array(Restore(array.Elem, source), array.Rank, array.SzArray),
            TypeNode.ByRef byRef => new TypeNode.ByRef(Restore(byRef.Of, source)),
            TypeNode.Ptr pointer => new TypeNode.Ptr(Restore(pointer.Of, source)),
            TypeNode.Mod modifier => new TypeNode.Mod(modifier.Req, Restore(modifier.M, source), Restore(modifier.Of, source)),
            TypeNode.Fn fn => new TypeNode.Fn(fn.Suspend, Restore(fn.Ret, source),
                fn.Params.Select(arg => Restore(arg, source)).ToArray(), Restore(fn.Recv, source), fn.Clr,
                fn.Ctx?.Select(arg => Restore(arg, source)).ToArray()),
            _ => type,
        };
        TypeNode.Fqn RestoreNamed(TypeNode.Fqn named, bool source)
        {
            var args = named.Args;
            if (!source && args != null && SourceHierarchyFrame(named) is { } frame)
                args = frame.OrdinaryArguments(args);
            return named with { Name = SourceHierarchyName(named), Args = args?.Select(arg => Restore(arg, source)).ToArray() };
        }
        baseType = physical.SourceFacts?.Base is { } sourceBase
            ? Restore(sourceBase, source: true) as TypeNode.Fqn
            : Restore(physical.Base, source: false) as TypeNode.Fqn;
        if (baseType != null && physical.Base != null) linkedEdge?.Invoke(baseType, physical.Base, false);
        var edges = physical.SourceFacts is { InterfaceRows.IsDefaultOrEmpty: false } || lookup.KotlinAssembly != null
            ? SourceInterfaceEdges(DefinitionOf(lookup), physical.SourceFacts, linkedEdge != null)
            : physical.Interfaces.Select(edge => (Source: (TypeNode.Fqn)null, Physical: edge));
        interfaces = edges.Select(pair =>
        {
            var source = (TypeNode.Fqn)Restore(pair.Source ?? pair.Physical, pair.Source != null);
            if (pair.Physical != null) linkedEdge?.Invoke(source, pair.Physical, true);
            return source;
        }).Distinct().ToArray();
        return true;
    }

    // Reflection's GetInterfaces() includes ancestors. A source correction
    // belongs only to the direct edges of this exact TypeDef. The caller's
    // hierarchy walk visits the remaining ancestors in their own frames.
    IEnumerable<(TypeNode.Fqn Source, TypeNode.Fqn Physical)> SourceInterfaceEdges(
        Type owner, TypeHierarchyMetadata facts, bool linkPhysical)
    {
        var reader = _snapshot.Universe.ModuleMetadata(owner.Module);
        var definition = reader.GetTypeDefinition((TypeDefinitionHandle)MetadataTokens.Handle(owner.MetadataToken));
        TypeNode.Fqn Nominal(string scope, string name)
        {
            // Read the same compile surface as the reflected base. Linking
            // just the interface to the runtime twin splits a shared frame.
            var selected = ScopedDefinition(owner, reader, scope, name, referenceSurface: true);
            return ReferenceMetadataReader.HasKotlinOwnerContract(selected)
                ? new TypeNode.Fqn(ReferenceMetadataReader.ExactPhysicalMetadataName(selected)) {
                    KotlinAssembly = selected.Assembly.GetName().Name }
                : ClrDefinitionType(selected);
        }
        foreach (var (row, source) in MetadataAttributes.DeclaredInterfaces(definition, facts))
        {
            // A function supertype is not a nominal CLR interface.
            if (source != null && source is not TypeNode.Fqn) continue;
            yield return (source as TypeNode.Fqn, row.IsNil || (source != null && !linkPhysical) ? null : (TypeNode.Fqn)NativeSignatureReader.Type(reader,
                reader.GetInterfaceImplementation(row).Interface, nominal: Nominal));
        }
    }

    string SourceHierarchyName(string name) => Vocabulary.SemanticTypeDefs.TryGetValue(name, out var exact) ? exact : name;

    string SourceHierarchyName(TypeNode.Fqn owner) =>
        owner.KotlinAssembly is { } scope
            ? KotlinMetadataName(ScopedOwnerMetadata(scope), owner) ?? owner.Name
            : owner.Assembly == null ? SourceHierarchyName(owner.Name) : owner.Name;

    // Each index belongs to the selected producer. Public definitions that do not carry a
    // Kotlin ABI shape still have a producer TypeDef entry, including nested classifier names.
    // Decode a spelling inside one selected assembly: its DotKt declaration when the spelling is a Kotlin source
    // name, otherwise the TypeDef it names. The assembly is already chosen; ambiguity inside it is an error.
    static string KotlinMetadataName(ReferenceDotKtMetadata metadata, TypeNode.Fqn owner)
    {
        if (metadata == null) return null;
        if (metadata.PhysicalTypeShapes.ContainsKey(owner.Name)
            && (HasExactOwnerPunctuation(owner.Name) || owner.Args is not { Length: > 0 }))
            return owner.Name;
        return metadata.ResolveTypeDef(owner.Name, owner.Args?.Length, semanticOnly: true)
            ?? metadata.ResolveTypeDef(owner.Name, owner.Args?.Length ?? 0);
    }

    internal BirTypeLowering.SelectedKotlinRepresentation SelectedKotlinType(TypeNode.Fqn owner)
    {
        if (owner.KotlinAssembly is not { } scope)
            throw new ArgumentException("An imported Kotlin classifier must have a selected authority", nameof(owner));
        var metadata = ScopedOwnerMetadata(scope);
        var exact = KotlinMetadataName(metadata, owner);
        if (exact == null)
            throw new InvalidOperationException($"No definition for selected Kotlin classifier '{owner.Name}' in '{scope}'");
        return RepresentationOf(metadata, exact);
    }

    internal BirTypeLowering.SelectedKotlinRepresentation SelectedKotlinType(Type definition)
    {
        var exact = ReferenceMetadataReader.ExactPhysicalMetadataName(definition);
        return RepresentationOf(ScopedOwnerMetadata(definition.Assembly.GetName().Name), exact);
    }

    static BirTypeLowering.SelectedKotlinRepresentation RepresentationOf(ReferenceDotKtMetadata metadata, string exact) =>
        new(exact,
            metadata?.AliasesByTypeDef.GetValueOrDefault(exact),
            metadata?.NullableFrames.GetValueOrDefault(exact));

    internal bool TryResolveClrOwner(TypeNode.Fqn owner, out string target, out string kind)
    {
        target = kind = null;
        if (owner.Assembly != null || owner.ProducerRelative == true) return false;
        if (owner.KotlinAssembly is { } scope)
        {
            var binding = ReadAlias(ScopedOwnerMetadata(scope), owner, out kind);
            target = binding?.Name;
            return binding != null;
        }
        return TryGetLocalTypeAlias(owner, out target, out kind) ? target != null
            : TryResolveClrOwner(owner.Name, out target, out kind);
    }

    // The @ClrTypeAlias declaration an owner names: its binding (target name plus provider) as its metadata carries
    // it. This is the only authority an alias target is selected from.
    internal ClrAliasBinding DeclaredClrAlias(TypeNode.Fqn owner) => DeclaredClrAlias(owner, out _);

    // `arity` is the declaration's Kotlin ordinary arity, which no single use's argument list changes.
    internal ClrAliasBinding DeclaredClrAlias(TypeNode.Fqn owner, out int arity)
    {
        arity = 0;
        if (owner.Assembly != null || owner.ProducerRelative == true) return null;
        if (owner.KotlinAssembly is { } scope) return ReadAlias(ScopedOwnerMetadata(scope), owner, out _, out arity);
        if (TryGetLocalAliasBinding(owner, out var local, out _, out arity)) return local;
        // Unscoped compiler vocabulary can name the selected stdlib declaration.
        // It cannot acquire a binding from a same-named unrelated DLL.
        return (CompileStdlibName is { } stdlib ? ReadAlias(ScopedOwnerMetadata(stdlib), owner, out _, out arity) : null)
            ?? (FoundationalReferenceAlias(BareOwnerFqn(owner.Name)) is { } foundational ? new ClrAliasBinding(foundational) : null);
    }

    // True means the owner is local even if the selected declaration has no alias.
    internal bool TryGetLocalTypeAlias(TypeNode.Fqn owner, out string target, out string kind)
    {
        var local = TryGetLocalAliasBinding(owner, out var binding, out kind, out _);
        target = binding?.Name;
        return local;
    }

    bool TryGetLocalAliasBinding(TypeNode.Fqn owner, out ClrAliasBinding target, out string kind, out int arity)
    {
        target = null;
        kind = null;
        arity = 0;
        if (owner.DeclarationAssembly != null || owner.ProducerRelative == true || !IsLocalEmittedType(owner.Name)) return false;
        if (_compilerSourceAliases?.TryGetValue(owner.Name, out var declared) == true)
            (target, kind, arity) = (declared.Target, declared.Kind, declared.Arity);
        return true;
    }

    internal NullableRepresentationFrame AliasOwnerFrame(TypeNode.Fqn owner)
    {
        if (owner.Assembly != null || owner.ProducerRelative == true) return null;
        if (owner.KotlinAssembly != null) return SelectedKotlinType(owner).Frame;
        if (IsLocalEmittedType(owner.Name)) return _compilerSourceAliases?.GetValueOrDefault(owner.Name)?.Frame;
        return OwnerRepresentationFrame(owner);
    }

    static ClrAliasBinding ReadAlias(ReferenceDotKtMetadata metadata, TypeNode.Fqn owner, out string kind) =>
        ReadAlias(metadata, owner, out kind, out _);

    static ClrAliasBinding ReadAlias(ReferenceDotKtMetadata metadata, TypeNode.Fqn owner, out string kind, out int arity)
    {
        kind = null;
        arity = 0;
        var definition = KotlinMetadataName(metadata, owner);
        if (definition == null || !metadata.AliasesByTypeDef.TryGetValue(definition, out var binding)) return null;
        kind = metadata.PhysicalTypeKinds[definition];
        arity = metadata.NullableFrames.GetValueOrDefault(definition)?.SourceArity
            ?? (metadata.PhysicalTypeShapes.TryGetValue(definition, out var shape) ? shape.TypeParamCount : 0);
        return binding;
    }

    NullableRepresentationFrame SourceHierarchyFrame(string name) =>
        Vocabulary.Fact(SourceHierarchyName(name), null, SourceHierarchyFrame);

    NullableRepresentationFrame SourceHierarchyFrame(ReferenceTypeKey key)
    {
        var name = key.ToString();
        if (NullableFrameOf(key) != null)
            return new InnerApplicationFrames(Array.Empty<JsonNode>(), this)
                .Project(Catalog(key).NullableFrames, retainPhysicalOrder: true, key.MetadataName, Catalog(key))[key.MetadataName];
        if (!TryInnerCapture(key, out var captured, out var outerKey) || captured == 0) return null;
        if (PhysicalShapeOf(key) is not { } inner || PhysicalShapeOf(outerKey) is not { } outer)
            throw new InvalidOperationException($"Referenced inner type '{name}' has no declaring owner shape");
        // The recorded inner width owns capture membership even without representation companions.
        // Recurse through its declared owner to preserve multi-level [own..., outer...] ordering.
        var enclosing = SourceHierarchyFrame(outerKey)
            ?? new NullableRepresentationFrame(outer.TypeParamCount, Array.Empty<int>());
        if (enclosing.SourceArity != captured)
            throw new InvalidOperationException($"Referenced inner type '{name}' has an inconsistent captured frame");
        return new NullableRepresentationFrame(inner.TypeParamCount, Array.Empty<int>())
            .WithEnclosingPrefix(enclosing, inner.TypeParamCount - captured);
    }
}
