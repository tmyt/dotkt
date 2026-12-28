using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DotKt.Bir;
using DotKt.Klib.Metadata;
using KType = DotKt.Klib.Metadata.Type;

internal sealed partial class AssemblyScanner
{
    private sealed record InterfaceParameterContract(MetadataReader Reader, MethodDefinitionHandle Method,
        SignatureDecoder Decoder, ImmutableArray<KType> Arguments);

    private readonly record struct AppliedInterface(string Definition, string Arguments);
    private readonly record struct AppliedInterfaceSlot(AppliedInterface Interface, MethodDefinitionHandle Method);

    private sealed record ImplicitInterfaceProjection(
        ILookup<(int Level, MethodDefinitionHandle Method), InterfaceParameterContract> Contracts,
        IReadOnlySet<AppliedInterfaceSlot> ClassSlots,
        IReadOnlyList<InheritedInterfaceView> InheritedCompletions);

    private sealed record InheritedInterfaceView(InheritedDefaultImplementation Slot, bool IsOperator,
        bool FinalClassImplementation);

    private sealed record InheritedInterfaceApplication(TypeNode.Fqn NativeOwner, ImmutableArray<KType> Arguments);

    private sealed record InterfaceApplication(ResolvedTypeDefinition Definition, SignatureDecoder Decoder,
        AppliedInterface Open, AppliedInterface Applied, ImmutableArray<string> OpenArguments,
        ImmutableArray<KType> Arguments, Lazy<InheritedInterfaceApplication>? InheritedView);

    private static AppliedInterface InterfaceIdentity(ResolvedTypeDefinition definition, ImmutableArray<string> arguments) =>
        new(RawSignatureTypeProvider.DefinitionReference(definition.Reader, definition.Handle), string.Join(",", arguments));

    private static bool IsPublicInstanceVirtual(MethodAttributes flags) =>
        (flags & (MethodAttributes.MemberAccessMask | MethodAttributes.Static | MethodAttributes.Virtual)) ==
            (MethodAttributes.Public | MethodAttributes.Virtual);

    private ImplicitInterfaceProjection ImplicitInterfaceContracts(
        List<OverrideBase> bases, GenericContext context, NameTable names, SignatureDecoder signatures,
        ResolvedTypeDefinition? source = null, bool projectInheritedViews = true)
    {
        var classApplications = new List<(ResolvedTypeDefinition Owner, SignatureDecoder Decoder,
            ImmutableArray<KType> Arguments, ImmutableArray<string> Physical)>();
        var owner = source ?? new ResolvedTypeDefinition(_md, context.Type, _definitionPath);
        ImmutableArray<string> classArguments = [];
        classApplications.Add((owner, signatures, [], classArguments));
        foreach (var parent in bases)
        {
            var edge = owner.Reader.GetTypeDefinition(owner.Handle).BaseType;
            if (!_publicTypeCatalog.TryResolveDefinition(owner.Reader, edge, out var resolved, owner.DefinitionPath,
                    exactAssemblyIdentity: true) ||
                RawSignatureTypeProvider.DefinitionReference(resolved.Reader, resolved.Handle) !=
                    RawSignatureTypeProvider.DefinitionReference(parent.Reader, parent.Owner))
                break;
            classArguments = SlotIdentity(owner.DefinitionPath, classArguments, exactAssemblyIdentity: true)
                .BaseArguments(owner.Reader, edge, context);
            owner = resolved;
            classApplications.Add((owner, parent.Decoder, parent.Arguments, classArguments));
        }

        // Keep the CLR dispatch search physical, but take eligibility from the
        // same projected edges that build the Kotlin supertype graph.
        var exposed = new HashSet<AppliedInterface>();
        foreach (var (definition, decoder, _, physical) in classApplications)
            VisitProjected(new(definition, physical, default), decoder);

        var bindings = new Dictionary<AppliedInterfaceSlot,
            ((int Level, MethodDefinitionHandle Method, bool Unique) Body, InterfaceParameterContract Contract)>();
        var introducedClassSlots = new HashSet<AppliedInterfaceSlot>();
        var inheritedCompletions = new List<InheritedInterfaceView>();
        var effectiveParameters = new Dictionary<(int Level, MethodDefinitionHandle Method), ValueParameter[]>();
        var inheritedInterfaces = new HashSet<AppliedInterface>();
        var methods = new ILookup<string, MethodDefinitionHandle>?[classApplications.Count];
        for (int i = classApplications.Count - 1; i >= 0; --i)
        {
            var (selected, decoder, arguments, physical) = classApplications[i];
            var reader = selected.Reader;
            var definition = reader.GetTypeDefinition(selected.Handle);
            if (definition.GetInterfaceImplementations().Count == 0 &&
                definition.GetMethodImplementations().Count == 0) continue;
            var frame = new GenericContext(selected.Handle, default, new Dictionary<GenericParameterHandle, int>());
            var declared = new HashSet<AppliedInterface>();
            var applications = new Dictionary<AppliedInterface, InterfaceApplication>();
            var classRaw = SlotIdentity(selected.DefinitionPath, exactAssemblyIdentity: true);
            VisitEdges(selected, decoder, frame, arguments, [], physical, null, direct: true);
            var explicitSlots = ExplicitSlots(reader, definition, frame, selected.DefinitionPath, classRaw,
                SlotIdentity(selected.DefinitionPath, physical, exactAssemblyIdentity: true));
            var placed = new HashSet<AppliedInterfaceSlot>();
            foreach (var application in applications.Values)
            {
                var interfaceReader = application.Definition.Reader;
                var interfaceRaw = SlotIdentity(application.Definition.DefinitionPath, application.OpenArguments,
                    exactAssemblyIdentity: true);
                foreach (var handle in interfaceReader.GetTypeDefinition(application.Definition.Handle).GetMethods())
                {
                    var declaration = interfaceReader.GetMethodDefinition(handle);
                    if (!IsPublicInstanceVirtual(declaration.Attributes)) continue;
                    var openSlot = new AppliedInterfaceSlot(application.Open, handle);
                    var slot = new AppliedInterfaceSlot(application.Applied, handle);
                    // A MethodImpl takes precedence for exactly its declared interface application and MethodDef.
                    if (explicitSlots.ContainsKey(openSlot))
                    {
                        if (placed.Add(slot)) bindings.Remove(slot);
                        continue;
                    }
                    // An inherited interface reached only through another interface is not a reimplementation.
                    // A class override can still reach the original body via its class slot below.
                    if (!declared.Contains(application.Open) && inheritedInterfaces.Contains(application.Applied))
                        continue;
                    var expected = declaration.DecodeSignature(interfaceRaw, InheritedContext(interfaceReader, handle, declaration));
                    if (FindBody(i, expected, interfaceReader.GetString(declaration.Name),
                            searchBases: !inheritedInterfaces.Contains(application.Applied)) is { } body &&
                        placed.Add(slot))
                    {
                        if (exposed.Contains(application.Applied) && !application.Decoder.Attributes.IsDotKtAssembly)
                        {
                            bindings[slot] = (body, new(interfaceReader, handle, application.Decoder, application.Arguments));
                            // Only the class that introduces this applied interface may publish a source view.
                            // A descendant inherits it; the MethodDef owner does not gain an interface edge.
                            if (projectInheritedViews && i == 0 && body.Level >= 0 && body.Unique &&
                                (bases[body.Level].Reader.GetMethodDefinition(body.Method).Attributes & MethodAttributes.Abstract) == 0)
                            {
                                introducedClassSlots.Add(slot);
                                var parent = bases[body.Level];
                                bool finalClassImplementation =
                                    (parent.Reader.GetMethodDefinition(body.Method).Attributes & MethodAttributes.Final) != 0;
                                if (InheritedInterfaceCompletion(application, handle, parent,
                                    context, names, () => EffectiveParameters(body.Level, body.Method), finalClassImplementation)
                                    is { } completion)
                                    inheritedCompletions.Add(completion);
                            }
                        }
                        else
                            bindings.Remove(slot);
                    }
                }
            }
            // MethodImpl can also reimplement an inherited slot without a local InterfaceImpl row.
            foreach (var (open, applied) in explicitSlots)
                if (!applications.ContainsKey(open.Interface))
                    bindings.Remove(applied);
            inheritedInterfaces.UnionWith(applications.Values.Select(application => application.Applied));

            void VisitEdges(ResolvedTypeDefinition source, SignatureDecoder sourceDecoder, GenericContext sourceContext,
                ImmutableArray<KType> sourceArguments, ImmutableArray<string> openArguments,
                ImmutableArray<string> appliedArguments, Lazy<InheritedInterfaceApplication>? sourceView, bool direct = false)
            {
                var sourceReader = source.Reader;
                var openRaw = SlotIdentity(source.DefinitionPath, openArguments, exactAssemblyIdentity: true);
                var appliedRaw = SlotIdentity(source.DefinitionPath, appliedArguments, exactAssemblyIdentity: true);
                foreach (var row in sourceReader.GetTypeDefinition(source.Handle).GetInterfaceImplementations())
                {
                    var edge = sourceReader.GetInterfaceImplementation(row).Interface;
                    if (!_publicTypeCatalog.TryResolveDefinition(sourceReader, edge, out var target, source.DefinitionPath,
                            exactAssemblyIdentity: true)) continue;
                    var open = openRaw.BaseArguments(sourceReader, edge, sourceContext);
                    var key = InterfaceIdentity(target, open);
                    if (direct) declared.Add(key);
                    if (applications.ContainsKey(key)) continue;
                    var applied = appliedRaw.BaseArguments(sourceReader, edge, sourceContext);
                    var targetDecoder = DecoderFor(target.Reader, names, signatures, target.DefinitionPath)
                        .ForDeclaration(target.Handle);
                    var edgeType = sourceDecoder.DecodeEntity(edge, sourceContext, platform: false);
                    var type = SubstituteTypeParameters(edgeType, sourceArguments);
                    var targetArguments = type.Argument.Select(argument => argument.Type).ToImmutableArray();
                    // The borrowed view closes over the InterfaceImpl's own NRT (not the MethodDef's).
                    // Ordinary override reconciliation continues using the same projected supertype arguments.
                    var view = projectInheritedViews && i == 0 ? new Lazy<InheritedInterfaceApplication>(() =>
                    {
                        var parent = sourceView?.Value;
                        var projected = ProjectInheritedType(sourceReader, row, edgeType, source.Handle, sourceDecoder,
                            preserveDecodedNullable: true);
                        // The first edge is already in the declaring type's frame.
                        // Only an inherited edge has a parent application to substitute.
                        var application = parent is null ? projected : SubstituteTypeParameters(projected, parent.Arguments);
                        return new(SelectedMetadataTypeApplication(sourceReader, edge, target, parent?.NativeOwner.Args),
                            targetDecoder.DeclarationArguments(target.Handle, application));
                    }) : null;
                    applications.Add(key, new(target, targetDecoder, key, InterfaceIdentity(target, applied), open,
                        targetArguments, view));
                    VisitEdges(target, targetDecoder, new GenericContext(target.Handle, default, frame.TypeParameterIds),
                        targetArguments, open, applied, view);
                }
            }
        }
        return new(bindings.Values.ToLookup(binding => (binding.Body.Level, binding.Body.Method), binding => binding.Contract),
            bindings.Where(pair => pair.Value.Body.Level < 0 || introducedClassSlots.Contains(pair.Key))
                .Select(pair => pair.Key).ToHashSet(), inheritedCompletions);

        ValueParameter[] EffectiveParameters(int level, MethodDefinitionHandle body)
        {
            if (effectiveParameters.TryGetValue((level, body), out var parameters)) return parameters;
            return effectiveParameters[(level, body)] = EffectiveInheritedParameters(bases[level], body, names);
        }

        void VisitProjected(ProjectedInterfaceEdge application, SignatureDecoder decoder)
        {
            var definition = application.Definition;
            var owner = definition.Reader.GetTypeDefinition(definition.Handle);
            var frame = new GenericContext(definition.Handle, default, new Dictionary<GenericParameterHandle, int>());
            foreach (var (_, edge) in ProjectedPublicInterfaces(owner, names, decoder, frame,
                         hierarchy: decoder.Attributes.TypeFacts(definition.Handle)?.Hierarchy, application: application))
            {
                if (edge is null || !exposed.Add(InterfaceIdentity(edge.Definition, edge.Arguments))) continue;
                VisitProjected(edge, DecoderFor(edge.Definition.Reader, names, signatures, edge.Definition.DefinitionPath)
                    .ForDeclaration(edge.Definition.Handle));
            }
        }

        (int Level, MethodDefinitionHandle Method, bool Unique)? FindBody(int start, MethodSignature<string> expected, string name,
            bool searchBases)
        {
            // A newly introduced interface can bind an existing virtual on a base class without adding a MethodDef.
            ImmutableArray<string> arguments = [];
            for (int index = start; index < (searchBases ? classApplications.Count : start + 1); ++index)
            {
                var (definition, _, _, _) = classApplications[index];
                var reader = definition.Reader;
                var owner = reader.GetTypeDefinition(definition.Handle);
                var provider = SlotIdentity(definition.DefinitionPath, arguments, exactAssemblyIdentity: true);
                var indexByName = methods[index] ??= owner.GetMethods()
                    .Where(method => IsPublicInstanceVirtual(reader.GetMethodDefinition(method).Attributes))
                    .ToLookup(method => reader.GetString(reader.GetMethodDefinition(method).Name), StringComparer.Ordinal);
                MethodDefinitionHandle match = default;
                foreach (var candidate in indexByName[name])
                {
                    var method = reader.GetMethodDefinition(candidate);
                    if (!SameSignature(expected, method.DecodeSignature(provider, InheritedContext(reader, candidate, method))))
                        continue;
                    // Keep existing local/override reconciliation. A new inherited
                    // view cannot claim either of two coincident slots on a closed base.
                    if (!match.IsNil) return (index - 1, match, false);
                    if (start != 0 || index == 0) return (index - 1, candidate, true);
                    match = candidate;
                }
                if (!match.IsNil) return (index - 1, match, true);
                arguments = provider.BaseArguments(reader, owner.BaseType, context);
            }
            return null;
        }
    }

    private InheritedInterfaceView? InheritedInterfaceCompletion(InterfaceApplication application,
        MethodDefinitionHandle declarationHandle, OverrideBase parent,
        GenericContext context, NameTable names, Func<ValueParameter[]> effectiveParameters, bool finalClassImplementation)
    {
        var interfaceReader = application.Definition.Reader;
        var declaration = interfaceReader.GetMethodDefinition(declarationHandle);
        if ((declaration.Attributes & MethodAttributes.Abstract) == 0)
            return null;

        var valueOwnerParameters = ValueOwnerParameters(context);
        var declarationContext = InheritedContext(interfaceReader, declarationHandle, declaration);
        var declarationSig = declaration.DecodeProjectedSignature(application.Decoder,
            declarationContext);
        var name = interfaceReader.GetString(declaration.Name);
        var isOperator = false;
        if (InheritedAccessor(interfaceReader, declarationHandle) is { } accessor)
        {
            if (!IsIndexedAccessor(accessor.Kind, declarationSig.ParameterTypes.Length)) return null;
            var defaultName = DefaultIndexedMember(application.Definition);
            isOperator = defaultName is null || accessor.Name == defaultName;
            name = IndexedFunctionName(name, accessor.Kind == 2, isOperator);
        }
        else if ((declaration.Attributes & MethodAttributes.SpecialName) != 0)
            return null;
        var selected = application.InheritedView!.Value;
        var contract = InheritedParameters(interfaceReader, declarationHandle, declaration, declarationSig.ParameterTypes,
            names, application.Decoder, valueOwnerParameters: ValueOwnerParameters(declarationContext, interfaceReader));
        if (!effectiveParameters().Zip(contract, (actual, expected) =>
                ConflictingReferenceParameters(SubstituteTypeParameters(actual.Type, parent.Arguments),
                    SubstituteTypeParameters(expected.Type, selected.Arguments),
                    parent.Decoder, valueOwnerParameters)).Any(conflicts => conflicts))
            return null;

        var nativeOwner = selected.NativeOwner;
        return new(new(application.Definition, declarationHandle, name,
            selected.Arguments, application.Decoder, PropertyName: null, AccessorKind: 0, AssociationKey: null,
            AssemblySimpleName(interfaceReader) + ":" + MetadataTokens.GetRowNumber(declarationHandle)
                + ":" + TypeNode.ToJson(nativeOwner),
            IsAbstract: false, Depth: 0, IsExplicit: true, NativeOwner: nativeOwner), isOperator, finalClassImplementation);
    }

    private Dictionary<AppliedInterfaceSlot, AppliedInterfaceSlot> ExplicitSlots(MetadataReader reader,
        TypeDefinition definition, GenericContext context, string? path, RawSignatureTypeProvider sourceRaw,
        RawSignatureTypeProvider appliedRaw)
    {
        var result = new Dictionary<AppliedInterfaceSlot, AppliedInterfaceSlot>();
        foreach (var row in definition.GetMethodImplementations())
        {
            var declaration = reader.GetMethodImplementation(row).MethodDeclaration;
            if (declaration.Kind == HandleKind.MethodDefinition)
            {
                var method = (MethodDefinitionHandle)declaration;
                var owner = reader.GetMethodDefinition(method).GetDeclaringType();
                if ((reader.GetTypeDefinition(owner).Attributes & TypeAttributes.Interface) != 0)
                {
                    var slot = new AppliedInterfaceSlot(InterfaceIdentity(new(reader, owner, path), []), method);
                    result[slot] = slot;
                }
                continue;
            }
            if (declaration.Kind != HandleKind.MemberReference) continue;
            var reference = reader.GetMemberReference((MemberReferenceHandle)declaration);
            if (reference.GetKind() != MemberReferenceKind.Method ||
                !_publicTypeCatalog.TryResolveDefinition(reader, reference.Parent, out var target, path,
                    exactAssemblyIdentity: true)) continue;
            var type = target.Reader.GetTypeDefinition(target.Handle);
            if ((type.Attributes & TypeAttributes.Interface) == 0) continue;
            // A MemberRef signature uses the referenced declaration's generic positions, not the
            // arguments on its parent TypeSpec. Match it before identifying the constructed slot.
            var expected = reference.DecodeMethodSignature(sourceRaw, context);
            var targetRaw = SlotIdentity(target.DefinitionPath, exactAssemblyIdentity: true);
            var name = reader.GetString(reference.Name);
            foreach (var candidate in type.GetMethods())
            {
                var method = target.Reader.GetMethodDefinition(candidate);
                if (!target.Reader.StringComparer.Equals(method.Name, name) ||
                    !SameSignature(expected, method.DecodeSignature(targetRaw, InheritedContext(target.Reader, candidate, method))))
                    continue;
                var open = InterfaceIdentity(target, sourceRaw.BaseArguments(reader, reference.Parent, context));
                var applied = InterfaceIdentity(target, appliedRaw.BaseArguments(reader, reference.Parent, context));
                result[new(open, candidate)] = new(applied, candidate);
                break;
            }
        }
        return result;
    }
}
