// #370: the constructor an APPLIED EXTERNAL attribute invokes.
//
// An applied attribute is a call — `[Obsolete("x")]` runs `Obsolete(string)` — and when the attribute type
// lives in another assembly that call is an external member reference like any other. It was the last one
// stated with no identity at all: the document carried the attribute TYPE and the declared argument types,
// and left picking the constructor to whoever encoded the blob.
//
// A source attribute already carries a constructor selection. Bind that declaration in its selected TypeDef
// before writing the MemberRef. An argument-type vector is not a substitute for a selected constructor;
// it describes the initial binding only for a compiler-authored attribute without a constructor key.
//
// Local attributes are bound separately to the selected constructor ordinal
// on their emitted TypeDef, not to an external MemberRef.

using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    /// <summary>
    /// Resolve every applied EXTERNAL attribute's constructor and stamp it. Runs over the whole document
    /// because an attribute rides on any declaration — a type, a member, a parameter, a return.
    /// </summary>
    public static void ResolveAttributeCtors(IReadOnlySet<string> bindingLocalTypes, BirFileDeclaration root, ReferenceMetadataIndex refs, string file)
    {
        refs = refs ?? throw new ArgumentNullException(nameof(refs));
        TypedAttributeBinding.Visit(root, attribute => {
            ResolveAppliedAttribute(bindingLocalTypes, refs, attribute);
            // This lane follows the owning frontier. The earlier DOM crossing
            // check can no longer inspect a constructor first selected here.
            if (attribute.MemberRef.HasValue)
                ForeignNullableGenericCrossing.CheckParameters(attribute.MemberRef.Value.ParameterTypes.OrEmpty(),
                    file, "<unknown>", ".ctor");
        });
    }

    static void ResolveAppliedAttribute(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, BirAttribute attr)
    {
        if (attr.Attr.OrDefault() is not TypeNode.Fqn attrFqn) return;
        // Keep the frontend origin until this binding decision. Once the
        // constructor is materialized, CIR needs only its physical operand.
        var imported = attr.AttrClr.OrDefault();
        if (imported)
        {
            attr.AttrClr = default;
            attr.AttrExternal = true;
        }
        if (attr.MemberRef.IsPresent) return;
        // Only the existing marker meta-annotations are published from the
        // frontend stdlib surface. Their selected owner, not this retention
        // policy, determines the constructor's declaring assembly.
        var stdlibMeta = !attr.AttrExternal.OrDefault()
            && attrFqn.KotlinAssembly != null
            && attrFqn.Name is "kotlin.annotation.Target" or "kotlin.RequiresOptIn";
        if (!attr.AttrExternal.OrDefault() && !stdlibMeta) return;
        var id = attr.ConstructorDeclarationId.OrDefault();
        var nativeKey = attr.ConstructorNativeKey.OrDefault();
        var sourceSelection = imported || stdlibMeta || id != null || nativeKey != null;
        var constructor = sourceSelection
            ? SelectedAppliedAttributeConstructor(bindingReferences, attrFqn, id, nativeKey)
            : BindSynthesizedAttributeConstructor(bindingReferences, attrFqn, attr.AttrAssembly.OrDefault(), attr.ArgTypes.OrEmpty());
        var selected = ClrMemberReferences.MemberRefOf(bindingReferences, bindingLocalTypes, constructor,
            MemberRefNode.Kinds.Ctor, constructor.DeclaringType, attrFqn.Args);
        attr.AttrExternal = true;
        attr.MemberRef = BirMemberReference.FromPhysical(selected);
        attr.ConstructorDeclarationId = default;
        attr.ConstructorNativeKey = default;
        BindAnnotationTypeOperands(attr, constructor, bindingReferences);
        var emitted = bindingReferences.PhysicalTwinOf(constructor) ?? constructor;
        bindingReferences.RecordBoundAttributeConstructor(attr, emitted);
    }

    private static void BindAnnotationTypeOperands(BirAttribute attribute, ConstructorInfo constructor,
        ReferenceMetadataIndex references)
    {
        // The Kotlin annotation application view may expose KClass instead of Type. The selected MethodDef
        // and selected named CLR member are authoritative for the CustomAttribute slot types.
        var parameters = constructor.GetParameters();
        var types = attribute.ArgTypes.OrEmpty();
        for (var i = 0; i < types.Length && i < parameters.Length; i++)
            if (AnnotationTypeOperand(parameters[i].ParameterType) is { } type)
                types[i] = type;
        foreach (var named in attribute.NamedArgs.OrEmpty())
        {
            var kind = named.Kind.OrDefault();
            var name = named.Name.OrDefault();
            if (kind is not ("field" or "property") || string.IsNullOrEmpty(name)
                || AnnotationNamedMemberType(constructor.DeclaringType, name, kind == "field") is not { } declared)
                throw new InvalidOperationException(
                    $"bir2cir: named attribute argument '{constructor.DeclaringType}.{name}' has no selected {kind} on its declaring type");
            var classToken = AnnotationTypeOperand(declared);
            if (!MatchesNamedAttributeSlot(named.Type.OrDefault(), declared, references, classToken != null))
                throw new InvalidOperationException(
                    $"bir2cir: named attribute argument '{constructor.DeclaringType}.{name}' does not match its selected slot type");
            named.Type = classToken ?? ReferenceMetadataReader.SelectedDeclarationTypeNode(declared, references);
        }

        static TypeNode AnnotationTypeOperand(Type type)
        {
            bool array = type.IsSZArray;
            var element = array ? type.GetElementType() : type;
            if (element.FullName != "System.Type" || !NativeAnnotationValues.IsPrimitiveAssembly(element.Assembly.GetName().Name))
                return null;
            var operand = new TypeNode.Fqn(element.FullName);
            return array ? new TypeNode.Array(operand) : operand;
        }
    }

    static bool MatchesNamedAttributeSlot(TypeNode supplied, Type declared, ReferenceMetadataIndex references, bool classToken)
    {
        // CLR named arguments carry kind, name, and type. Even with kind/name
        // fixed, a different type can bind a hidden member in a base TypeDef.
        if (supplied is TypeNode.Oblivious oblivious)
            return MatchesNamedAttributeSlot(oblivious.Of, declared, references, classToken);
        if (supplied is TypeNode.Nullable nullable && !declared.IsValueType)
            return MatchesNamedAttributeSlot(nullable.Of, declared, references, classToken);
        if (declared.IsArray)
            return declared.IsSZArray && supplied is TypeNode.Array { Rank: 1, SzArray: true } array
                && MatchesNamedAttributeSlot(array.Elem, declared.GetElementType(), references, classToken);
        if (classToken)
            return supplied is TypeNode.Fqn { Name: "System.Type", Args: null or { Length: 0 } } token
                && (token.DeclarationAssembly == null || references.ResolvesToCoreType(token.Name, token.DeclarationAssembly));
        if (BirTypeLowering.CanonicalPhysicalSlotType(supplied) is not TypeNode.Fqn { Args: null or { Length: 0 } } actual
            || BirTypeLowering.CanonicalPhysicalSlotType(ReferenceMetadataReader.SelectedDeclarationTypeNode(declared, references))
                is not TypeNode.Fqn { Args: null or { Length: 0 } } expected)
            return false;
        return expected.DeclarationAssembly != null
            ? actual.DeclarationAssembly != null && references.SameNominalTypeDefinition(expected, actual)
            : actual.Name == expected.Name
                && (actual.DeclarationAssembly == null || references.ResolvesToCoreType(actual.Name, actual.DeclarationAssembly));
    }

    internal static Type AnnotationNamedMemberType(Type owner, string name, bool field)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        // The reference KLIB only projects writable members declared by the
        // attribute TypeDef. The name and kind address a slot of that type,
        // not a request to discover other named arguments in its hierarchy.
        var candidates = field
            ? owner.GetFields(flags).Where(member => member.Name == name && !member.IsInitOnly && !member.IsLiteral)
                .Select(member => member.FieldType)
            : owner.GetProperties(flags).Where(member => member.Name == name &&
                member.SetMethod is { IsPublic: true, IsStatic: false } && member.GetIndexParameters().Length == 0)
                .Select(member => member.PropertyType);
        return candidates.Take(2).ToArray() is [var declared] ? declared : null;
    }

    // Compiler-authored framework attributes declare their complete fixed signature against the
    // target System.Runtime contract. An imported user attribute does not make that guarantee.
    internal static AttributeApplication BindFrameworkAttribute(AttributeApplication attribute, ReferenceMetadataIndex refs)
    {
        var reference = BindFrameworkConstructor((TypeNode.Fqn)attribute.Attr, attribute.ArgTypes, attribute.AttrAssembly, refs);
        return attribute with {
            Attr = (TypeNode.Fqn)attribute.Attr with { Assembly = attribute.AttrAssembly },
            ArgTypes = reference.ParameterTypes, MemberRef = reference };
    }

    internal static MemberRefNode BindFrameworkConstructor(TypeNode.Fqn declaration, TypeNode[] arguments,
        string contract, ReferenceMetadataIndex refs)
    {
        ArgumentNullException.ThrowIfNull(refs);
        var owner = refs.ResolveRefTypeIn(declaration.Name, contract) ?? throw new InvalidOperationException(
            $"bir2cir: compiler-authored attribute '{declaration.Name}' has no declaration in '{contract}'");
        var signature = arguments.Select(t => refs.ResolveRefTypeIn(((TypeNode.Fqn)t).Name, contract)).ToArray();
        var ctor = owner.GetConstructors().Single(c => c.GetParameters().Select(p => p.ParameterType).SequenceEqual(signature));
        TypeNode InContract(TypeNode node) => node is TypeNode.Mod modifier
            ? modifier with { Of = InContract(modifier.Of) }
            : ((TypeNode.Fqn)node) with { Assembly = contract };
        // This is the framework's MethodDef, not a Kotlin declaration with a shipped twin.
        var reference = ClrMemberReferences.MetadataDeclaration(refs, ctor, declaration);
        return reference with { Assembly = contract, ParameterTypes = reference.ParameterTypes.Select(InContract).ToArray() };
    }

    static ConstructorInfo SelectedAppliedAttributeConstructor(ReferenceMetadataIndex refs, TypeNode.Fqn owner,
        string declarationId, string nativeKey)
    {
        if ((declarationId == null) == (nativeKey == null))
            throw new InvalidOperationException($"Selected attribute '{owner.Name}' must have exactly one constructor identity");
        if (owner.DeclarationAssembly == null)
            throw new InvalidOperationException($"Selected attribute '{owner.Name}' has no declaring assembly");
        var open = refs.ResolveSelectedType(owner);
        return declarationId != null
            ? refs.SelectConstructorDeclaration(open.GetConstructors(BindingFlags.Public | BindingFlags.Instance), declarationId)
            : refs.SelectedNativeConstructor(open, nativeKey);
    }

    static ConstructorInfo BindSynthesizedAttributeConstructor(ReferenceMetadataIndex refs, TypeNode.Fqn owner,
        string assembly, IReadOnlyList<TypeNode> arguments)
    {
        var provider = owner.DeclarationAssembly ?? assembly ?? throw new InvalidOperationException(
            $"bir2cir: synthesized attribute '{owner.Name}' has no declaring assembly");
        var open = (owner.DeclarationAssembly != null ? refs.ResolveSelectedType(owner)
                : refs.ResolveRefTypeIn(owner.Name, provider))
            ?? throw new InvalidOperationException(
                $"bir2cir: synthesized attribute '{owner.Name}' has no declaration in '{provider}'");
        // An attribute's declared argument vector admits BOTH spellings CIR allows for a primitive — the
        // metadata-reader shorthand (`int`) and the BCL FQN (`System.Int32`) — because it is written by
        // whichever pass authored the attribute. Canonicalize before matching, or the same constructor is
        // found or missed depending on who wrote the application down.
        var argNodes = arguments.Select(type => type is { } ? BirTypeLowering.CanonicalPhysicalSlotType(type) : null).ToList();
        if (argNodes.Any(t => t == null))
            throw new InvalidOperationException($"bir2cir: synthesized attribute '{owner.Name}' has an untyped constructor argument");
        var ctors = open.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Where(c => c.GetParameters().Length == argNodes.Count).ToList();
        // Initial binding is confined to the compiler's declared provider. An attribute without a unique
        // constructor is malformed, not an optional metadata row.
        return ClrDeclarationMatching.TryPickUniqueCtor(refs, ctors, argNodes, owner.Args)
            ?? throw new InvalidOperationException(
                $"bir2cir: synthesized attribute '{owner.Name}' ({DescArgs(argNodes)}) does not select exactly one constructor");
    }
}
