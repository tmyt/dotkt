using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.RegularExpressions;

// Validated view of the C# extension-member graph. Names are deliberately not discovery keys:
// ExtensionMarkerAttribute supplies the marker edge, ExtensionAttribute supplies the two containers, and only then
// are the special-name/shape requirements checked. This keeps ordinary user types named <G>$... or <M>$... inert.
internal sealed class CSharp14ExtensionCatalog
{
    internal sealed record Function(
        MethodDefinitionHandle Declaration,
        MethodDefinitionHandle Implementation,
        MethodDefinitionHandle ReceiverMarker,
        int BlockArity);

    internal sealed record Property(
        PropertyDefinitionHandle Declaration,
        MethodDefinitionHandle GetterImplementation,
        MethodDefinitionHandle SetterImplementation,
        MethodDefinitionHandle ReceiverMarker,
        int BlockArity);

    internal sealed record Container(
        IReadOnlyList<Function> Functions,
        IReadOnlyList<Property> Properties,
        IReadOnlyList<Indexer> Indexers);

    internal sealed record Indexer(
        MethodDefinitionHandle GetterImplementation,
        MethodDefinitionHandle SetterImplementation);

    private sealed record ReceiverMarker(TypeDefinitionHandle Type, MethodDefinitionHandle Method, string ReceiverType);

    private const string ExtensionAttribute = "System.Runtime.CompilerServices.ExtensionAttribute";
    private const string ExtensionMarkerAttribute = "System.Runtime.CompilerServices.ExtensionMarkerAttribute";
    private const string CompilerGeneratedAttribute = "System.Runtime.CompilerServices.CompilerGeneratedAttribute";

    private readonly Dictionary<TypeDefinitionHandle, Container> _containers;
    private readonly HashSet<TypeDefinitionHandle> _infrastructure;

    private CSharp14ExtensionCatalog(
        Dictionary<TypeDefinitionHandle, Container> containers,
        HashSet<TypeDefinitionHandle> infrastructure)
    {
        _containers = containers;
        _infrastructure = infrastructure;
    }

    internal bool TryGetContainer(TypeDefinitionHandle handle, out Container container) =>
        _containers.TryGetValue(handle, out container!);

    internal bool IsInfrastructure(TypeDefinitionHandle handle) => _infrastructure.Contains(handle);

    internal static CSharp14ExtensionCatalog Discover(
        PEReader pe,
        MetadataReader md,
        MetadataAttributes attrs,
        Func<TypeDefinitionHandle, string?> defaultIndexedMember)
    {
        // DotKt imports follow the operands on the FIR declarations. The C#
        // projection is a distinct initial selection for foreign images only.
        if (attrs.IsDotKtAssembly) return new([], []);
        var markers = new Dictionary<EntityHandle, string>();
        foreach (var (parent, value) in attrs.StringAttributes(ExtensionMarkerAttribute))
        {
            if (parent.Kind is not (HandleKind.MethodDefinition or HandleKind.PropertyDefinition))
                throw new InvalidDataException(
                    $"[{ExtensionMarkerAttribute}] has unsupported target {parent.Kind}");
            if (!markers.TryAdd(parent, value))
                throw new InvalidDataException(
                    $"duplicate [{ExtensionMarkerAttribute}] on metadata token 0x{MetadataTokens.GetToken(parent):X8}");
        }

        if (markers.Count == 0) return new([], []);
        var propertyOwners = new Dictionary<PropertyDefinitionHandle, TypeDefinitionHandle>();
        foreach (var typeHandle in md.TypeDefinitions)
            foreach (var propertyHandle in md.GetTypeDefinition(typeHandle).GetProperties())
                propertyOwners.Add(propertyHandle, typeHandle);

        var groups = markers.GroupBy(pair => pair.Key.Kind switch
        {
            HandleKind.MethodDefinition => md.GetMethodDefinition((MethodDefinitionHandle)pair.Key).GetDeclaringType(),
            HandleKind.PropertyDefinition => propertyOwners[(PropertyDefinitionHandle)pair.Key],
            _ => default,
        });

        var containers = new Dictionary<TypeDefinitionHandle, Container>();
        var infrastructure = new HashSet<TypeDefinitionHandle>();
        foreach (var groupParents in groups)
        {
            var groupHandle = groupParents.Key;
            var group = md.GetTypeDefinition(groupHandle);
            var containerHandle = group.GetDeclaringType();
            if (containerHandle.IsNil ||
                (group.Attributes & TypeAttributes.SpecialName) == 0 ||
                !attrs.Has(groupHandle, ExtensionAttribute, requireTrust: false))
                throw Malformed(md, groupHandle, "grouping type must be a nested specialname [Extension] type");
            var container = md.GetTypeDefinition(containerHandle);
            if (!container.GetDeclaringType().IsNil ||
                (container.Attributes & (TypeAttributes.Abstract | TypeAttributes.Sealed)) !=
                    (TypeAttributes.Abstract | TypeAttributes.Sealed) ||
                !attrs.Has(containerHandle, ExtensionAttribute, requireTrust: false))
                throw Malformed(md, groupHandle, "grouping type must belong to a top-level static [Extension] container");

            var blockArity = group.GetGenericParameters().Count;
            // One CLR grouping type can carry several source receiver markers. Resolve each explicit
            // attribute edge within this group, sharing the validated metadata for the selected marker.
            var receivers = new Dictionary<string, ReceiverMarker>(StringComparer.Ordinal);
            var declaredReceivers = new Dictionary<EntityHandle, ReceiverMarker>();
            foreach (var (declaration, markerName) in groupParents)
            {
                if (!receivers.TryGetValue(markerName, out var receiver))
                {
                    receiver = ReadReceiverMarker(pe, md, attrs, groupHandle, markerName, blockArity);
                    receivers.Add(markerName, receiver);
                    infrastructure.Add(receiver.Type);
                }
                declaredReceivers.Add(declaration, receiver);
            }

            var propertyAccessorMethods = new HashSet<MethodDefinitionHandle>();
            var properties = new List<Property>();
            var indexers = new List<Indexer>();
            var defaultMember = new Lazy<string?>(() => defaultIndexedMember(groupHandle));
            foreach (var propertyHandle in group.GetProperties())
            {
                var property = md.GetPropertyDefinition(propertyHandle);
                var accessors = property.GetAccessors();
                var handles = new[] { accessors.Getter, accessors.Setter }.Where(h => !h.IsNil).ToArray();
                if (!declaredReceivers.TryGetValue(propertyHandle, out var receiver))
                {
                    if (handles.Any(handle => markers.ContainsKey(handle)))
                        throw Malformed(md, groupHandle, "marked property accessor has no marked Property row");
                    continue;
                }
                if (handles.Length == 0 ||
                    handles.Any(handle => !declaredReceivers.TryGetValue(handle, out var accessorReceiver) ||
                        accessorReceiver.Type != receiver.Type))
                    throw Malformed(md, groupHandle, "property and accessor marker edges are inconsistent");
                foreach (var handle in handles) propertyAccessorMethods.Add(handle);

                if ((md.GetMethodDefinition(handles[0]).Attributes & MethodAttributes.Static) == 0)
                {
                    // C# 15 indexers declare indexed Property rows in the grouping graph. Unlike ordinary
                    // extension methods, their physical accessors have no method-level [Extension] marker.
                    var signature = property.DecodeSignature(RawSignatureTypeProvider.Instance,
                        new GenericContext(groupHandle, default, ImmutableDictionary<GenericParameterHandle, int>.Empty));
                    MethodDefinitionHandle PairAccessor(MethodDefinitionHandle accessor) => accessor.IsNil
                        ? default
                        : PairImplementation(pe, md, containerHandle, groupHandle, accessor, blockArity,
                            receiverType: receiver.ReceiverType);
                    if (signature.Header.IsInstance && signature.ParameterTypes.Length != 0 &&
                        md.GetString(property.Name) == defaultMember.Value)
                        indexers.Add(new Indexer(
                            PairAccessor(accessors.Getter), PairAccessor(accessors.Setter)));
                    continue;
                }
                if (accessors.Getter.IsNil)
                    throw Malformed(md, groupHandle, "static extension property has no getter");
                var getterImplementation = PairImplementation(
                    pe, md, containerHandle, groupHandle, accessors.Getter, blockArity);
                var setterImplementation = accessors.Setter.IsNil
                    ? default
                    : PairImplementation(pe, md, containerHandle, groupHandle, accessors.Setter, blockArity);
                properties.Add(new Property(
                    propertyHandle,
                    getterImplementation,
                    setterImplementation,
                    receiver.Method,
                    blockArity));
            }

            var functions = new List<Function>();
            foreach (var declarationHandle in group.GetMethods())
            {
                var declarationName = md.GetString(md.GetMethodDefinition(declarationHandle).Name);
                // PersistedAssemblyBuilder inserts a default instance constructor on DotKt's otherwise metadata-only
                // sealed grouping TypeDef. Constructors are not extension declarations and Roslyn ignores this one;
                // keep validating every non-constructor callable exactly like a native C# 14 graph.
                if (declarationName is ".ctor" or ".cctor") continue;
                if (!declaredReceivers.TryGetValue(declarationHandle, out var receiver))
                    throw Malformed(md, groupHandle, "grouping type contains an unmarked callable declaration");
                if (propertyAccessorMethods.Contains(declarationHandle)) continue;
                if ((md.GetMethodDefinition(declarationHandle).Attributes & MethodAttributes.Static) == 0)
                    continue;
                var implementation = PairImplementation(
                    pe, md, containerHandle, groupHandle, declarationHandle, blockArity);
                functions.Add(new Function(
                    declarationHandle,
                    implementation,
                    receiver.Method,
                    blockArity));
            }

            if (!containers.TryGetValue(containerHandle, out var prior))
                prior = new Container([], [], []);
            containers[containerHandle] = new Container(
                prior.Functions.Concat(functions).ToArray(),
                prior.Properties.Concat(properties).ToArray(),
                prior.Indexers.Concat(indexers).ToArray());
            infrastructure.Add(groupHandle);
        }
        return new CSharp14ExtensionCatalog(containers, infrastructure);
    }

    private static ReceiverMarker ReadReceiverMarker(
        PEReader pe, MetadataReader md, MetadataAttributes attrs, TypeDefinitionHandle groupHandle,
        string markerName, int blockArity)
    {
        if (string.IsNullOrEmpty(markerName))
            throw Malformed(md, groupHandle, "receiver marker name is empty");
        var markerMatches = md.GetTypeDefinition(groupHandle).GetNestedTypes()
            .Where(handle => md.GetString(md.GetTypeDefinition(handle).Name) == markerName)
            .ToArray();
        if (markerMatches.Length != 1)
            throw Malformed(md, groupHandle, $"receiver marker '{markerName}' does not resolve exactly once");
        var markerHandle = markerMatches[0];
        var marker = md.GetTypeDefinition(markerHandle);
        if ((marker.Attributes & (TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.SpecialName)) !=
                (TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.SpecialName))
            throw Malformed(md, markerHandle, "receiver marker has invalid TypeDef flags");

        var markerMethods = marker.GetMethods()
            .Where(handle => md.GetString(md.GetMethodDefinition(handle).Name) == "<Extension>$")
            .ToArray();
        if (markerMethods.Length != 1)
            throw Malformed(md, markerHandle, "receiver marker must declare exactly one <Extension>$ method");
        var markerMethodHandle = markerMethods[0];
        var markerMethod = md.GetMethodDefinition(markerMethodHandle);
        var markerSignature = markerMethod.DecodeSignature(
            RawSignatureTypeProvider.Instance,
            new GenericContext(markerHandle, markerMethodHandle,
                ImmutableDictionary<GenericParameterHandle, int>.Empty));
        if ((markerMethod.Attributes & (MethodAttributes.Static | MethodAttributes.SpecialName)) !=
                (MethodAttributes.Static | MethodAttributes.SpecialName) ||
            !attrs.Has(markerMethodHandle, CompilerGeneratedAttribute, requireTrust: false) ||
            markerSignature.GenericParameterCount != 0 ||
            markerSignature.ParameterTypes.Length != 1 ||
            markerSignature.ReturnType != $"primitive:{(int)PrimitiveTypeCode.Void}" ||
            !MarkerBodyIsSignatureOnly(pe, markerMethod))
            throw Malformed(md, markerHandle, "receiver marker method has an invalid signature or body");

        if (marker.GetGenericParameters().Count != blockArity ||
            !GenericParametersMatch(md, groupHandle, default, markerHandle, default, blockArity, 0, 0))
            throw Malformed(md, markerHandle, "receiver marker generic constraints differ from its grouping type");
        return new ReceiverMarker(markerHandle, markerMethodHandle, markerSignature.ParameterTypes[0]);
    }

    private static MethodDefinitionHandle PairImplementation(
        PEReader pe,
        MetadataReader md,
        TypeDefinitionHandle containerHandle,
        TypeDefinitionHandle groupHandle,
        MethodDefinitionHandle declarationHandle,
        int blockArity,
        string? receiverType = null)
    {
        var declaration = md.GetMethodDefinition(declarationHandle);
        // Indexer declarations are identified by their marked Property/MethodSemantics edges, not their bodies.
        if (receiverType is null && !DeclarationBodyIsSignatureOnly(pe, declaration))
            throw Malformed(md, groupHandle, $"declaration '{md.GetString(declaration.Name)}' is callable");
        var name = md.GetString(declaration.Name);
        var matches = md.GetTypeDefinition(containerHandle).GetMethods()
            .Where(handle => md.GetString(md.GetMethodDefinition(handle).Name) == name)
            .Where(handle => MethodSignaturesMatch(md, groupHandle, declarationHandle, containerHandle, handle,
                blockArity, receiverType))
            .ToArray();
        if (matches.Length != 1)
            throw Malformed(md, groupHandle,
                $"declaration '{name}' resolves to {matches.Length} implementation methods");
        return matches[0];
    }

    private static bool MethodSignaturesMatch(
        MetadataReader md,
        TypeDefinitionHandle groupHandle,
        MethodDefinitionHandle declarationHandle,
        TypeDefinitionHandle containerHandle,
        MethodDefinitionHandle implementationHandle,
        int blockArity,
        string? receiverType)
    {
        var declaration = md.GetMethodDefinition(declarationHandle);
        var implementation = md.GetMethodDefinition(implementationHandle);
        if ((declaration.Attributes & MethodAttributes.MemberAccessMask) !=
                (implementation.Attributes & MethodAttributes.MemberAccessMask) ||
            (implementation.Attributes & MethodAttributes.Static) == 0 ||
            (implementation.Attributes & MethodAttributes.SpecialName) != 0)
            return false;
        var declarationSignature = declaration.DecodeSignature(
            RawSignatureTypeProvider.Instance,
            new GenericContext(groupHandle, declarationHandle,
                ImmutableDictionary<GenericParameterHandle, int>.Empty));
        var implementationSignature = implementation.DecodeSignature(
            RawSignatureTypeProvider.Instance,
            new GenericContext(containerHandle, implementationHandle,
                ImmutableDictionary<GenericParameterHandle, int>.Empty));
        var declarationAttributes = declarationSignature.Header.Attributes;
        var declarationParameters = declarationSignature.ParameterTypes;
        var requiredParameterCount = declarationSignature.RequiredParameterCount;
        if (receiverType is not null)
        {
            if (!declarationSignature.Header.IsInstance ||
                (declaration.Attributes & MethodAttributes.SpecialName) == 0)
                return false;
            declarationAttributes &= ~SignatureAttributes.Instance;
            declarationParameters = declarationParameters.Insert(0, receiverType);
            requiredParameterCount++;
        }
        if (implementationSignature.GenericParameterCount !=
                blockArity + declarationSignature.GenericParameterCount ||
            implementationSignature.Header.CallingConvention != declarationSignature.Header.CallingConvention ||
            (implementationSignature.Header.Attributes & ~SignatureAttributes.Generic) !=
                (declarationAttributes & ~SignatureAttributes.Generic) ||
            implementationSignature.RequiredParameterCount != requiredParameterCount ||
            declarationSignature.ReturnType != NormalizeImplementationType(
                implementationSignature.ReturnType, blockArity) ||
            !declarationParameters.SequenceEqual(
                implementationSignature.ParameterTypes.Select(type => NormalizeImplementationType(type, blockArity)),
                StringComparer.Ordinal))
            return false;
        return GenericParametersMatch(
                md, groupHandle, default, containerHandle, implementationHandle,
                blockArity, 0, blockArity) &&
            GenericParametersMatch(
                md, groupHandle, declarationHandle, containerHandle, implementationHandle,
                declarationSignature.GenericParameterCount, blockArity, blockArity);
    }

    // Compare a range of generic parameters after mapping Roslyn's implementation-method parameter space
    // [block parameters, member parameters] back to the grouping graph's [type parameters, method parameters].
    private static bool GenericParametersMatch(
        MetadataReader md,
        TypeDefinitionHandle leftType,
        MethodDefinitionHandle leftMethod,
        TypeDefinitionHandle rightType,
        MethodDefinitionHandle rightMethod,
        int count,
        int rightOffset,
        int normalizationBlockArity)
    {
        var leftOwner = leftMethod.IsNil
            ? md.GetTypeDefinition(leftType).GetGenericParameters().ToArray()
            : md.GetMethodDefinition(leftMethod).GetGenericParameters().ToArray();
        var rightOwner = rightMethod.IsNil
            ? md.GetTypeDefinition(rightType).GetGenericParameters().ToArray()
            : md.GetMethodDefinition(rightMethod).GetGenericParameters().ToArray();
        if (leftOwner.Length != count || rightOwner.Length < rightOffset + count) return false;
        for (var index = 0; index < count; index++)
        {
            var left = md.GetGenericParameter(leftOwner[index]);
            var right = md.GetGenericParameter(rightOwner[rightOffset + index]);
            if (left.Attributes != right.Attributes) return false;
            var leftContext = new GenericContext(leftType, leftMethod,
                ImmutableDictionary<GenericParameterHandle, int>.Empty);
            var rightContext = new GenericContext(rightType, rightMethod,
                ImmutableDictionary<GenericParameterHandle, int>.Empty);
            var leftConstraints = left.GetConstraints()
                .Select(handle => RawEntity(md, md.GetGenericParameterConstraint(handle).Type, leftContext))
                .OrderBy(value => value, StringComparer.Ordinal);
            var rightConstraints = right.GetConstraints()
                .Select(handle => NormalizeImplementationType(
                    RawEntity(md, md.GetGenericParameterConstraint(handle).Type, rightContext), normalizationBlockArity))
                .OrderBy(value => value, StringComparer.Ordinal);
            if (!leftConstraints.SequenceEqual(rightConstraints, StringComparer.Ordinal)) return false;
        }
        return true;
    }

    private static string RawEntity(MetadataReader md, EntityHandle handle, GenericContext context) => handle.Kind switch
    {
        HandleKind.TypeDefinition => RawSignatureTypeProvider.Instance.GetTypeFromDefinition(
            md, (TypeDefinitionHandle)handle, 0),
        HandleKind.TypeReference => RawSignatureTypeProvider.Instance.GetTypeFromReference(
            md, (TypeReferenceHandle)handle, 0),
        HandleKind.TypeSpecification => RawSignatureTypeProvider.Instance.GetTypeFromSpecification(
            md, context, (TypeSpecificationHandle)handle, 0),
        _ => throw new InvalidDataException($"generic constraint has unsupported handle kind {handle.Kind}"),
    };

    private static string NormalizeImplementationType(string type, int blockArity) =>
        Regex.Replace(type, @"!!([0-9]+)", match =>
        {
            var index = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            return index < blockArity ? $"!{index}" : $"!!{index - blockArity}";
        });

    private static bool MarkerBodyIsSignatureOnly(PEReader pe, MethodDefinition method)
    {
        // Reference assemblies intentionally strip both marker and declaration bodies. Implementation assemblies
        // carry a trivial marker ret and a non-returning declaration stub.
        if (method.RelativeVirtualAddress == 0) return true;
        var body = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() ?? [];
        return body.SequenceEqual(new byte[] { 0x2A }) || IsKnownThrowStub(body);
    }

    private static bool DeclarationBodyIsSignatureOnly(PEReader pe, MethodDefinition method)
    {
        if (method.RelativeVirtualAddress == 0) return true;
        var body = pe.GetMethodBody(method.RelativeVirtualAddress).GetILBytes() ?? [];
        // Roslyn 14 on net10 emits ldnull/throw; earlier released compiler builds emitted
        // newobj NotSupportedException/throw. Accept those exact generated forms, not arbitrary code that happens
        // to end in throw after observable work.
        return IsKnownThrowStub(body);
    }

    private static bool IsKnownThrowStub(byte[] body) =>
        body.SequenceEqual(new byte[] { 0x14, 0x7A }) || // ldnull; throw
        body.Length == 6 && body[0] == 0x73 && body[^1] == 0x7A; // newobj <ctor>; throw

    private static InvalidDataException Malformed(
        MetadataReader md,
        TypeDefinitionHandle type,
        string detail)
    {
        var definition = md.GetTypeDefinition(type);
        var name = md.GetString(definition.Name);
        return new InvalidDataException($"malformed C# extension graph at '{name}': {detail}");
    }
}
