using System.Reflection;
using DotKt.Bir;

// Capability facts belong to one compilation, not to its process or a BIR artifact.
sealed class TargetRuntimeCapabilities(ReferenceMetadataIndex references, BirTargetRuntime targetRuntime)
{
    const string RuntimeScope = "System.Runtime";
    internal const string AttributeName = "System.Runtime.CompilerServices.UnsafeAccessorAttribute";
    internal const string KindName = "System.Runtime.CompilerServices.UnsafeAccessorKind";
    internal const string NameProperty = "Name";

    internal enum AccessorKind { Constructor = 0, Method = 1, StaticMethod = 2, Field = 3, StaticField = 4 }
    internal sealed record AccessorEncoding(TypeNode.Fqn Attribute, MemberRefNode Constructor, TypeNode NameType);
    sealed record AccessorSurface(AccessorEncoding Encoding, HashSet<AccessorKind> Kinds);

    bool accessorsRead;
    AccessorSurface accessors;

    internal AccessorEncoding UnsafeAccessor(AccessorKind kind, bool named)
    {
        if (!accessorsRead)
        {
            accessors = BindUnsafeAccessor();
            accessorsRead = true;
        }
        return accessors != null && accessors.Kinds.Contains(kind) && (!named || accessors.Encoding.NameType != null)
            ? accessors.Encoding : null;
    }

    // Generic UnsafeAccessor has no metadata marker. ByRefLikeGenerics is an independent feature.
    // Unknown floors cannot assert the capability, and a newer floor cannot make up a missing operand.
    internal bool SupportsGenericUnsafeAccessor(AccessorKind kind, bool named) =>
        targetRuntime is { RuntimeFloor.Major: >= 9 }
        && string.Equals(targetRuntime.FrameworkIdentifier, ".NETCoreApp", StringComparison.OrdinalIgnoreCase)
        && UnsafeAccessor(kind, named) != null;

    AccessorSurface BindUnsafeAccessor()
    {
        var attribute = references.ResolveRefTypeIn(AttributeName, RuntimeScope);
        var kind = references.ResolveRefTypeIn(KindName, RuntimeScope);
        if (attribute is not { IsPublic: true, IsClass: true, IsAbstract: false, IsGenericType: false }
            || references.CoreType("System.Attribute") is not { } attributeBase || !attribute.IsSubclassOf(attributeBase)
            || kind is not { IsPublic: true, IsEnum: true }
            || kind.GetEnumUnderlyingType() != references.CoreType("System.Int32"))
            return null;

        const BindingFlags instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly;
        var candidates = attribute.GetConstructors(instance).Where(ctor =>
            HasInstanceSignature(ctor, kind)
            && SignatureValueTypes.IsVoid(references.LinkMethodSignature(ctor, required: true).Return)).Take(2).ToArray();
        if (candidates is not [var constructor]) return null;

        const BindingFlags enumFields = BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly;
        var kinds = Enum.GetValues<AccessorKind>().Where(operation => kind.GetField(operation.ToString(), enumFields)
            is { IsLiteral: true } field && field.FieldType == kind
            && Equals(field.GetRawConstantValue(), (int)operation)).ToHashSet();

        var text = references.CoreType("System.String");
        var @void = references.CoreType("System.Void");
        var name = attribute.GetProperties(instance).Where(property =>
            text != null && @void != null && property.Name == NameProperty && property.PropertyType == text
            && property.GetIndexParameters().Length == 0
            && property.GetRequiredCustomModifiers().Length == 0 && property.GetOptionalCustomModifiers().Length == 0
            && property.SetMethod is { IsPublic: true, ReturnType: var result } setter && result == @void
            && setter.ReturnParameter.GetRequiredCustomModifiers().Length == 0
            && setter.ReturnParameter.GetOptionalCustomModifiers().Length == 0
            && HasInstanceSignature(setter, text)).Take(2).ToArray();
        var owner = references.ScopedTypeNode(attribute);
        return new(new(owner, ClrMemberReferences.MetadataDeclaration(references, constructor, owner),
            name.Length == 1 ? references.ScopedTypeNode(name[0].PropertyType) : null), kinds);
    }

    static bool HasInstanceSignature(MethodBase method, Type parameterType) =>
        !method.IsGenericMethod && method.CallingConvention == (CallingConventions.Standard | CallingConventions.HasThis)
        && method.GetParameters() is [var parameter] && parameter.ParameterType == parameterType
        && parameter.GetRequiredCustomModifiers().Length == 0 && parameter.GetOptionalCustomModifiers().Length == 0;
}
