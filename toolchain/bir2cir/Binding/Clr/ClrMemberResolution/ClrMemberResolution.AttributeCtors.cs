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
        if (attr.MemberRef.IsPresent) return;
        if (attr.Attr.OrDefault() is not TypeNode.Fqn attrFqn) return;
        // Only the existing marker meta-annotations are published from the
        // frontend stdlib surface. Their selected owner, not this retention
        // policy, determines the constructor's declaring assembly.
        var stdlibMeta = !attr.AttrExternal.OrDefault()
            && attrFqn.KotlinAssembly != null
            && attrFqn.Name is "kotlin.annotation.Target" or "kotlin.RequiresOptIn";
        if (!attr.AttrExternal.OrDefault() && !stdlibMeta) return;
        var assembly = attr.AttrAssembly.OrDefault();
        var arguments = attr.ArgTypes.OrEmpty();
        if (ResolveAppliedAttributeCtor(bindingLocalTypes, bindingReferences, attrFqn, assembly, arguments,
            attr.ConstructorDeclarationId.OrDefault(), attr.ConstructorNativeKey.OrDefault(), out var constructor) is { } selected)
        {
            attr.AttrExternal = true;
            attr.MemberRef = BirMemberReference.FromPhysical(selected);
            attr.ConstructorDeclarationId = default;
            attr.ConstructorNativeKey = default;
            BindAnnotationTypeOperands(attr, constructor);
            var emitted = bindingReferences.PhysicalTwinOf(constructor) ?? constructor;
            bindingReferences.RecordBoundAttributeConstructor(attr, emitted);
        }
        else if (stdlibMeta)
            throw new InvalidOperationException($"{attrFqn.Name} constructor not found in '{attrFqn.DeclarationAssembly}'");
    }

    private static void BindAnnotationTypeOperands(BirAttribute attribute, ConstructorInfo constructor)
    {
        // The Kotlin annotation application view may expose KClass instead of Type. The selected MethodDef
        // and selected named CLR member are authoritative for the CustomAttribute slot types.
        var parameters = constructor.GetParameters();
        var types = attribute.ArgTypes.OrEmpty();
        for (var i = 0; i < types.Length && i < parameters.Length; i++)
            if (AnnotationTypeOperand(parameters[i].ParameterType) is { } type)
                types[i] = type;
        foreach (var named in attribute.NamedArgs.OrEmpty())
            if (named.Kind.OrDefault() is "field" or "property" && named.Name.OrDefault() is { } name &&
                AnnotationNamedMemberType(constructor.DeclaringType, name, named.Kind.Value == "field") is { } declared &&
                AnnotationTypeOperand(declared) is { } type)
                named.Type = type;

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

    internal static Type AnnotationNamedMemberType(Type owner, string name, bool field)
    {
        const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        for (var current = owner; current != null; current = current.BaseType)
        {
            var candidates = field
                ? current.GetFields(flags).Where(member => member.Name == name && !member.IsInitOnly && !member.IsLiteral)
                    .Select(member => member.FieldType)
                : current.GetProperties(flags).Where(member => member.Name == name &&
                    member.SetMethod is { IsPublic: true, IsStatic: false } && member.GetIndexParameters().Length == 0)
                    .Select(member => member.PropertyType);
            // The projected application names the most-derived exposed member. An overridden or hidden
            // declaration in a base type is not a second candidate for that selected slot.
            var slots = candidates.Take(2).ToArray();
            if (slots.Length != 0) return slots is [var result] ? result : null;
        }
        return null;
    }

    // Compiler-authored framework attributes declare their complete fixed signature against the
    // target System.Runtime contract. An imported user attribute does not make that guarantee.
    internal static AttributeApplication BindFrameworkAttribute(AttributeApplication attribute, ReferenceMetadataIndex refs)
    {
        var reference = BindFrameworkConstructor((TypeNode.Fqn)attribute.Attr, attribute.ArgTypes, attribute.AttrAssembly, refs);
        return reference == null ? attribute : attribute with { ArgTypes = reference.ParameterTypes, MemberRef = reference };
    }

    internal static MemberRefNode BindFrameworkConstructor(TypeNode.Fqn declaration, TypeNode[] arguments,
        string contract, ReferenceMetadataIndex refs)
    {
        var owner = refs?.ResolveRefTypeIn(declaration.Name, contract);
        if (owner == null) return null;
        var signature = arguments.Select(t => refs.ResolveRefTypeIn(((TypeNode.Fqn)t).Name, contract)).ToArray();
        var ctor = owner.GetConstructors().Single(c => c.GetParameters().Select(p => p.ParameterType).SequenceEqual(signature));
        TypeNode InContract(TypeNode node) => node is TypeNode.Mod modifier
            ? modifier with { Of = InContract(modifier.Of) }
            : ((TypeNode.Fqn)node) with { Assembly = contract };
        // This is the framework's MethodDef, not a Kotlin declaration with a shipped twin.
        var reference = ClrMemberReferences.MetadataDeclaration(refs, ctor, declaration);
        return reference with { Assembly = contract, ParameterTypes = reference.ParameterTypes.Select(InContract).ToArray() };
    }

    static MemberRefNode ResolveAppliedAttributeCtor(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences,
        TypeNode.Fqn attrFqn, string assembly, IReadOnlyList<TypeNode> arguments,
        string declarationId, string nativeKey, out ConstructorInfo constructor)
    {
        if (declarationId != null && nativeKey != null)
            throw new InvalidOperationException($"Attribute '{attrFqn.Name}' has two constructor identities");
        // The exact declaring scope when one is stated: a compiler-synthesized attribute can share its FQN with
        // a private lookalike, which is why that key exists at all.
        constructor = null;
        var open = attrFqn.DeclarationAssembly != null ? bindingReferences.ResolveSelectedType(attrFqn) : assembly != null
            ? bindingReferences.ResolveRefTypeIn(attrFqn.Name, assembly)
            : ResolveOwnerType(attrFqn, refs: bindingReferences);
        if (open == null)
        {
            if (declarationId != null || nativeKey != null)
                throw new InvalidOperationException($"Selected attribute constructor owner '{attrFqn.Name}' is absent");
            return null;
        }
        if (declarationId != null || nativeKey != null)
        {
            constructor = declarationId != null
                ? bindingReferences.SelectConstructorDeclaration(open.GetConstructors(BindingFlags.Public | BindingFlags.Instance), declarationId)
                : bindingReferences.SelectedNativeConstructor(open, nativeKey);
            return ClrMemberReferences.MemberRefOf(bindingReferences, bindingLocalTypes, constructor,
                MemberRefNode.Kinds.Ctor, open, attrFqn.Args);
        }
        // An attribute's declared argument vector admits BOTH spellings CIR allows for a primitive — the
        // metadata-reader shorthand (`int`) and the BCL FQN (`System.Int32`) — because it is written by
        // whichever pass authored the attribute. Canonicalize before matching, or the same constructor is
        // found or missed depending on who wrote the application down.
        var argNodes = arguments.Select(type => type is { } ? BirTypeLowering.CanonicalPhysicalSlotType(type) : null).ToList();
        if (argNodes.Any(t => t == null)) return null;
        var ctors = open.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Where(c => c.GetParameters().Length == argNodes.Count).ToList();
        // A synthesized attribute with no selected constructor can still be omitted if its initial binding
        // cannot be established. An inconsistent source selection does not reach this path.
        constructor = ClrDeclarationMatching.TryPickUniqueCtor(bindingReferences, ctors, argNodes, attrFqn.Args);
        return constructor == null ? null : ClrMemberReferences.MemberRefOf(bindingReferences, bindingLocalTypes, constructor,
            MemberRefNode.Kinds.Ctor, open, attrFqn.Args);
    }
}
