using System.Reflection;
using System.Reflection.Metadata;
using System.Text;
using DotKt.Bir;
using DotKt.Klib.Metadata;
using KType = DotKt.Klib.Metadata.Type;

internal sealed partial class AssemblyScanner
{
    void AddNativeConversionViews(TypeDefinitionHandle owner, TypeDefinition definition, Class result,
        NameTable names, SignatureDecoder signatures, GenericContext ownerContext)
    {
        var candidates = new List<(MethodDefinitionHandle Method, Function View, string Kind, bool Selector)>();
        foreach (var handle in definition.GetMethods())
        {
            var method = _md.GetMethodDefinition(handle);
            var kind = _md.GetString(method.Name);
            if (kind is not ("op_Implicit" or "op_Explicit" or "op_CheckedExplicit") ||
                (method.Attributes & (MethodAttributes.MemberAccessMask | MethodAttributes.Static |
                    MethodAttributes.SpecialName | MethodAttributes.RTSpecialName | MethodAttributes.Virtual)) !=
                (MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.SpecialName) ||
                method.GetGenericParameters().Count != 0) continue;
            var context = new GenericContext(owner, handle, ownerContext.TypeParameterIds);
            var native = method.DecodeSignature(signatures.NativeProjectionProvider, context);
            if (native.ParameterTypes.Length != 1 || !HasOperatorSurface(native)) continue;
            var signature = native.Surface();
            var view = new Function {
                Name = names.String(kind), Flags = Flags.Callable(method.Attributes, 0, 0),
                ReturnType = ProjectReturn(handle, method, signature.ReturnType, names, signatures, context),
                ValueParameter = { Parameters(handle, method, signature.ParameterTypes, names, signatures, context) },
            };
            // The existing static projection lifts the real declaring owner's
            // frame and records its selected physical owner/member once.
            ProjectStaticOwnerParameters(owner, handle, view, names, signatures, context);
            var hasSelector = CanUseConversionSelector(handle, definition);
            if (hasSelector)
            {
                var selector = signatures.NamedType("kotlin.clr.ClrConversionTarget");
                selector.Argument.Add(new KType.Types.Argument {
                    Projection = KType.Types.Argument.Types.Projection.Inv, Type = view.ReturnType.Clone(),
                });
                var selectorName = view.ValueParameter.Any(parameter => names.StringValue(parameter.Name) == "target")
                    ? "conversionTarget" : "target";
                view.ValueParameter.Add(new ValueParameter { Name = names.String(selectorName), Type = selector });
            }
            var binding = ExternalMethodBinding(view, names, owner);
            AddStringAnnotationArgument(binding, names, "methodKey", RawSignatureTypeProvider.MethodKey(_md, handle));
            if (hasSelector) AddBooleanAnnotationArgument(binding, names, "conversionTarget", true);
            candidates.Add((handle, view, kind, hasSelector));
        }

        // A friendly overload never competes with an unrelated native member.
        // A return-only pair that collapses to the same Kotlin target also
        // requires distinct source names, not return-type overload guessing.
        var unrelated = result.Function.Select(function => names.StringValue(function.Name))
            .Concat(definition.GetProperties().Select(handle => _md.GetString(_md.GetPropertyDefinition(handle).Name)))
            .Concat(definition.GetFields().Select(handle => _md.GetString(_md.GetFieldDefinition(handle).Name)))
            .Concat(definition.GetEvents().Select(handle => _md.GetString(_md.GetEventDefinition(handle).Name)))
            .Concat(definition.GetNestedTypes().Select(handle => KotlinDefinitionPath(handle).Chain[^1]))
            .ToHashSet(StringComparer.Ordinal);
        var occupied = unrelated.Concat(definition.GetMethods().Select(handle => _md.GetString(_md.GetMethodDefinition(handle).Name)))
            .ToHashSet(StringComparer.Ordinal);
        var ambiguous = candidates.GroupBy(candidate => FunctionKey(candidate.View, names))
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var closingCollisions = new HashSet<Function>(ReferenceEqualityComparer.Instance);
        foreach (var group in candidates.GroupBy(candidate => candidate.Kind))
        {
            var family = group.ToArray();
            for (int i = 0; i < family.Length; i++)
                for (int j = i + 1; j < family.Length; j++)
                    if ((family[i].View.TypeParameter.Count != 0 || family[j].View.TypeParameter.Count != 0) &&
                        family[i].View.ValueParameter.Count == family[j].View.ValueParameter.Count &&
                        family[i].View.ValueParameter.Zip(family[j].View.ValueParameter)
                            .All(pair => MayShareClosedConversionType(pair.First.Type, pair.Second.Type)))
                    {
                        closingCollisions.Add(family[i].View);
                        closingCollisions.Add(family[j].View);
                    }
        }
        foreach (var candidate in candidates.OrderBy(candidate =>
                     RawSignatureTypeProvider.MethodKey(_md, candidate.Method), StringComparer.Ordinal))
        {
            if (!candidate.Selector || unrelated.Contains(candidate.Kind) || ambiguous.Contains(FunctionKey(candidate.View, names)) ||
                closingCollisions.Contains(candidate.View))
            {
                var physical = NativeSignatureReader.Declaration(_md, candidate.Method);
                var stem = candidate.Kind + "To_" + ConversionTypeName(physical.ReturnType) +
                    "_From_" + ConversionTypeName(physical.ParameterTypes[0]);
                var allocated = stem;
                for (var i = 2; !occupied.Add(allocated); i++) allocated = stem + "_Declaration" + i;
                candidate.View.Name = names.String(allocated);
            }
            result.Function.Add(candidate.View);
        }
    }

    bool CanUseConversionSelector(MethodDefinitionHandle method, TypeDefinition owner)
    {
        var target = NativeSignatureReader.Declaration(_md, method).ReturnType;
        while (target is TypeNode.Mod modifier) target = modifier.Of;
        if (target is TypeNode.Ptr or TypeNode.FnPtr or TypeNode.ByRef) return false;
        if (target is TypeNode.Tv { Scope: "type" } variable)
            return (_md.GetGenericParameter(owner.GetGenericParameters().ElementAt(variable.I)).Attributes &
                GenericParameterAttributes.AllowByRefLike) == 0;
        // Resolve the actual scoped return declaration, not its projected Kotlin
        // name. Stack-only values cannot instantiate the ordinary selector.
        return !_publicTypeCatalog.TryResolveMethodReturnDefinition(_md, method, out var declaration, _definitionPath) ||
            !SignatureDecoderSeeds.Attributes(declaration.Reader).Has(declaration.Handle,
                "System.Runtime.CompilerServices.IsByRefLikeAttribute", requireTrust: false);
    }

    // Collision naming only, never overload selection. Treat an owner's free
    // variables conservatively: Choice<A,B>'s A/B sources can coincide after
    // closing the owner, even though their open declaration signatures differ.
    static bool MayShareClosedConversionType(KType left, KType right)
    {
        if (left.HasTypeParameter || right.HasTypeParameter) return true;
        if (!left.HasClassName || !right.HasClassName) return SameProjectedType(left, right);
        return left.ClassName == right.ClassName &&
            (left.Nullable == right.Nullable || left.FlexibleUpperBound != null || right.FlexibleUpperBound != null) &&
            left.Argument.Count == right.Argument.Count &&
            left.Argument.Zip(right.Argument).All(pair => pair.First.Type == null || pair.Second.Type == null ||
                MayShareClosedConversionType(pair.First.Type, pair.Second.Type));
    }

    // Source API spelling, not an identity codec or hash. Names describe the
    // complete physical source/target shape; unusual identifier characters are
    // quoted as UTF-16 code units. Generic-owner positions remain explicit.
    static string ConversionTypeName(TypeNode type) => type switch {
        TypeNode.Fqn named => "Type_" + ConversionIdentifier(named.Name) +
            (named.Args is not { Length: > 0 } arguments ? "" : "_Of_" +
                string.Join("_And_", arguments.Select(ConversionTypeName)) + "_End"),
        TypeNode.Tv variable => (variable.Scope == "type" ? "OwnerParameter" : "MethodParameter") + variable.I,
        TypeNode.Array array => (array.SzArray ? "Vector" : "Array" + array.Rank) + "_Of_" + ConversionTypeName(array.Elem) + "_End",
        TypeNode.ByRef reference => "ByRef_Of_" + ConversionTypeName(reference.Of) + "_End",
        TypeNode.Ptr pointer => "Pointer_Of_" + ConversionTypeName(pointer.Of) + "_End",
        TypeNode.Mod modifier => (modifier.Req ? "Required" : "Optional") + "_Of_" +
            ConversionTypeName(modifier.M) + "_On_" + ConversionTypeName(modifier.Of) + "_End",
        TypeNode.FnPtr pointer => "FunctionPointer" + pointer.CallingConvention + "_Arity" + pointer.GenericArity +
            "_Required" + pointer.RequiredParams + "_Returning_" + ConversionTypeName(pointer.Ret) +
            "_Parameters_" + string.Join("_And_", pointer.Params.Select(ConversionTypeName)) + "_End",
        _ => throw new InvalidDataException("Conversion target has no native declaration shape"),
    };

    static string ConversionIdentifier(string name)
    {
        var result = new StringBuilder();
        foreach (var c in name)
            if (char.IsAsciiLetterOrDigit(c)) result.Append(c);
            else result.Append(c switch { '.' => "_Ns_", '+' => "_Nested_", '`' => "_Arity_", _ => "_U" + ((int)c).ToString("X4") + "_" });
        return result.ToString();
    }
}
