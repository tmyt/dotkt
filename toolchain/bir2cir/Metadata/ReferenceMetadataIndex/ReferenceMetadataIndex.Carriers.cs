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
        string accessorKind = null)
    {
        if (stdlibOwner.KotlinAssembly == null || stdlibOwner.KotlinAssembly != CompileStdlibName)
            throw new InvalidOperationException($"'{stdlibOwner.Name}' is not an owner from the configured stdlib");
        if (!TryMembersByBirOwner(stdlibOwner, out var members))
            throw new InvalidOperationException($"The selected stdlib owner '{stdlibOwner.Name}' has no indexed members");
        var selected = members.Where(member => !member.IsStatic && (accessorKind == null
                ? member.SourcePropertyName == null && (member.DeclarationSourceName ?? member.SourceMethodName ?? member.Name) == sourceName
                : !member.IsPropertyBridge && member.SourcePropertyName == sourceName && member.AccessorKind == accessorKind)
            && member.ParamCount == parameterCount && member.MethodArity == 0
            && (member.DeclarationId ?? member.PublishedPhysicalId) != null)
            .DistinctBy(member => member.DeclarationId ?? member.PublishedPhysicalId).ToArray();
        return selected is [var single] ? single.DeclarationId ?? single.PublishedPhysicalId
            : throw new InvalidOperationException($"The selected stdlib owner '{stdlibOwner.Name}' declares {selected.Length} '{sourceName}' protocol methods");
    }

    TypeNode.Fqn FindSelectedStdlibKotlinType(TypeNode.Fqn type)
    {
        var scope = CompileStdlibName;
        if (scope == null || !_assembliesByName.TryGetValue(scope, out var reference)
            || !reference.DotKt.ExactPhysicalTypeByDottedName.TryGetValue(
                OwnerIdentity(type.Name, type.Args?.Length ?? 0), out var definition) || definition == null)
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

    internal TypeNode.Fqn TrySelectStdlibType(TypeNode.Fqn type) =>
        type.ProducerRelative != true &&
        FindSelectedStdlibKotlinType(type with { Assembly = null, KotlinAssembly = null }) is { } selected
        && (type.DeclarationAssembly == null ? !IsLocalEmittedType(type.Name) : SameNominalTypeDefinition(selected, type))
            ? selected : null;

    internal SourceModuleIndex.Declaration? SelectedStdlibDeclaration(string id) =>
        id != null && _declarationById.TryGetValue(id, out var binding) && binding.DeclaringReference is { } source
        && string.Equals(source.AssemblyName, CompileStdlibName, StringComparison.OrdinalIgnoreCase)
            ? new(source.MetadataName, binding.DeclarationSourceName, binding.ParamCount, binding.IsStatic) : null;

    internal MethodInfo SelectedStdlibPublishedMethod(string declaringType, string id) =>
        TryPublishedMethodDefinition(ResolveRefTypeIn(declaringType, CompileStdlibName), id, out var selected)
            ? SelectedReferenceMethod(selected) : null;

    internal string SelectedPrimaryConstructorId(TypeNode.Fqn owner) =>
        MetadataDeclaredMembers.Constructors(ResolveSelectedType(owner))
            .Where(constructor => !constructor.IsStatic)
            .Select(ReadPrimaryConstructorId).Single(id => id != null);

    HashSet<string> _compilerRuntimeSourceTypes;
    Dictionary<string, (string Target, string Kind)> _compilerSourceAliases;
    readonly record struct RuntimeSourceConstructor(string Identity, bool? Primary, TypeNode[] Parameters);
    readonly record struct RuntimeSourceInstanceMethod(string Identity, string Name, int Parameters);
    ILookup<string, RuntimeSourceConstructor> _compilerRuntimeSourceConstructors;
    ILookup<string, RuntimeSourceInstanceMethod> _compilerRuntimeSourceInstanceMethods;
    readonly Dictionary<(string Owner, bool Primary), (TypeNode.Fqn Owner, string Identity)> _compilerRuntimeConstructors = new();
    internal sealed record RuntimeInstanceSlot(TypeNode.Fqn Owner, string Identity, MethodInfo Reference = null);
    readonly Dictionary<(string Owner, string Member, int Parameters, bool Getter), RuntimeInstanceSlot> _compilerRuntimeInstanceSlots = new();

    internal void CaptureCompilerRuntimeDeclarations(IEnumerable<BirFileDeclaration> roots)
    {
        if (!CompilesStdlib) return;
        var types = roots.SelectMany(root => root.Types.OrEmpty()).Where(owner => owner.Name.HasValue).ToArray();
        _compilerRuntimeSourceTypes = types.Select(owner => owner.Name.Value).ToHashSet(StringComparer.Ordinal);
        _compilerSourceAliases = new(StringComparer.Ordinal);
        foreach (var owner in types)
        {
            var attribute = owner.Attrs.OrEmpty().FirstOrDefault(value => value.Attr.OrDefault() is TypeNode.Fqn {
                Name: "kotlin.clr.ClrTypeAlias" or "kotlin.clr.ClrIntrinsic",
            });
            var argument = attribute?.Args.OrEmpty().FirstOrDefault() switch {
                BirConstant value => value.Value.OrDefault(),
                BirAttributeLiteral value => value.Value.OrDefault(),
                _ => null,
            };
            if (argument is BirLiteral.TextLiteral target)
                _compilerSourceAliases.Add(owner.Name.Value, (target.Value, owner.Kind.OrDefault() ?? "class"));
        }
        _compilerRuntimeSourceConstructors = types
            .SelectMany(owner => owner.Ctors.OrEmpty().Where(ctor => ctor.DeclarationId.HasValue)
                .Select(ctor => (Owner: owner.Name.Value, Constructor: new RuntimeSourceConstructor(
                    ctor.DeclarationId.Value, ctor.Primary.HasValue ? ctor.Primary.Value : null,
                    ctor.Params.OrEmpty().Select(parameter => BirGraphValue.CopyType(parameter.Type.OrDefault())).ToArray()))))
            .ToLookup(row => row.Owner, row => row.Constructor, StringComparer.Ordinal);
        _compilerRuntimeSourceInstanceMethods = types
            .SelectMany(owner => owner.Methods.OrEmpty().Where(method =>
                    method.DeclarationId.HasValue && !method.Static.OrDefault()
                    && !method.PropertyAccessor.HasValue && method.TypeParams.OrEmpty().Length == 0)
                .Select(method => (Owner: owner.Name.Value, Method: new RuntimeSourceInstanceMethod(
                    method.DeclarationId.Value, method.DeclarationSourceName.OrDefault() ?? method.Name.OrDefault(),
                    method.Params.OrEmpty().Length))))
            .ToLookup(row => row.Owner, row => row.Method, StringComparer.Ordinal);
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
    internal RuntimeInstanceSlot CompilerRuntimeInstanceSlot(string name, string member, int parameters, bool getter = false)
    {
        var key = (name, member, parameters, getter);
        if (_compilerRuntimeInstanceSlots.TryGetValue(key, out var selected)) return selected;
        var owner = CompilerRuntimeDeclaration(name);
        if (owner.DeclarationAssembly == null)
        {
            // Local range getters already link to their owned method occurrences.
            if (getter || _compilerRuntimeSourceInstanceMethods?[name].Where(method =>
                method.Parameters == parameters && method.Name == member).ToArray() is not [var source])
                throw NoRuntimeSlot();
            return _compilerRuntimeInstanceSlots[key] = new(owner, source.Identity);
        }
        var definition = ResolveSelectedType(owner);
        var properties = MetadataDeclaredMembers.Properties(definition).ToArray();
        var accessors = getter ? null : properties.SelectMany(property => property.GetAccessors(nonPublic: true))
            .Select(method => method.MetadataToken).ToHashSet();
        var declared = getter
            ? properties.Select(property => (Method: property.GetGetMethod(nonPublic: true), Property: property.Name))
            : MetadataDeclaredMembers.Methods(definition).Where(method => !accessors.Contains(method.MetadataToken))
                .Select(method => (Method: method, Property: (string)null));
        if (declared.Where(row => row.Method != null && !row.Method.IsStatic && !row.Method.IsGenericMethod
                && row.Method.GetParameters().Length == parameters)
            .Select(row => (row.Method, Slot: ReadRuntimeInstanceRole(row.Method, row.Property)))
            .Where(row => row.Slot?.Name == member).ToArray() is not [var imported])
            throw NoRuntimeSlot();
        return _compilerRuntimeInstanceSlots[key] = new(owner, imported.Slot.Value.Identity, imported.Method);

        InvalidOperationException NoRuntimeSlot() => new($"bir2cir: compiler runtime slot '{name}.{member}' has no unique selected MethodDef");
    }

    // Carrier relations are facts of the selected Kotlin declaration. A
    // scope-bearing owner never consults another assembly's relation.
    string CarrierFactScope(TypeNode.Fqn owner)
    {
        var scope = owner.DeclarationAssembly;
        return scope != null && _compileRefs.TryGet(new AssemblyName { Name = scope }, out var reference)
            ? reference.Identity.Name : scope;
    }

    bool CompatibleDeclarationScopes(TypeNode.Fqn left, TypeNode.Fqn right)
    {
        var leftScope = CarrierFactScope(left);
        var rightScope = CarrierFactScope(right);
        // A spelling/shape comparison cannot join independently declared
        // types. CLR forwarding can only join them through the same TypeDef.
        return leftScope == null || rightScope == null
            || string.Equals(leftScope, rightScope, System.StringComparison.OrdinalIgnoreCase)
            || (ResolveRefTypeIn(left.Name, leftScope) is { } definition
                && definition == ResolveRefTypeIn(right.Name, rightScope));
    }

    bool TryCarrier(ScopedOwnerFacts<string> index, TypeNode.Fqn owner, out TypeNode.Fqn carrier)
    {
        carrier = null;
        if (!index.TryGetValue(CarrierKey(owner.Name), CarrierFactScope(owner), out var producer, out var name))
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
        TryCarrier(_genericStaticCarrierBySemanticOwner, owner, out carrier);

    internal bool TryDeclaredGenericStaticCarrier(TypeNode.Fqn owner, out TypeNode.Fqn carrier) =>
        TryCarrier(_genericStaticCarriers, owner, out carrier);

    internal bool TryCompanionPhysicalOwner(TypeNode.Fqn owner, out TypeNode.Fqn carrier) =>
        TryCarrier(_companionPhysicalOwnerBySemanticType, owner, out carrier);

    internal bool TryCompanionSemanticType(TypeNode.Fqn physical, out TypeNode.Fqn owner) =>
        TryCarrier(_companionSemanticTypeByPhysicalOwner, physical, out owner);

    internal bool TryCompanionCarrierByPhysicalOwner(TypeNode.Fqn owner, out TypeNode.Fqn carrier) =>
        TryCarrier(_companionCarrierByPhysicalOwner, owner, out carrier);

    internal bool TryCompanionSemanticOwner(TypeNode.Fqn carrier, out TypeNode.Fqn owner) =>
        TryCarrier(_semanticOwnerByCompanionCarrier, carrier, out owner);

    internal bool TryCompanionIsStatic(TypeNode.Fqn owner, out bool isStatic) =>
        _companionStaticByPhysicalOwner.TryGetValue(
            CarrierKey(owner.Name), CarrierFactScope(owner), out _, out isStatic);

    internal bool TryCompanionMetadataCarrier(TypeNode.Fqn owner, out TypeNode.Fqn carrier)
    {
        carrier = null;
        // An unqualified local TypeDef is already selected. Only an explicitly
        // scoped use can select a referenced carrier with the same spelling.
        if (owner.DeclarationAssembly == null && IsLocalEmittedType(owner.Name)) return false;
        return TryCompanionSemanticType(owner, out var semantic) && TryCompanionPhysicalOwner(semantic, out carrier);
    }
}
