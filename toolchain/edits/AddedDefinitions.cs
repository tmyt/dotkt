using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace DotKt.Build;

// Serialize definitions that already have live identities. Ownership of ECMA rows
// comes from the candidate metadata, never from a member's name or signature.
internal sealed class AddedDefinitions(MetadataReader reader, int generation,
    IReadOnlyDictionary<EntityHandle, EntityHandle> additions, Func<EntityHandle, EntityHandle> translate,
    Func<BlobHandle, byte[]> signature, Func<TableIndex, int> previousRowCount, MetadataReader baseline,
    Action<MethodDefinitionHandle, string> recordName, IReadOnlyDictionary<PropertyDefinitionHandle, GeneratedCache> caches,
    Func<TypeDefinitionHandle, EntityHandle> propertyMap)
{
    internal void Append(MetadataBuilder metadata, BlobBuilder il, Func<MethodDefinitionHandle, byte[]> encodeBody,
        List<EntityHandle> rows, List<(EntityHandle Handle, EditAndContinueOperation Operation)> log)
    {
        if (additions.Count == 0) return;
        var parameters = new Dictionary<ParameterHandle, MethodDefinitionHandle>();
        var interfaces = new Dictionary<InterfaceImplementationHandle, TypeDefinitionHandle>();
        var cacheFields = caches.Values.Select(cache => cache.Field).ToHashSet();
        var cacheGetters = caches.Values.Select(cache => cache.Getter).ToHashSet();
        // This is just a name reservation, not edit correspondence. A baseline
        // name can contain the same spelling as an otherwise fresh name.
        var reserved = baseline.TypeDefinitions.Select(h => baseline.GetString(baseline.GetTypeDefinition(h).Name))
            .Concat(baseline.MethodDefinitions.Select(h => baseline.GetString(baseline.GetMethodDefinition(h).Name)))
            .Concat(baseline.FieldDefinitions.Select(h => baseline.GetString(baseline.GetFieldDefinition(h).Name)))
            .Concat(baseline.PropertyDefinitions.Select(h => baseline.GetString(baseline.GetPropertyDefinition(h).Name)))
            .ToHashSet(StringComparer.Ordinal);
        var ordered = additions.OrderBy(row => MetadataTokens.GetToken(row.Value)).ToArray();
        foreach (var (candidate, live) in ordered)
        {
            if (candidate.IsNil || live.IsNil || candidate.Kind != live.Kind)
                throw Reject(candidate, "invalid live definition token");
            switch (candidate.Kind)
            {
                case HandleKind.TypeDefinition:
                {
                    var row = reader.GetTypeDefinition((TypeDefinitionHandle)candidate);
                    if ((row.Attributes & (TypeAttributes.LayoutMask | TypeAttributes.Interface)) != TypeAttributes.AutoLayout ||
                        !row.GetLayout().IsDefault ||
                        row.GetDeclarativeSecurityAttributes().Count != 0 || row.GetEvents().Count != 0 ||
                        row.GetProperties().Count != 0 ||
                        row.GetMethodImplementations().Count != 0)
                        throw Reject(candidate, "unsupported type declaration rows");
                    foreach (var child in row.GetFields()) RequireAdded(child);
                    foreach (var child in row.GetMethods()) RequireAdded(child);
                    foreach (var child in row.GetNestedTypes()) RequireAdded(child);
                    foreach (var child in row.GetGenericParameters()) RequireAdded(child);
                    foreach (var child in row.GetInterfaceImplementations())
                    {
                        RequireAdded(child);
                        interfaces.Add(child, (TypeDefinitionHandle)candidate);
                    }
                    break;
                }
                case HandleKind.FieldDefinition:
                {
                    var row = reader.GetFieldDefinition((FieldDefinitionHandle)candidate);
                    if (!additions.ContainsKey(row.GetDeclaringType()) && !cacheFields.Contains((FieldDefinitionHandle)candidate))
                        throw Reject(candidate, "cannot add storage to an existing type");
                    if (!row.GetDefaultValue().IsNil || !row.GetMarshallingDescriptor().IsNil ||
                        row.GetRelativeVirtualAddress() != 0 || row.GetOffset() >= 0)
                        throw Reject(candidate, "unsupported field declaration rows");
                    break;
                }
                case HandleKind.MethodDefinition:
                {
                    var method = (MethodDefinitionHandle)candidate;
                    var row = reader.GetMethodDefinition(method);
                    var owner = row.GetDeclaringType();
                    if (!additions.ContainsKey(owner) && !cacheGetters.Contains(method) &&
                        ((row.Attributes & (MethodAttributes.Static | MethodAttributes.Virtual | MethodAttributes.SpecialName |
                            MethodAttributes.RTSpecialName)) != MethodAttributes.Static ||
                         (reader.GetTypeDefinition(owner).Attributes & TypeAttributes.Interface) != 0))
                        throw Reject(candidate, "only ordinary static helpers can be added to an existing type");
                    if (row.RelativeVirtualAddress == 0 ||
                        (row.ImplAttributes & (MethodImplAttributes.CodeTypeMask | MethodImplAttributes.ManagedMask |
                            MethodImplAttributes.InternalCall)) != MethodImplAttributes.IL ||
                        (row.Attributes & MethodAttributes.PinvokeImpl) != 0 || !row.GetImport().Module.IsNil ||
                        row.GetGenericParameters().Count != 0 ||
                        (!additions.ContainsKey(owner) && reader.GetTypeDefinition(owner).GetGenericParameters().Count != 0) ||
                        row.GetDeclarativeSecurityAttributes().Count != 0)
                        throw Reject(candidate, "expected a nongeneric managed-IL method");
                    foreach (var child in row.GetParameters())
                    {
                        RequireAdded(child);
                        parameters.Add(child, method);
                    }
                    break;
                }
                case HandleKind.Parameter:
                {
                    var row = reader.GetParameter((ParameterHandle)candidate);
                    if (!parameters.ContainsKey((ParameterHandle)candidate) || !row.GetDefaultValue().IsNil ||
                        !row.GetMarshallingDescriptor().IsNil)
                        throw Reject(candidate, "unsupported parameter declaration rows or missing added method");
                    break;
                }
                case HandleKind.PropertyDefinition:
                {
                    if (!caches.TryGetValue((PropertyDefinitionHandle)candidate, out var cache))
                        throw Reject(candidate, "only a generated instance cache property can be added");
                    RequireAdded(cache.Getter);
                    RequireAdded(cache.Field);
                    break;
                }
                case HandleKind.InterfaceImplementation:
                    if (!interfaces.ContainsKey((InterfaceImplementationHandle)candidate))
                        throw Reject(candidate, "cannot add an interface to an existing type");
                    break;
                case HandleKind.GenericParameter:
                {
                    var row = reader.GetGenericParameter((GenericParameterHandle)candidate);
                    RequireAdded(row.Parent);
                    foreach (var child in row.GetConstraints()) RequireAdded(child);
                    break;
                }
                case HandleKind.GenericParameterConstraint:
                    RequireAdded(reader.GetGenericParameterConstraint((GenericParameterConstraintHandle)candidate).Parameter);
                    break;
                default:
                    throw Reject(candidate, "unsupported added definition table");
            }
        }

        var attributes = new List<CustomAttributeHandle>();
        int nested = previousRowCount(TableIndex.NestedClass);
        foreach (var (candidate, live) in ordered)
        {
            switch (candidate.Kind)
            {
                case HandleKind.TypeDefinition:
                {
                    var row = reader.GetTypeDefinition((TypeDefinitionHandle)candidate);
                    // EnC associates the added children via EncLog, not through
                    // a MethodList/FieldList over this generation's physical rows.
                    metadata.AddTypeDefinition(row.Attributes, Text(row.Namespace), FreshName(row.Name, live),
                        translate(row.BaseType), fieldList: default, methodList: default);
                    break;
                }
                case HandleKind.FieldDefinition:
                {
                    var row = reader.GetFieldDefinition((FieldDefinitionHandle)candidate);
                    metadata.AddFieldDefinition(row.Attributes, cacheFields.Contains((FieldDefinitionHandle)candidate)
                        ? FreshName(row.Name, live) : Text(row.Name), Signature(row.Signature));
                    log.Add((translate(row.GetDeclaringType()), EditAndContinueOperation.AddField));
                    break;
                }
                case HandleKind.MethodDefinition:
                {
                    var method = (MethodDefinitionHandle)candidate;
                    var row = reader.GetMethodDefinition(method);
                    var owner = row.GetDeclaringType();
                    var body = encodeBody(method);
                    if (body.Length == 0) throw Reject(candidate, "missing method body");
                    il.Align(4);
                    metadata.AddMethodDefinition(row.Attributes, row.ImplAttributes,
                        additions.ContainsKey(owner) ? Text(row.Name) : FreshName(row.Name, live, method),
                        Signature(row.Signature), il.Count, parameterList: default);
                    il.WriteBytes(body);
                    log.Add((translate(owner), EditAndContinueOperation.AddMethod));
                    break;
                }
                case HandleKind.Parameter:
                {
                    var param = (ParameterHandle)candidate;
                    var row = reader.GetParameter(param);
                    metadata.AddParameter(row.Attributes, Text(row.Name), row.SequenceNumber);
                    log.Add((translate(parameters[param]), EditAndContinueOperation.AddParameter));
                    break;
                }
                case HandleKind.InterfaceImplementation:
                {
                    var handle = (InterfaceImplementationHandle)candidate;
                    metadata.AddInterfaceImplementation((TypeDefinitionHandle)translate(interfaces[handle]),
                        translate(reader.GetInterfaceImplementation(handle).Interface));
                    break;
                }
                case HandleKind.GenericParameter:
                {
                    var row = reader.GetGenericParameter((GenericParameterHandle)candidate);
                    metadata.AddGenericParameter(translate(row.Parent), row.Attributes, Text(row.Name), row.Index);
                    break;
                }
                case HandleKind.GenericParameterConstraint:
                {
                    var row = reader.GetGenericParameterConstraint((GenericParameterConstraintHandle)candidate);
                    metadata.AddGenericParameterConstraint((GenericParameterHandle)translate(row.Parameter), translate(row.Type));
                    break;
                }
                case HandleKind.PropertyDefinition:
                {
                    var handle = (PropertyDefinitionHandle)candidate;
                    var row = reader.GetPropertyDefinition(handle);
                    metadata.AddProperty(row.Attributes, FreshName(row.Name, live), Signature(row.Signature));
                    // AddProperty attaches the next Property row through the
                    // already-live map, not through its declaring TypeDef.
                    log.Add((propertyMap(caches[handle].Owner), EditAndContinueOperation.AddProperty));
                    break;
                }
            }
            Default(live);
            attributes.AddRange(reader.GetCustomAttributes(candidate));
        }

        int semantics = previousRowCount(TableIndex.MethodSemantics);
        foreach (var (candidate, live) in ordered)
        {
            if (candidate.Kind != HandleKind.PropertyDefinition) continue;
            var cache = caches[(PropertyDefinitionHandle)candidate];
            metadata.AddMethodSemantics(live, MethodSemanticsAttributes.Getter, (MethodDefinitionHandle)translate(cache.Getter));
            Default(MetadataTokens.EntityHandle(TableIndex.MethodSemantics, checked(++semantics)));
        }

        // The CLR attaches new fields, methods and parameters via EncLog. The
        // separate nesting table has its own rows and only needs Default.
        foreach (var (candidate, live) in ordered)
        {
            if (candidate.Kind != HandleKind.TypeDefinition) continue;
            var parent = reader.GetTypeDefinition((TypeDefinitionHandle)candidate).GetDeclaringType();
            if (parent.IsNil) continue;
            metadata.AddNestedType((TypeDefinitionHandle)live, (TypeDefinitionHandle)translate(parent));
            Default(MetadataTokens.EntityHandle(TableIndex.NestedClass, checked(++nested)));
        }

        int attribute = previousRowCount(TableIndex.CustomAttribute);
        foreach (var entry in attributes.Select(handle => reader.GetCustomAttribute(handle))
                     .Select(row => (Row: row, Parent: translate(row.Parent)))
                     .OrderBy(entry => CodedIndex.HasCustomAttribute(entry.Parent)))
        {
            metadata.AddCustomAttribute(entry.Parent, translate(entry.Row.Constructor),
                metadata.GetOrAddBlob(reader.GetBlobContent(entry.Row.Value)));
            Default(MetadataTokens.CustomAttributeHandle(checked(++attribute)));
        }

        void RequireAdded(EntityHandle handle)
        {
            if (!additions.ContainsKey(handle)) throw Reject(handle, "a new owner must receive all its declarations");
        }

        void Default(EntityHandle handle)
        {
            rows.Add(handle);
            log.Add((handle, EditAndContinueOperation.Default));
        }

        StringHandle Text(StringHandle handle) => metadata.GetOrAddString(reader.GetString(handle));
        BlobHandle Signature(BlobHandle handle) => metadata.GetOrAddBlob(signature(handle));
        StringHandle FreshName(StringHandle handle, EntityHandle live, MethodDefinitionHandle method = default)
        {
            // Reserve the rightmost generation/token pair so a disambiguator
            // cannot collide with a name assigned to a different addition.
            var suffix = FormattableString.Invariant($"$dotkt$enc${generation}${MetadataTokens.GetToken(live):x8}");
            string prefix = reader.GetString(handle);
            while (reserved.Contains(prefix + suffix)) prefix += "$";
            if (!method.IsNil) recordName(method, prefix + suffix);
            return metadata.GetOrAddString(prefix + suffix);
        }
    }

    static UnsupportedEdit Reject(EntityHandle handle, string reason) => new(
        $"Cannot add declaration 0x{MetadataTokens.GetToken(handle):x8}: {reason}.");
}
