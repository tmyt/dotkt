using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using DotKt.Toolchain;
using System.Reflection;
using static ReferenceMetadataReader;

sealed partial class ReferenceMetadataIndex
{
    static string CarrierKey(string name) => StripGenericArity(DottedFqn(name));

    internal TypeNode.Fqn SelectedStdlibKotlinType(string sourceName, TypeNode[] arguments)
    {
        return FindSelectedStdlibKotlinType(new(sourceName, arguments))
            ?? throw new InvalidOperationException($"The selected stdlib does not uniquely declare '{sourceName}'/{arguments.Length}");
    }

    // Initial selection for a compiler-authored protocol call: the configured stdlib owner (from
    // SelectedStdlibKotlinType) declares or publishes exactly one non-generic instance method (or, with an accessor
    // kind, property accessor) with this source name and parameter count. The result is that declaration's identity:
    // its id, or the owner's published inherited projection.
    internal string SelectedStdlibProtocolMethod(TypeNode.Fqn stdlibOwner, string sourceName, int parameterCount = 0,
        string accessorKind = null) => SelectStdlibProtocolMethod(stdlibOwner, sourceName, parameterCount,
            accessorKind, sourceDeclarationOnly: false);

    string SelectStdlibProtocolMethod(TypeNode.Fqn stdlibOwner, string sourceName, int parameterCount,
        string accessorKind, bool sourceDeclarationOnly)
    {
        if (stdlibOwner.KotlinAssembly == null || stdlibOwner.KotlinAssembly != CompileStdlibName)
            throw new InvalidOperationException($"'{stdlibOwner.Name}' is not an owner from the configured stdlib");
        List<MemberBinding> members;
        if (sourceDeclarationOnly)
        {
            if (SelectedTypeKey(stdlibOwner) is not { } key || DeclaredMembersOf(key) is not { } declarations) return null;
            members = declarations;
        }
        else if (!TryMembersByBirOwner(stdlibOwner, out members))
            throw new InvalidOperationException($"The selected stdlib owner '{stdlibOwner.Name}' has no indexed members");
        string Identity(MemberBinding member) => member.DeclarationId ?? (sourceDeclarationOnly ? null : member.PublishedPhysicalId);
        string SourceName(MemberBinding member) => member.DeclarationSourceName ?? member.SourceMethodName
            ?? (sourceDeclarationOnly ? null : member.Name);
        var selected = members.Where(member => !member.IsStatic && (accessorKind == null
                ? member.SourcePropertyName == null && SourceName(member) == sourceName
                : !member.IsPropertyBridge && member.SourcePropertyName == sourceName && member.AccessorKind == accessorKind)
            && member.ParamCount == parameterCount && member.MethodArity == 0
            && Identity(member) != null)
            .DistinctBy(Identity).ToArray();
        if (selected.Length == 0 && sourceDeclarationOnly) return null;
        return selected is [var single] ? Identity(single)
            : throw new InvalidOperationException($"The selected stdlib owner '{stdlibOwner.Name}' declares {selected.Length} '{sourceName}' protocol methods");
    }

    // Resolve a compiler recipe against its authoritative source surface. A
    // physical runtime slot (or a published inherited view) is not this declaration.
    internal (TypeNode.Fqn Owner, string Identity)? StdlibSourceProtocolDeclaration(string name, int ownerArity,
        string member, int parameterCount, bool getter)
    {
        var open = new TypeNode.Fqn(name, FormalArguments(ownerArity));
        if (_compilerRuntimeSourceTypes?.Contains(name) == true)
        {
            var methods = _compilerRuntimeSourceInstanceMethods[name].Where(method =>
                method.Name == member && method.Getter == getter && method.MethodArity == 0
                && method.Parameters.Length == parameterCount).ToArray();
            return methods.Length switch {
                0 => null,
                1 => (open, methods[0].Identity),
                _ => throw new InvalidOperationException($"The source stdlib owner '{name}' declares {methods.Length} '{member}' protocol methods"),
            };
        }
        return FindSelectedStdlibKotlinType(open) is { } owner
            && SelectStdlibProtocolMethod(owner, member, parameterCount, getter ? "get" : null, sourceDeclarationOnly: true) is { } identity
            ? (owner, identity) : null;
    }

    KotlinCollectionSlotSynthesis.ProtocolDeclarations _collectionProtocols;
    internal KotlinCollectionSlotSynthesis.ProtocolDeclarations CollectionProtocols =>
        _collectionProtocols ??= new(this);

    TypeNode.Fqn FindSelectedStdlibKotlinType(TypeNode.Fqn type)
    {
        var scope = CompileStdlibName;
        var arity = type.Args?.Length ?? 0;
        if (scope == null || !_snapshot.AssembliesByName.TryGetValue(scope, out var reference)
            || reference.DotKt.ResolveTypeDef(type.Name, arity) is not { } definition
            || !reference.DotKt.ArityMatches(definition, arity))
            return null;
        return type with { Name = definition, KotlinAssembly = reference.Name };
    }

    // Kotlin's built-in surface can be scope-free in BIR. A reflected edge
    // has a scope; bridge the two only through the selected stdlib TypeDef.
    internal bool IsSelectedStdlibVocabulary(TypeNode.Fqn vocabulary, TypeNode.Fqn scoped) =>
        vocabulary.DeclarationAssembly == null && scoped.DeclarationAssembly is { } scope
        && string.Equals(ManagedReferenceCatalog.PhysicalAssemblyName(scope),
            ManagedReferenceCatalog.PhysicalAssemblyName(CompileStdlibName), StringComparison.OrdinalIgnoreCase)
        && !IsLocalEmittedType(vocabulary.Name)
        && FindSelectedStdlibKotlinType(vocabulary) is { } selected
        && SameNominalTypeDefinition(selected, scoped);

    // A selected TypeDef as an owner node: scoped to its reference, except that the compile stdlib's own TypeDef for
    // a vocabulary spelling is that vocabulary, as a scanned row spells it.
    internal TypeNode.Fqn VocabularyOrScoped(TypeNode.Fqn scoped) =>
        scoped with { Assembly = null, KotlinAssembly = null } is var vocabulary
        && IsSelectedStdlibVocabulary(vocabulary, scoped) ? vocabulary : scoped;

    // A MemberRef's declaring head omits on the wire the scope its assembly states beside it. A consumer that reads
    // the head as an owner reads it in that assembly, never as a bare spelling another reference could answer.
    internal TypeNode SelectedOwner(MemberRefNode reference) =>
        reference.DeclaringType is TypeNode.Fqn { Assembly: null, KotlinAssembly: null } head
            ? VocabularyOrScoped(head with { Assembly = reference.Assembly }) : reference.DeclaringType;

    internal TypeNode.Fqn TrySelectStdlibType(TypeNode.Fqn type) =>
        type.ProducerRelative != true &&
        FindSelectedStdlibKotlinType(type with { Assembly = null, KotlinAssembly = null }) is { } selected
        && (type.DeclarationAssembly == null ? !IsLocalEmittedType(type.Name) : SameNominalTypeDefinition(selected, type))
            ? selected : null;

    internal SourceModuleIndex.Declaration? SelectedStdlibDeclaration(string id) =>
        id != null && TryReadSourceMethod(id, out var binding) && binding.DeclaringReference is { } source
        && string.Equals(source.AssemblyName, CompileStdlibName, StringComparison.OrdinalIgnoreCase)
            ? new(source.MetadataName, binding.DeclarationSourceName, binding.SourceParameterCount, binding.IsStatic) : null;

    // First selection of a compiler-defined CLR protocol, never of a user
    // overload. Its generated TypeDef owns one public method per operation.
    internal MethodInfo SelectStdlibExport(string declaringType, string operation, bool isStatic) =>
        ResolveRefTypeIn(declaringType, CompileStdlibName)?.GetMethod(operation, BindingFlags.DeclaredOnly |
            BindingFlags.Public | (isStatic ? BindingFlags.Static : BindingFlags.Instance));

    internal string SelectedPrimaryConstructorId(TypeNode.Fqn owner) =>
        MetadataDeclaredMembers.Constructors(ResolveSelectedType(owner))
            .Where(constructor => !constructor.IsStatic)
            .Select(ReadPrimaryConstructorId).Single(id => id != null);

    HashSet<string> _compilerRuntimeSourceTypes;
    sealed record SourceAlias(ClrAliasBinding Target, string Kind, int Arity, bool TypeAlias, NullableRepresentationFrame Frame = null);
    Dictionary<string, SourceAlias> _compilerSourceAliases;
    Dictionary<string, ValueRepresentationBinding> _compilerSourceRepresentations;
    readonly record struct RuntimeSourceConstructor(string Identity, bool? Primary, TypeNode[] Parameters);
    readonly record struct RuntimeSourceInstanceMethod(string Identity, string Name, int MethodArity,
        TypeNode[] Parameters, bool Getter);
    ILookup<string, RuntimeSourceConstructor> _compilerRuntimeSourceConstructors;
    ILookup<string, RuntimeSourceInstanceMethod> _compilerRuntimeSourceInstanceMethods;
    readonly Dictionary<(string Owner, bool Primary), (TypeNode.Fqn Owner, string Identity)> _compilerRuntimeConstructors = new();
    internal sealed record RuntimeInstanceSlot(TypeNode.Fqn Owner, string Identity, string Member, bool Getter, MethodInfo Reference = null)
    {
        internal BirCallInstance Call(IBirExpression receiver, TypeNode[] signature, IBirExpression[] arguments,
            TypeNode result = null, TypeNode[] ownerArguments = null, bool virtualDispatch = true)
        {
            var target = new SelectedKotlinInstance(ownerArguments == null ? Owner : Owner with { Args = ownerArguments },
                Identity, Member);
            var call = target.Call(OptionalField<IBirExpression>.Of(receiver), signature, arguments,
                result == null ? default : OptionalField<TypeNode>.Of(result), virtualDispatch);
            if (Getter) call.Prop = "get";
            return call;
        }

        internal BirMethodImpl Bind(BirMethodImpl descriptor)
        {
            descriptor.Owner = Owner;
            descriptor.SelectedReferenceMethod = Reference;
            descriptor.LocalOverrideTarget = Reference == null ? Identity : null;
            return descriptor;
        }

        internal (TypeNode[] Parameters, TypeNode Return) Signature(IEnumerable<BirFunctionDeclaration> localMethods,
            ReferenceMetadataIndex references)
        {
            if (Reference != null)
                return (Reference.GetParameters().Select(parameter => SelectedRowTypeNode(parameter.ParameterType, references)).ToArray(),
                    SelectedRowTypeNode(Reference.ReturnType, references));
            var declaration = localMethods.Single(method => method.DeclarationId.OrDefault() == Identity);
            return (declaration.Params.OrEmpty().Select(FunctionSignatureIdentity.SignatureType).ToArray(),
                declaration.Ret.OrDefault());
        }
    }
    readonly Dictionary<(string Owner, int OwnerArity, string Member, int MethodArity, int Parameters, bool Getter),
        RuntimeInstanceSlot> _compilerRuntimeInstanceSlots = new();

    internal void CaptureCompilerRuntimeDeclarations(IEnumerable<BirFileDeclaration> roots)
    {
        if (!CompilesStdlib) return;
        var types = roots.SelectMany(root => root.Types.OrEmpty()).Where(owner => owner.Name.HasValue).ToArray();
        var byName = types.ToDictionary(owner => owner.Name.Value, StringComparer.Ordinal);
        _compilerRuntimeSourceTypes = byName.Keys.ToHashSet(StringComparer.Ordinal);
        _compilerRuntimeSourceConstructors = types
            .SelectMany(owner => owner.Ctors.OrEmpty().Where(ctor => ctor.DeclarationId.HasValue)
                .Select(ctor => (Owner: owner.Name.Value, Constructor: new RuntimeSourceConstructor(
                    ctor.DeclarationId.Value, ctor.Primary.HasValue ? ctor.Primary.Value : null,
                    ctor.Params.OrEmpty().Select(parameter => BirGraphValue.CopyType(parameter.Type.OrDefault())).ToArray()))))
            .ToLookup(row => row.Owner, row => row.Constructor, StringComparer.Ordinal);
        NormalizeStdlibBindings(roots, types);

        _compilerSourceAliases = new(StringComparer.Ordinal);
        _compilerSourceRepresentations = new(StringComparer.Ordinal);
        foreach (var owner in types)
        {
            var attribute = owner.Attrs.OrEmpty().FirstOrDefault(value => value.Attr.OrDefault() is TypeNode.Fqn {
                Name: "kotlin.clr.ClrTypeAlias" or "kotlin.clr.ClrIntrinsic",
            });
            if (ClrAliasBinding.ReadSource(attribute) is not { } alias) continue;
            var typeAlias = attribute.Attr.Value is TypeNode.Fqn { Name: "kotlin.clr.ClrTypeAlias" };
            Add(owner, alias, typeAlias);
            var representation = owner.Attrs.OrEmpty().SingleOrDefault(value =>
                value.Attr.OrDefault() is TypeNode.Fqn { Name: ValueRepresentationLowering.TypeAttribute });
            var source = ValueRepresentationSourcePolicy.SourceClassifier(owner.Name.Value, representation);
            if (representation != null)
                _compilerSourceRepresentations.Add(source, ValueRepresentationSourcePolicy.ReadBinding(representation, owner.Attrs.OrEmpty()));
            if (source != owner.Name.Value)
            {
                if (!byName.TryGetValue(source, out var classifier))
                    throw new InvalidOperationException($"Local representation binding '{owner.Name.Value}' has no source declaration '{source}'");
                Add(classifier, alias, typeAlias);
            }
        }

        void Add(IBirTypeDeclaration classifier, ClrAliasBinding alias, bool typeAlias) =>
            _compilerSourceAliases.Add(classifier.Name.Value, new(alias, classifier.Kind.OrDefault() ?? "class",
                classifier.TypeParams.OrEmpty().Length, typeAlias));

        _compilerRuntimeSourceInstanceMethods = types
            .SelectMany(owner => owner.Methods.OrEmpty().Where(method =>
                    method.DeclarationId.HasValue && !method.Static.OrDefault())
                .Select(method => {
                    var property = KotlinPropertyAccessors.TryIdentity(method, out var name, out var role);
                    var recipeName = property ? role == "get" ? name : null
                        : method.DeclarationSourceName.OrDefault() ?? method.Name.OrDefault();
                    return (Owner: owner.Name.Value, Method: new RuntimeSourceInstanceMethod(
                        method.DeclarationId.Value, recipeName, method.TypeParams.OrEmpty().Length,
                        method.Params.OrEmpty().Select(parameter => BirGraphValue.CopyType(parameter.Type.OrDefault())).ToArray(), property));
                }).Where(row => row.Method.Name != null))
            .ToLookup(row => row.Owner, row => row.Method, StringComparer.Ordinal);
    }

    internal TypeNode.Fqn LocalAliasDefinitionToken(IBirTypeDeclaration declaration)
    {
        var name = declaration.Name.Value;
        return _compilerSourceAliases?.GetValueOrDefault(name) is { TypeAlias: true } alias
            ? ScopedTypeNode(DeclaredAliasDefinition(name, alias.Target, alias.Arity))
            : null;
    }

    // Record the exact local application's layout at the pass that materializes it, before moving alias shells.
    internal void CaptureLocalAliasFrames(IEnumerable<BirFileDeclaration> roots)
    {
        if (_compilerSourceAliases is not { Count: > 0 } aliases) return;
        foreach (var owner in roots.SelectMany(root => root.Types.OrEmpty()))
            if (owner.Name.OrDefault() is { } name && aliases.TryGetValue(name, out var selected))
                aliases[name] = selected with { Frame = NullableRepresentationViews.TypeFacts((BirGraphValue)owner)?.NullableFrame };
    }

    // A late producer may already be past semantic type projection. Select
    // the same compiler declaration, but publish its exact physical TypeDef.
    internal TypeNode.Fqn CompilerRuntimePhysicalDeclaration(string name)
    {
        var owner = CompilerRuntimeDeclaration(name);
        if (owner.DeclarationAssembly == null) return owner;
        var definition = ClrDefinitionType(ResolveSelectedType(owner));
        return definition with { Assembly = LinkAssemblyName(definition.Assembly) };
    }

    // Compiler recipes name a stdlib constructor role, not a candidate in an
    // application's overload set. Select once on that authority and carry the
    // resulting row through all later delegation and representation passes.
    internal (TypeNode.Fqn Owner, string Identity) CompilerRuntimeConstructor(string name, bool primary = true)
    {
        var key = (name, primary);
        if (_compilerRuntimeConstructors.TryGetValue(key, out var selected)) return selected;
        var owner = CompilerRuntimeDeclaration(name);
        var identity = owner.DeclarationAssembly == null
            ? _compilerRuntimeSourceConstructors?[name].Single(constructor => constructor.Primary == primary).Identity
            : CompileStdlibName == null ? null : MetadataDeclaredMembers.Constructors(ResolveSelectedType(owner))
                .Where(row => !row.IsStatic).Select(row => ReadKotlinConstructorId(row, primary)).Single(id => id != null);
        return _compilerRuntimeConstructors[key] = (owner, identity);
    }

    // For a recipe with explicit Kotlin parameter types, select the source row
    // before representation for a local stdlib build. Imported runtime aliases
    // are realized by their scoped classifier's CLR projection.
    internal (TypeNode.Fqn Owner, string Identity) CompilerRuntimeConstructor(string name, TypeNode[] parameters)
    {
        var owner = CompilerRuntimeDeclaration(name);
        var identity = owner.DeclarationAssembly == null && _compilerRuntimeSourceConstructors != null
            ? _compilerRuntimeSourceConstructors[name].Single(constructor => constructor.Parameters.Length == parameters.Length
                && constructor.Parameters.Zip(parameters, TypeNodeDataEquality.Equal).All(match => match)).Identity
            : null;
        return (owner, identity);
    }

    // Choose a fixed generated operation on the owning compiler stdlib.
    // The recipe's name is not a substitute for a MethodDef at any use site.
    internal RuntimeInstanceSlot CompilerRuntimeInstanceSlot(string name, string member, int parameters,
        bool getter = false, int ownerArity = 0, int methodArity = 0)
    {
        var key = (name, ownerArity, member, methodArity, parameters, getter);
        if (_compilerRuntimeInstanceSlots.TryGetValue(key, out var selected)) return selected;
        var owner = CompilerRuntimeDeclaration(name);
        if (owner.DeclarationAssembly == null)
        {
            if (_compilerRuntimeSourceInstanceMethods?[name].Where(method =>
                method.Getter == getter && method.MethodArity == methodArity
                && method.Parameters.Length == parameters && method.Name == member).ToArray() is not [var source])
                throw NoRuntimeSlot();
            return _compilerRuntimeInstanceSlots[key] = new(owner, source.Identity, member, getter);
        }
        var definition = ResolveSelectedType(ownerArity == 0 ? owner : owner with {
            Args = Enumerable.Range(0, ownerArity).Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray(),
        });
        var properties = MetadataDeclaredMembers.Properties(definition).ToArray();
        var accessors = getter ? null : properties.SelectMany(property => property.GetAccessors(nonPublic: true))
            .Select(method => method.MetadataToken).ToHashSet();
        var declared = getter
            ? properties.Select(property => (Method: property.GetGetMethod(nonPublic: true), Property: property.Name))
            : MetadataDeclaredMembers.Methods(definition).Where(method => !accessors.Contains(method.MetadataToken))
                .Select(method => (Method: method, Property: (string)null));
        if (declared.Where(row => row.Method != null && !row.Method.IsStatic
                && row.Method.GetGenericArguments().Length == methodArity
                && row.Method.GetParameters().Length == parameters)
            .Select(row => (row.Method, Slot: ReadRuntimeInstanceRole(row.Method, row.Property)))
            .Where(row => row.Slot?.Name == member).ToArray() is not [var imported])
            throw NoRuntimeSlot();
        return _compilerRuntimeInstanceSlots[key] = new(owner, imported.Slot.Value.Identity, member, getter, imported.Method);

        InvalidOperationException NoRuntimeSlot() => new($"bir2cir: compiler runtime slot '{name}.{member}' has no unique selected MethodDef");
    }

    // Overloaded compiler protocols specify their Kotlin declaration, never an erased signature to search on CLR.
    internal RuntimeInstanceSlot CompilerRuntimeInstanceSlot(string name, string member, TypeNode[] parameters)
    {
        var owner = CompilerRuntimeDeclaration(name);
        var producer = owner.DeclarationAssembly == null ? null : CompileStdlibName;
        var expected = parameters.Select(ParameterKey).ToArray();
        if (owner.DeclarationAssembly == null)
        {
            if (_compilerRuntimeSourceInstanceMethods?[name].Where(method => !method.Getter && method.MethodArity == 0 && method.Name == member
                    && Matches(method.Parameters))
                .ToArray() is not [var source])
                throw NoDeclaration();
            return new(owner, source.Identity, member, Getter: false);
        }
        if (SelectedTypeKey(owner) is not { } key || DeclaredMembersOf(key) is not { } declarations
            || declarations.Where(candidate => !candidate.IsStatic && !candidate.Suspend && candidate.MethodArity == 0
                    && candidate.SourcePropertyName == null && candidate.DeclarationId != null
                    && candidate.DeclarationSourceName == member
                    && Matches(candidate.DeclarationSemanticParams ?? candidate.KotlinParameterTypes))
                .ToArray() is not [var declaration])
            throw NoDeclaration();
        var selected = SelectedReferenceMethod(declaration)
            ?? throw new InvalidOperationException($"Compiler runtime slot '{name}.{member}' has no selected MethodDef");
        return new(owner, declaration.DeclarationId, member, Getter: false, selected);

        // Unscoped Kotlin vocabulary here belongs to the protocol's stdlib. Normalize only that
        // scope and its ref/runtime spellings, not source shape or explicitly foreign classifiers.
        TypeNode ParameterKey(TypeNode type) => type == null ? null : SourceDeclarationSignature.RewriteType(type,
            classifier => classifier.Assembly != null ? classifier : classifier with {
                KotlinAssembly = classifier.KotlinAssembly is { } scope ? ScopedReference(scope)?.Name ?? scope : producer,
            });
        bool Matches(TypeNode[] declared) => declared != null && declared.Length == expected.Length
            && declared.Select(ParameterKey).Zip(expected, TypeNodeDataEquality.Equal).All(match => match);
        InvalidOperationException NoDeclaration() =>
            new($"Compiler runtime slot '{name}.{member}' has no unique source declaration");
    }

    // Carrier relations are facts of the selected Kotlin declaration. A
    // scope-bearing owner never consults another assembly's relation.
    string CarrierFactScope(TypeNode.Fqn owner)
    {
        var scope = owner.DeclarationAssembly;
        return scope != null && _snapshot.CompileRefs.TryGet(new AssemblyName { Name = scope }, out var reference)
            ? reference.Identity.Name : scope;
    }


    // The assemblies whose owner facts an unscoped spelling may read, as in VocabularyNames.Candidates: the compile
    // stdlib and the platform for compiler vocabulary, the stdlib's reference twin for a declaration of the stdlib
    // being compiled, and none (null) for any other local declaration.
    internal Func<string, bool> UnscopedFactAssemblies(string spelling)
    {
        var stdlib = ScopedReference(CompileStdlibName)?.Name;
        bool Stdlib(string assembly) => stdlib != null && string.Equals(assembly, stdlib, StringComparison.OrdinalIgnoreCase);
        if (IsLocalEmittedType(spelling)) return CompilesStdlib ? Stdlib : null;
        return assembly => Stdlib(assembly) || IsPlatformAssembly(assembly);
    }

    bool TryOwnerFact<T>(ScopedOwnerFacts<T> index, string key, TypeNode.Fqn owner, out string producer, out T value) =>
        index.TryGetValue(key, CarrierFactScope(owner), owner.DeclarationAssembly == null ? UnscopedFactAssemblies(owner.Name) : null,
            out producer, out value);

    bool TryCarrier(ScopedOwnerFacts<string> index, TypeNode.Fqn owner, out TypeNode.Fqn carrier)
    {
        carrier = null;
        if (!TryOwnerFact(index, CarrierKey(owner.Name), owner, out var producer, out var name))
            return false;
        carrier = CarrierAt(producer, name);
        return true;
    }

    // A relation's target belongs to the producer of the selected row, not to
    // the incoming spelling. Keep the Kotlin scope until physical lowering.
    static TypeNode.Fqn CarrierAt(string producer, string name) => new(name) {
        KotlinAssembly = producer,
    };

    internal bool TryGenericStaticCarrier(TypeNode.Fqn owner, out TypeNode.Fqn carrier) =>
        TryCarrier(_snapshot.GenericStaticCarrierBySemanticOwner, owner, out carrier);

    internal bool TryDeclaredGenericStaticCarrier(TypeNode.Fqn owner, out TypeNode.Fqn carrier) =>
        TryCarrier(_snapshot.GenericStaticCarriers, owner, out carrier);

    internal bool TryCompanionPhysicalOwner(TypeNode.Fqn owner, out TypeNode.Fqn carrier) =>
        TryCarrier(_snapshot.CompanionPhysicalOwnerBySemanticType, owner, out carrier);

    internal bool TryCompanionSemanticType(TypeNode.Fqn physical, out TypeNode.Fqn owner) =>
        TryCarrier(_snapshot.CompanionSemanticTypeByPhysicalOwner, physical, out owner);

    internal bool TryCompanionCarrierByPhysicalOwner(TypeNode.Fqn owner, out TypeNode.Fqn carrier) =>
        TryCarrier(_snapshot.CompanionCarrierByPhysicalOwner, owner, out carrier);

    internal bool TryCompanionSemanticOwner(TypeNode.Fqn carrier, out TypeNode.Fqn owner) =>
        TryCarrier(_snapshot.SemanticOwnerByCompanionCarrier, carrier, out owner);

    internal bool TryCompanionIsStatic(TypeNode.Fqn owner, out bool isStatic) =>
        TryOwnerFact(_snapshot.CompanionStaticByPhysicalOwner, CarrierKey(owner.Name), owner, out _, out isStatic);

    internal bool TryCompanionMetadataCarrier(TypeNode.Fqn owner, out TypeNode.Fqn carrier)
    {
        carrier = null;
        // An unqualified local TypeDef is already selected. Only an explicitly
        // scoped use can select a referenced carrier with the same spelling.
        if (owner.DeclarationAssembly == null && IsLocalEmittedType(owner.Name)) return false;
        return TryCompanionSemanticType(owner, out var semantic) && TryCompanionPhysicalOwner(semantic, out carrier);
    }
}
