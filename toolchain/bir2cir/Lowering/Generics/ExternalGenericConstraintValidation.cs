using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Validate the CLR-only half of referenced generic type and method declarations.
//
// dll2klib can expose an ordinary nominal row (`T : IFoo`) as a KLIB upper bound and Kotlin's frontend then owns
// subtype checking. ECMA-335 also has constraints Kotlin metadata cannot state as nominal bounds: class/struct/new()
// flags, plus the implicit System.ValueType/System.Enum rows emitted with value/enum constraints. Publishing those
// roots as Kotlin bounds makes every legal Kotlin value uninhabitable; dropping the flags lets invalid TypeSpecs reach
// the loader. ReferenceMetadataIndex already owns their exact CLR declarations, so bir2cir checks constructed types
// before physical lowering and checks method arguments after exact member resolution has selected the MethodDef.
static partial class ExternalGenericConstraintValidation
{
    sealed record ParameterFacts(bool Reference, bool NonNullableValue, bool Enum, bool PublicDefaultConstructor);
    sealed record ConstraintFacts(IReadOnlyList<string> Specials, IReadOnlyList<TypeNode> Bounds);
    internal sealed record LocalTypeFacts(string Kind, bool Abstract, bool PublicDefaultConstructor);

    // These vectors describe another declaration in that declaration's own generic frame. They are selection/linkage
    // facts, not use-site TypeSpecs, so resolving their !N/!!N against the caller's lexical frame is always wrong.
    // Keep this boundary aligned with TypeOwnershipLowering's lexical-frame rewrites.
    static readonly HashSet<string> ForeignDeclarationTypeKeys = new(StringComparer.Ordinal)
    {
        "sig", "resolvedMemberParams", "shapeTypes", "delegationSig",
        "memberOwnerTypeParams", "memberMethodTypeParams", "memberReturnType", "memberSignature", "memberType",
        ClrMemberResolution.ResolvedMethodTypeParamsKey,
    };

    static bool UseSiteTypeField(string field, bool construction) =>
        !ForeignDeclarationTypeKeys.Contains(field) && (field != "argTypes" || construction);

    public sealed partial class Prepared
    {
        readonly ReferenceMetadataIndex _refs;
        readonly ValueTypeOracle _isValueFqn;
        readonly IReadOnlySet<string> _localEnums;
        readonly IReadOnlyDictionary<string, LocalTypeFacts> _localTypes;
        // Cache by the selected open declaration, not by its spelling or one
        // of its constructions. A local head cannot consult a reference namesake.
        readonly Dictionary<TypeNode.Fqn, ConstraintFacts[]> _declarationCache = new();

        internal Prepared(ReferenceMetadataIndex refs, ValueTypeOracle isValueFqn,
            IReadOnlySet<string> localEnums, IReadOnlyDictionary<string, LocalTypeFacts> localTypes)
        {
            _refs = refs;
            _isValueFqn = isValueFqn;
            _localEnums = localEnums;
            _localTypes = localTypes;
        }

    }

    static void ValidateType(TypeNode type, ParameterFacts[] typeParameters, ParameterFacts[] methodParameters,
        ReferenceMetadataIndex refs, ValueTypeOracle isValueFqn, IReadOnlySet<string> localEnums,
        IReadOnlyDictionary<string, LocalTypeFacts> localTypes, IDictionary<TypeNode.Fqn, ConstraintFacts[]> declarationCache)
    {
        switch (type)
        {
            case TypeNode.Fqn { Args: { } args } application:
                foreach (var argument in args)
                    ValidateType(argument, typeParameters, methodParameters, refs, isValueFqn, localEnums, localTypes,
                        declarationCache);
                if (application.DeclarationAssembly == null) return;
                var owner = application with { Args = null };
                if (!declarationCache.TryGetValue(owner, out var declarations))
                {
                    declarations = ReadConstraintDeclarations(refs.SourceOwnerParameters(application).Rows);
                    declarationCache[owner] = declarations;
                }
                if (declarations is null ||
                    declarations.Length != args.Length)
                    return;
                for (var i = 0; i < args.Length; i++)
                {
                    if (declarations[i] is not { } declaration) continue;
                    ValidateArgument(application.Name, i, args[i], declaration, typeParameters, methodParameters,
                        refs, isValueFqn, localEnums, localTypes);
                }
                return;
            case TypeNode.Fqn:
            case TypeNode.Tv:
            case TypeNode.Star:
                return;
            case TypeNode.Nullable nullable:
                ValidateType(nullable.Of, typeParameters, methodParameters, refs, isValueFqn, localEnums, localTypes,
                    declarationCache);
                return;
            case TypeNode.Oblivious oblivious:
                ValidateType(oblivious.Of, typeParameters, methodParameters, refs, isValueFqn, localEnums, localTypes,
                    declarationCache);
                return;
            case TypeNode.Array array:
                ValidateType(array.Elem, typeParameters, methodParameters, refs, isValueFqn, localEnums, localTypes,
                    declarationCache);
                return;
            case TypeNode.ByRef byRef:
                ValidateType(byRef.Of, typeParameters, methodParameters, refs, isValueFqn, localEnums, localTypes,
                    declarationCache);
                return;
            case TypeNode.Ptr pointer:
                ValidateType(pointer.Of, typeParameters, methodParameters, refs, isValueFqn, localEnums, localTypes,
                    declarationCache);
                return;
            case TypeNode.Mod modifier:
                ValidateType(modifier.M, typeParameters, methodParameters, refs, isValueFqn, localEnums, localTypes,
                    declarationCache);
                ValidateType(modifier.Of, typeParameters, methodParameters, refs, isValueFqn, localEnums, localTypes,
                    declarationCache);
                return;
            case TypeNode.Fn function:
                ValidateType(function.Ret, typeParameters, methodParameters, refs, isValueFqn, localEnums, localTypes,
                    declarationCache);
                foreach (var parameter in function.DelegateParams)
                    ValidateType(parameter, typeParameters, methodParameters, refs, isValueFqn, localEnums, localTypes,
                        declarationCache);
                return;
        }
    }

    static void ValidateArgument(string owner, int index, TypeNode argument, ConstraintFacts declaration,
        ParameterFacts[] typeParameters, ParameterFacts[] methodParameters, ReferenceMetadataIndex refs,
        ValueTypeOracle isValueFqn, IReadOnlySet<string> localEnums,
        IReadOnlyDictionary<string, LocalTypeFacts> localTypes)
    {
        var specials = declaration.Specials;
        var requiresValue = specials.Contains("struct");
        var requiresReference = specials.Contains("class");
        var requiresConstructor = specials.Contains("new");
        var requiresEnum = false;
        foreach (var constraint in declaration.Bounds)
            if (constraint is TypeNode.Fqn bound)
            {
                requiresValue |= CoreBound(bound, "System.ValueType", refs);
                requiresEnum |= CoreBound(bound, "System.Enum", refs);
            }
        if (!requiresValue && !requiresReference && !requiresConstructor && !requiresEnum) return;
        var actual = Facts(argument, typeParameters, methodParameters, refs, isValueFqn, localEnums, localTypes);
        if (requiresValue && !actual.NonNullableValue)
            Fail(owner, index, argument, "a non-nullable CLR value type");
        if (requiresEnum && !actual.Enum)
            Fail(owner, index, argument, "a CLR enum type");
        if (requiresReference && !actual.Reference)
            Fail(owner, index, argument, "a CLR reference type");
        if (requiresConstructor && !actual.PublicDefaultConstructor)
            Fail(owner, index, argument, "a public parameterless constructor");
    }

    static ParameterFacts Facts(TypeNode type, ParameterFacts[] typeParameters, ParameterFacts[] methodParameters,
        ReferenceMetadataIndex refs, ValueTypeOracle isValueFqn, IReadOnlySet<string> localEnums,
        IReadOnlyDictionary<string, LocalTypeFacts> localTypes)
    {
        switch (type)
        {
            case TypeNode.Tv { Scope: "type" } tv when tv.I >= 0 && tv.I < typeParameters.Length:
                return typeParameters[tv.I];
            case TypeNode.Tv { Scope: "method" } tv when tv.I >= 0 && tv.I < methodParameters.Length:
                return methodParameters[tv.I];
            case TypeNode.Nullable nullable:
            {
                var inner = Facts(nullable.Of, typeParameters, methodParameters, refs, isValueFqn, localEnums,
                    localTypes);
                return inner.NonNullableValue
                    ? new ParameterFacts(false, false, false, false)
                    : inner with { NonNullableValue = false, Enum = false };
            }
            case TypeNode.Oblivious oblivious:
                return Facts(oblivious.Of, typeParameters, methodParameters, refs, isValueFqn, localEnums, localTypes);
            case TypeNode.Array:
            case TypeNode.Fn:
                return new ParameterFacts(true, false, false, false);
            case TypeNode.Fqn fqn:
            {
                if (fqn.DeclarationAssembly != null) return SelectedArgumentFacts(fqn, refs, isValueFqn);
                var name = fqn.Name;
                // An unscoped local declaration already owns its physical kind;
                // the value oracle can otherwise see a referenced namesake.
                if (localTypes.TryGetValue(name, out var local))
                {
                    var value = local.Kind is "struct" or "enum";
                    return new(!value, value, local.Kind == "enum",
                        local.Kind != "interface" && !local.Abstract && local.PublicDefaultConstructor);
                }
                // Scalar vocabulary is intrinsic, not a lookup for a source declaration.
                var intrinsic = ReferenceMetadataIndex.FoundationalReferenceAlias(name);
                if (intrinsic != null) return new(true, false, false, intrinsic == "System.Object");
                if (isValueFqn(fqn))
                    return new(false, true, localEnums.Contains(name), true);
                return new(true, false, false, name == "System.Object");
            }
            default:
                return new ParameterFacts(false, false, false, false);
        }
    }

    static ParameterFacts SelectedArgumentFacts(TypeNode.Fqn source, ReferenceMetadataIndex refs, ValueTypeOracle isValueFqn)
    {
        // Only an explicit alias can change the declaration that owns CLR
        // proofs. In particular, a local type or constructor with the same
        // name is never evidence about a selected external argument.
        var definition = refs.ResolveSelectedType(source);
        if (refs.TryResolveClrOwner(source, out var target, out _) &&
            refs.ResolveDeclaredAliasTarget(target, source.Args?.Length ?? 0) is { } alias)
            definition = alias;
        var value = isValueFqn(source) || definition.IsValueType;
        return new(!value, value, definition.IsEnum, value ||
            !definition.IsInterface && !definition.IsAbstract && MetadataDeclaredMembers.HasPublicParameterlessConstructor(definition));
    }

    static ConstraintFacts[] ReadConstraintDeclarations(IReadOnlyList<BirTypeParameter> parameters) => parameters?.Select(parameter =>
        parameter == null ? null : new ConstraintFacts(parameter.SpecialConstraints.OrEmpty().Where(value => value != null).ToArray(),
            parameter.Constraints.OrEmpty())).ToArray();

    static ParameterFacts[] ReadParameterFacts(IReadOnlyList<ConstraintFacts> parameters, ReferenceMetadataIndex refs,
        ValueTypeOracle isValueFqn, IReadOnlySet<string> localEnums,
        IReadOnlyDictionary<string, LocalTypeFacts> localTypes)
    {
        if (parameters == null) return Array.Empty<ParameterFacts>();
        var result = new ParameterFacts[parameters.Count];
        for (var i = 0; i < parameters.Count; i++)
        {
            if (parameters[i] is not { } parameter)
            {
                result[i] = new ParameterFacts(false, false, false, false);
                continue;
            }
            var specials = parameter.Specials;
            var reference = specials.Contains("class");
            var value = specials.Contains("struct");
            var isEnum = false;
            foreach (var constraint in parameter.Bounds)
                if (constraint is TypeNode.Fqn bound)
                {
                    value |= CoreBound(bound, "System.ValueType", refs);
                    isEnum |= CoreBound(bound, "System.Enum", refs) || bound is { Name: "kotlin.Enum", Assembly: null };
                    var kind = LocalOrReferencedKind(bound, refs, localTypes);
                    // An unscoped bound is a local class only when present in
                    // the local table; a reference namesake cannot change it.
                    reference |= kind == "class" && (bound.DeclarationAssembly == null || !isValueFqn(bound));
                }
            result[i] = new ParameterFacts(reference, value, isEnum, specials.Contains("new") || value);
        }
        return result;
    }

    static bool IsTypeKind(string kind) => kind is "class" or "interface" or "enum" or "struct" or "value";

    static bool CoreBound(TypeNode.Fqn bound, string name, ReferenceMetadataIndex refs) =>
        bound.Name == name && (bound.DeclarationAssembly == null || refs.ResolvesToCoreType(name, bound.DeclarationAssembly));

    static string LocalOrReferencedKind(TypeNode.Fqn type, ReferenceMetadataIndex refs,
        IReadOnlyDictionary<string, LocalTypeFacts> localTypes)
    {
        if (type.DeclarationAssembly == null)
            return localTypes.GetValueOrDefault(type.Name)?.Kind;
        if (refs.TryResolveClrOwner(type, out _, out var aliasKind)) return aliasKind;
        return ReferenceMetadataReader.TypeKind(refs.ResolveSelectedType(type));
    }

    static void Fail(string owner, int index, TypeNode actual, string requirement) =>
        throw new InvalidOperationException(
            $"bir2cir: CLR generic constraint violation: type argument {index} of '{owner}' is " +
            $"'{Display(actual)}', but the referenced declaration requires {requirement}");

    static string Display(TypeNode type) => type switch
    {
        TypeNode.Fqn { Args: { } args } f => $"{f.Name}<{string.Join(", ", args.Select(Display))}>",
        TypeNode.Fqn f => f.Name,
        TypeNode.Tv tv => tv.Scope == "method" ? $"!!{tv.I}" : $"!{tv.I}",
        TypeNode.Nullable nullable => Display(nullable.Of) + "?",
        TypeNode.Oblivious oblivious => Display(oblivious.Of) + "!",
        TypeNode.Array array => Display(array.Elem) + "[]",
        TypeNode.Fn => "function type",
        _ => type.GetType().Name,
    };

    static string Str(JsonNode node) => (node as JsonValue)?.TryGetValue<string>(out var value) == true ? value : null;
}
