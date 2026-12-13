using System.Reflection;
using System.Reflection.Metadata;
using DotKt.Bir;
using DotKt.Toolchain;

internal sealed partial class PublicTypeCatalog
{
    // A synthesized call cannot rely on Kotlin to check CLR constraints on
    // the MethodDef it hides. Prove its inferred application in the caller's
    // open metadata frame before publishing it, without picking another row.
    internal bool ProvesMethodApplication(MetadataReader reader, MethodDefinitionHandle method, TypeNode[] arguments,
        ResolvedTypeDefinition caller, MethodDefinitionHandle callerMethod)
    {
        var parameters = reader.GetMethodDefinition(method).GetGenericParameters();
        if (parameters.Count != arguments.Length) return false;
        if (parameters.Count == 0) return true;
        var proof = new GenericApplicationProof(this, caller, callerMethod);
        foreach (var handle in parameters)
        {
            var parameter = reader.GetGenericParameter(handle);
            var argument = arguments[parameter.Index];
            var facts = proof.Facts(argument);
            var flags = parameter.Attributes;
            if (!facts.Known ||
                (flags.HasFlag(GenericParameterAttributes.ReferenceTypeConstraint) && !facts.Reference) ||
                (flags.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint) && !facts.NonNullableValue) ||
                (flags.HasFlag(GenericParameterAttributes.DefaultConstructorConstraint) && !facts.DefaultConstructor) ||
                (!flags.HasFlag(GenericParameterAttributes.AllowByRefLike) && facts.MayBeByRefLike))
                return false;
            foreach (var bound in parameter.GetConstraints())
                if (ResolveTypeSignature(reader, reader.GetGenericParameterConstraint(bound).Type, null, arguments) is not { } required ||
                    !proof.Converts(argument, required)) return false;
        }
        return true;
    }

    sealed class GenericApplicationProof(PublicTypeCatalog catalog, ResolvedTypeDefinition caller, MethodDefinitionHandle callerMethod)
    {
        internal readonly record struct TypeFacts(bool Known, bool Reference, bool NonNullableValue, bool DefaultConstructor, bool MayBeByRefLike);

        ResolvedTypeDefinition? Definition(TypeNode.Fqn name)
        {
            if (name.Assembly is not { } scope)
                return ExactReferenceTypeName.IsPrimitiveName(name.Name) ? catalog.CoreDefinition(caller.Reader, name.Name) : null;
            var candidate = catalog.ResolveScopedDefinition(new AssemblyName(scope).Name!, name.Name);
            return candidate is { } definition && NativeSignatureReader.NominalLeaf(definition.Reader, definition.Handle) == (scope, name.Name)
                ? definition : null;
        }

        bool IsCore(TypeNode type, string name) => type is TypeNode.Fqn named && named.Name == name &&
            SameDefinition(Definition(named), catalog.CoreDefinition(caller.Reader, name));

        static bool SameDefinition(ResolvedTypeDefinition? left, ResolvedTypeDefinition? right) =>
            left != null && right != null && left.Handle == right.Handle &&
            (ReferenceEquals(left.Reader, right.Reader) || left.DefinitionPath != null && left.DefinitionPath == right.DefinitionPath);

        GenericParameter? SourceParameter(TypeNode.Tv variable)
        {
            GenericParameterHandleCollection parameters;
            if (variable.Scope == "type") parameters = caller.Reader.GetTypeDefinition(caller.Handle).GetGenericParameters();
            else if (variable.Scope == "method" && !callerMethod.IsNil)
                parameters = caller.Reader.GetMethodDefinition(callerMethod).GetGenericParameters();
            else return null;
            foreach (var handle in parameters)
            {
                var parameter = caller.Reader.GetGenericParameter(handle);
                if (parameter.Index == variable.I) return parameter;
            }
            return null;
        }

        IEnumerable<TypeNode> Bounds(GenericParameter parameter) => parameter.GetConstraints().Select(handle =>
            catalog.ResolveTypeSignature(caller.Reader, caller.Reader.GetGenericParameterConstraint(handle).Type, null)).OfType<TypeNode>();

        // A conversion to another parameter may box a value. Its bare
        // 'class' flag does not constrain the source's representation.
        // A concrete reference-class bound excludes boxing on the whole
        // dependency chain (unlike Object, ValueType, or Enum).
        bool HasReferenceClassBound(TypeNode bound, HashSet<TypeNode.Tv> active)
        {
            if (bound is TypeNode.Tv variable && SourceParameter(variable) is { } parameter && active.Add(variable))
            {
                try { return Bounds(parameter).Any(parent => HasReferenceClassBound(parent, active)); }
                finally { active.Remove(variable); }
            }
            return bound is TypeNode.Fqn named && Definition(named) is { } definition &&
                !definition.Reader.GetTypeDefinition(definition.Handle).Attributes.HasFlag(TypeAttributes.Interface) &&
                !IsCore(named, "System.Object") && !IsCore(named, "System.ValueType") && !IsCore(named, "System.Enum") &&
                Facts(named).Reference;
        }

        internal TypeFacts Facts(TypeNode argument)
        {
            if (argument is TypeNode.Array) return new(true, true, false, false, false);
            if (argument is TypeNode.Tv variable && SourceParameter(variable) is { } parameter)
            {
                var flags = parameter.Attributes;
                var value = flags.HasFlag(GenericParameterAttributes.NotNullableValueTypeConstraint);
                var reference = flags.HasFlag(GenericParameterAttributes.ReferenceTypeConstraint) ||
                    Bounds(parameter).Any(bound => HasReferenceClassBound(bound, [variable]));
                return new(true, reference, value, value || flags.HasFlag(GenericParameterAttributes.DefaultConstructorConstraint),
                    flags.HasFlag(GenericParameterAttributes.AllowByRefLike));
            }
            if (argument is not TypeNode.Fqn application || Definition(application) is not { } nominal ||
                IsCore(application, "System.Void") || IsCore(application, "System.TypedReference")) return default;
            var row = nominal.Reader.GetTypeDefinition(nominal.Handle);
            var parent = row.BaseType.IsNil ? null : catalog.ResolveTypeSignature(nominal.Reader, row.BaseType, application.Args);
            if (!row.BaseType.IsNil && parent == null) return default;
            var isValue = parent != null && !IsCore(application, "System.Enum") &&
                (IsCore(parent, "System.ValueType") || IsCore(parent, "System.Enum"));
            var hasConstructor = isValue || !row.Attributes.HasFlag(TypeAttributes.Abstract) && row.GetMethods().Any(handle => {
                var method = nominal.Reader.GetMethodDefinition(handle);
                return nominal.Reader.GetString(method.Name) == ".ctor" &&
                    (method.Attributes & (MethodAttributes.MemberAccessMask | MethodAttributes.Static)) == MethodAttributes.Public &&
                    catalog.ResolveMethodSignature(nominal.Reader, handle)?.ParameterTypes.Length == 0;
            });
            var byRefLike = row.GetCustomAttributes().Any(handle => {
                var reader = nominal.Reader;
                var constructor = reader.GetCustomAttribute(handle).Constructor;
                var owner = constructor.Kind switch {
                    HandleKind.MethodDefinition => (EntityHandle)reader.GetMethodDefinition((MethodDefinitionHandle)constructor).GetDeclaringType(),
                    HandleKind.MemberReference => reader.GetMemberReference((MemberReferenceHandle)constructor).Parent,
                    _ => default,
                };
                return owner.Kind is HandleKind.TypeDefinition or HandleKind.TypeReference &&
                    catalog.ResolveTypeSignature(reader, owner, null) is { } attribute &&
                    IsCore(attribute, "System.Runtime.CompilerServices.IsByRefLikeAttribute");
            });
            return new(true, !isValue, isValue && !IsCore(application, "System.Nullable`1"), hasConstructor, byRefLike);
        }

        bool Identical(TypeNode from, TypeNode to) => (from, to) switch {
            (TypeNode.Fqn left, TypeNode.Fqn right) => SameDefinition(Definition(left), Definition(right)) &&
                (left.Args ?? []).Length == (right.Args ?? []).Length &&
                (left.Args ?? []).Zip(right.Args ?? []).All(pair => Identical(pair.First, pair.Second)),
            (TypeNode.Array left, TypeNode.Array right) => left.SzArray == right.SzArray && left.Rank == right.Rank && Identical(left.Elem, right.Elem),
            _ => from == to,
        };

        internal bool Converts(TypeNode from, TypeNode to) => Converts(from, to, [], false);

        bool Converts(TypeNode from, TypeNode to, HashSet<(TypeNode, TypeNode, bool)> active, bool referenceOnly)
        {
            if (Identical(from, to)) return true;
            if (referenceOnly && (!Facts(from).Reference || !Facts(to).Reference)) return false;
            if (!active.Add((from, to, referenceOnly))) return false;
            try
            {
                if (IsCore(to, "System.Object")) return Facts(from) is { Known: true, MayBeByRefLike: false };
                if (from is TypeNode.Tv variable && SourceParameter(variable) is { } parameter)
                    return Bounds(parameter).Any(bound => Converts(bound, to, active, referenceOnly));
                if (from is TypeNode.Array array)
                {
                    if (to is TypeNode.Array target)
                        return target.SzArray == array.SzArray && target.Rank == array.Rank && Converts(array.Elem, target.Elem, active, true);
                    if (IsCore(to, "System.Array")) return true;
                    if (to is TypeNode.Fqn { Args: [var element] } face && array.SzArray && IsCore(face, face.Name) &&
                        face.Name is "System.Collections.Generic.IEnumerable`1" or "System.Collections.Generic.ICollection`1" or
                            "System.Collections.Generic.IList`1" or "System.Collections.Generic.IReadOnlyCollection`1" or
                            "System.Collections.Generic.IReadOnlyList`1")
                        return Converts(array.Elem, element, active, true);
                    if (catalog.CoreDefinition(caller.Reader, "System.Array") is { } coreArray)
                    {
                        var (scope, name) = NativeSignatureReader.NominalLeaf(coreArray.Reader, coreArray.Handle);
                        return Converts(new TypeNode.Fqn(name) { Assembly = scope }, to, active, referenceOnly);
                    }
                    return false;
                }
                if (from is not TypeNode.Fqn owner || Definition(owner) is not { } definition) return false;
                var reader = definition.Reader;
                var row = reader.GetTypeDefinition(definition.Handle);
                if (to is TypeNode.Fqn requested && SameDefinition(definition, Definition(requested)) &&
                    owner.Args is { } supplied && requested.Args is { } required && supplied.Length == required.Length &&
                    row.GetGenericParameters().Count == supplied.Length && row.GetGenericParameters().All(handle => {
                        var slot = reader.GetGenericParameter(handle);
                        var i = slot.Index;
                        return (slot.Attributes & GenericParameterAttributes.VarianceMask) switch {
                            GenericParameterAttributes.Covariant => Converts(supplied[i], required[i], active, true),
                            GenericParameterAttributes.Contravariant => Converts(required[i], supplied[i], active, true),
                            _ => Identical(supplied[i], required[i]),
                        };
                    })) return true;
                return row.GetInterfaceImplementations().Select(handle => reader.GetInterfaceImplementation(handle).Interface)
                    .Append(row.BaseType).Where(edge => !edge.IsNil)
                    .Any(edge => catalog.ResolveTypeSignature(reader, edge, owner.Args) is { } parent && Converts(parent, to, active, referenceOnly));
            }
            finally { active.Remove((from, to, referenceOnly)); }
        }
    }
}
