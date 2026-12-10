using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using Def = SupertypeGraph.Def;

static partial class KotlinOverrideSlotBridge
{
    static void RepairFinalSourceDefaults(Def definition, FinalSourceContext context)
    {
        if (context.Index.Declarations[definition.Name] is not BirClassDefinition declaration || !declaration.Methods.HasValue) return;
        var bridges = new Dictionary<string,BirFunctionDeclaration>(StringComparer.Ordinal);
        var ordinal = 0;
        var reachable = SupertypeGraph.Reachable(definition,context.Index.Definitions,context.References)
            .Where(edge => edge.isInterface).Select(edge => edge.spec).ToArray();
        foreach (var fact in declaration.InheritedDefaultAccessors.OrEmpty())
            RepairProperty(fact);
        foreach (var fact in declaration.InheritedDefaultMethods.OrEmpty())
            RepairMethod(fact);

        void Add(string name,string accessor,TypeNode.Fqn callOwner,SelectedMethodHeader source,
            string association,IEnumerable<BirMethodImpl> descriptors,TypeNode[] sourceArguments,
            TypeNode[] descriptorArguments,bool virtualCall,MemberRefNode callReference=null,string nativeMethodKey=null)
            => AddFinalSourceDefaultBridge(definition,declaration,context,bridges,ref ordinal,name,accessor,
                callOwner,source,association,descriptors,sourceArguments,descriptorArguments,virtualCall,callReference,nativeMethodKey);

        // The selected default body and the slot the bridge implements are different declarations.
        MemberRefNode ImportedBody(ReferencedMethodImpl slot, TypeNode[] arguments) =>
            ClrMemberReferences.MemberRefOf(context.References,context.LocalNames,slot.SourceDeclaration,
                MemberRefNode.Kinds.Method,slot.SourceDeclaration.DeclaringType,arguments);

        void RepairMethod(BirInheritedDefaultMethod fact)
        {
            var implementation = fact.Implementation.OrDefault();
            if (!fact.Member.HasValue || !fact.Params.HasValue || !fact.Ret.HasValue || implementation == null
                || implementation.Owner.OrDefault() is not TypeNode.Fqn implementationOwner
                || !implementation.Member.HasValue || implementation.Kind.OrDefault() != "method") return;
            var arity = implementation.Arity.HasValue ? implementation.Arity.Value : -1;
            var parameters = implementation.TypeParams.OrDefault();
            if (arity < 0 || (parameters?.Length ?? 0) != arity || fact.Params.Value.Any(type => type == null)) return;
            var selectedOwner = InheritedOwnerMatcher(implementationOwner, context.References);
            var identities = fact.Overrides.OrEmpty().Where(edge => edge.Owner.OrDefault() is TypeNode.Fqn owner
                    && selectedOwner(owner) && edge.Member.OrDefault() == implementation.Member.Value)
                .Select(edge => edge.DeclarationId.OrDefault()).Where(id => id != null).Distinct().ToArray();
            var selectedId = implementation.DeclarationId.OrDefault() ?? (identities.Length == 1 ? identities[0] : null);
            foreach (var spec in reachable.Where(selectedOwner)
                         .GroupBy(SupertypeGraph.TypeKey).Select(group => group.First()))
            {
                if (spec.DeclarationAssembly == null && context.Index.Definitions.TryGetValue(spec.Name,out var parent) && parent.Kind == "interface")
                {
                    var arguments = SupertypeGraph.EffectiveArgs(spec,parent.Arity);
                    if (arguments == null) continue;
                    var methods = context.Index.Declarations[parent.Name].Methods.OrEmpty();
                    var sources = methods.Where(method => !method.PhysicalSlotBridge.OrDefault()
                        && !KotlinPropertyAccessors.TryIdentity(method,out _,out _)
                        && (method.KotlinSourceMember.OrDefault() ?? method.Name.OrDefault()) == implementation.Member.Value
                        && method.TypeParams.OrEmpty().Length == arity
                        && SameSourceMethodTypeParameterShape(method.TypeParams.OrDefault(),parameters,arguments,arguments)
                        && (selectedId != null ? SourceDeclarationId(method.DeclarationId.OrDefault()) == SourceDeclarationId(selectedId)
                            : SignatureMatches(context.Views.Method(method),fact.Params.Value,fact.Ret.Value,arguments,context.References,context.IsValue))).ToArray();
                    if (sources.Length == 0 || sources.Length > 1 && sources.Any(method =>
                            !method.SuspendSourceParams.HasValue || !method.SuspendSourceRet.HasValue)) continue;
                    foreach (var source in sources)
                    {
                        var slotParameters = source.Params.OrEmpty().Select(parameter =>
                            SupertypeGraph.SubstOwnerTvs(FunctionSignatureIdentity.SignatureType(parameter),arguments)).ToArray();
                        var result = SupertypeGraph.SubstOwnerTvs(source.Ret.OrDefault(),arguments);
                        Add(fact.Member.Value,null,spec,SelectedMethodHeader.FromSource(source),null,
                            new[] { SourceImplDescriptor(spec,source.ExplicitClrName.OrDefault() ?? source.Name.OrDefault(),arity,
                                slotParameters,result,SubstituteParameters(source.TypeParams.OrDefault(),arguments),false,source.DeclarationId.OrDefault()) },arguments,[],false);
                        if (source.DeclarationId.HasValue)
                            foreach (var bridge in methods.Where(candidate => context.ExactSources.TryGetValue(candidate,out var identity)
                                         && identity == source.DeclarationId.Value && candidate.ClrInterfaceImpls.HasValue))
                                Add(fact.Member.Value,null,spec,SelectedMethodHeader.FromSource(source),null,
                                    bridge.ClrInterfaceImpls.Value,arguments,arguments,true);
                    }
                    continue;
                }
                var refs = context.References;
                var selectedArguments = spec.Args ?? [];
                var semanticArguments = refs.NullableTypeFrames.GetValueOrDefault(spec.Name)?.OrdinaryArguments(selectedArguments) ?? selectedArguments;
                ReferencedMethodDeclaration selected;
                var nativeMethodKey = implementation.NativeMethodKey.OrDefault();
                if (implementationOwner.Assembly != null && selectedId == null && nativeMethodKey == null)
                    throw new InvalidOperationException($"bir2cir: inherited CLR default '{implementationOwner.Name}.{implementation.Member.Value}' has no selected MethodDef");
                var found = nativeMethodKey is { } key
                    ? refs.TrySelectedInheritedNativeDeclaration(spec,implementation.Member.Value,key,out selected)
                    : selectedId != null && spec.DeclarationAssembly != null
                    ? refs.TrySelectedInheritedKotlinDeclaration(spec,selectedId,out selected)
                    : selectedId != null && refs.HasDotKtOwner(spec.Name)
                    ? refs.TrySelectedSourceOverrideDeclaration(spec,implementation.Member.Value,arity,fact.Params.Value,
                        selectedArguments,SemanticMethodTypeParameters(implementation),semanticArguments,false,out selected,
                        selectedDeclarationId:selectedId)
                    : refs.TrySelectedSourceMethodDeclaration(spec.Name,implementation.Member.Value,arity,fact.Params.Value,fact.Ret.Value,
                        selectedArguments,SemanticMethodTypeParameters(implementation),semanticArguments,out selected);
                if (!found || selected.Return == null || selected.Parameters == null || selected.Parameters.Any(type => type == null)) continue;
                var owner = spec.DeclarationAssembly != null ? spec
                    : new TypeNode.Fqn(refs.ExactReflectedOwner(spec.Name,spec.Args?.Length ?? 0),spec.Args);
                var native = selected.PhysicalDeclaration;
                // A callable DIM is not necessarily an overridable CLR slot.
                // A nonvirtual or final declaration cannot be captured by a
                // class member with the same physical signature.
                if (native is { IsVirtual: false } or { IsFinal: true }) continue;
                var nativeSignature = native == null ? null : ClrMemberResolution.NativeInterfaceDeclarationReference(
                    refs,context.LocalNames,native,owner,context.ReferenceBuild);
                var declaringArguments = (nativeSignature?.DeclaringType as TypeNode.Fqn)?.Args ?? selectedArguments;
                var physicalParameters = (nativeSignature?.ParameterTypes ?? selected.SignatureParameters)
                    .Select(type => SupertypeGraph.SubstOwnerTvs(type,declaringArguments)).ToArray();
                var physicalReturn = SupertypeGraph.SubstOwnerTvs(nativeSignature?.ReturnType ?? selected.PhysicalReturn,declaringArguments);
                var selectedParameters = SubstituteParameters(native == null ? selected.TypeParams
                    : native.GetGenericArguments().Select(refs.SelectedNativeTypeParameter).ToArray(),declaringArguments);
                var header = FinalMethodHeader(selected.PhysicalMember,physicalParameters,physicalReturn,arity,selectedParameters);
                var exactSlot = SourceImplDescriptor(owner,selected.PhysicalMember,arity,
                    physicalParameters,physicalReturn,selectedParameters,false);
                exactSlot.SelectedReferenceMethod = selected.PhysicalDeclaration;
                Add(fact.Member.Value,null,owner,header,null,[exactSlot],[],[],false,nativeMethodKey:nativeMethodKey);
                foreach (var slot in refs.ReferencedMethodImpls(spec,selected.DeclarationId))
                    Add(fact.Member.Value,null,owner,header,null,
                        [ImportedMethodImplDescriptor(slot,slot.DeclarationOwner,slot.Parameters,slot.Return,slot.TypeParams)],
                        [],selectedArguments,true,ImportedBody(slot,selectedArguments));
            }
        }

        void RepairProperty(BirInheritedDefaultAccessor fact)
        {
            var implementation = fact.Implementation.OrDefault();
            if (!fact.PropertyName.HasValue || fact.PropertyAccessor.OrDefault() is not ("get" or "set")
                || !fact.Params.HasValue || !fact.Ret.HasValue || implementation == null
                || implementation.Owner.OrDefault() is not TypeNode.Fqn implementationOwner || !implementation.Member.HasValue) return;
            var accessor = implementation.Kind.OrDefault() switch { "getter" => "get", "setter" => "set", _ => null };
            var arity = implementation.Arity.HasValue ? implementation.Arity.Value : -1;
            var parameters = implementation.TypeParams.OrDefault();
            if (accessor == null || arity < 0 || (parameters?.Length ?? 0) != arity || fact.Params.Value.Any(type => type == null)) return;
            var selectedOwner = InheritedOwnerMatcher(implementationOwner, context.References);
            var selectedAccessorId = implementation.DeclarationId.OrDefault();
            foreach (var spec in reachable.Where(selectedOwner)
                         .GroupBy(SupertypeGraph.TypeKey).Select(group => group.First()))
            {
                if (spec.DeclarationAssembly == null && context.Index.Definitions.TryGetValue(spec.Name,out var parent) && parent.Kind == "interface")
                {
                    var arguments = SupertypeGraph.EffectiveArgs(spec,parent.Arity);
                    if (arguments == null) continue;
                    var methods = context.Index.Declarations[parent.Name].Methods.OrEmpty();
                    var sources = methods.Where(method => !method.PhysicalSlotBridge.OrDefault()
                        && KotlinPropertyAccessors.TryIdentity(method,out var name,out var role)
                        && name == implementation.Member.Value && role == accessor && method.TypeParams.OrEmpty().Length == arity
                        && SameSourceMethodTypeParameterShape(method.TypeParams.OrDefault(),parameters,arguments,arguments)
                        && (selectedAccessorId != null ? method.DeclarationId.OrDefault() == selectedAccessorId
                            : SignatureMatches(context.Views.Method(method),fact.Params.Value,fact.Ret.Value,arguments,context.References,context.IsValue))).ToArray();
                    if (sources.Length != 1) continue;
                    var source = sources[0]; var association = source.PropertyAssociation.OrDefault();
                    foreach (var bridge in methods.Where(candidate => candidate.ClrInterfaceSlotBridge.OrDefault()
                                 && candidate.ClrInterfaceImpls.HasValue && KotlinPropertyAccessors.TryIdentity(candidate,out var name,out var role)
                                 && name == implementation.Member.Value && role == accessor
                                 && context.ExactSources.TryGetValue(candidate,out var selected) && selected == association))
                        Add(fact.PropertyName.Value,fact.PropertyAccessor.Value,spec,SelectedMethodHeader.FromSource(source),association,
                            bridge.ClrInterfaceImpls.Value,arguments,arguments,true);
                    continue;
                }
                var refs = context.References;
                if (implementationOwner.Assembly != null)
                {
                    // A reached CLR edge has a physical assembly even when it names a Kotlin declaration.
                    // The frontend's selected declaration owns the native/Kotlin distinction.
                    var native = refs.ResolveSelectedType(implementationOwner);
                    if (arity != 0) continue;
                    var method = refs.SelectNativePropertyOverride(native,spec,implementation.Member.Value,accessor,fact.Params.Value);
                    if (method is not { IsPublic: true, IsAbstract: false })
                    {
                        // The provider need not declare a public accessor of its own. The selected
                        // override edge names the contract; its MethodImpl on the provider names
                        // the body. Checking either by the body's physical spelling loses this slot.
                        var provider = refs.MetadataInterfaceRoot(native,spec.Args ?? []);
                        foreach (var edge in fact.Overrides.OrEmpty())
                        {
                            if (edge.Owner.OrDefault() is not TypeNode.Fqn { Assembly: not null } edgeOwner
                                || !edge.Member.HasValue || edge.Kind.OrDefault() != implementation.Kind.OrDefault()) continue;
                            var edgeDefinition = refs.ResolveSelectedType(edgeOwner);
                            foreach (var slotOwner in refs.MetadataInterfaceAncestors([provider])
                                         .Where(owner => owner.Definition == edgeDefinition))
                            {
                                var slotArgs = slotOwner.Owner.Args ?? [];
                                var constructedSlot = ReferenceMetadataIndex.ClrDefinitionType(edgeDefinition) with { Args = slotOwner.Owner.Args };
                                var slot = refs.SelectNativePropertyOverride(edgeDefinition,constructedSlot,
                                    edge.Member.Value,accessor,fact.Params.Value);
                                if (slot == null || refs.DeclaredNativeSlotBody(provider,new(slotOwner,slot))
                                    is not { Method: { IsPublic: false, IsAbstract: false } body }) continue;
                                var signature = ClrMemberReferences.MemberRefOf(refs,context.LocalNames,slot,
                                    MemberRefNode.Kinds.Method,edgeDefinition,slotArgs);
                                if (HasFinalSourceCollision(definition,declaration,slot.Name,arity,
                                    signature.ParameterTypes.Select(type=>SupertypeGraph.SubstOwnerTvs(type,slotArgs)).ToArray(),
                                    SupertypeGraph.SubstOwnerTvs(signature.ReturnType,slotArgs),context,includeNonVirtual:false))
                                    throw UnrepresentableInheritedDefault(definition.Name,implementationOwner.Name,implementation.Member.Value,
                                        accessor,$"the selected external body is not a public concrete MethodDef ({spec.Name}.{body.Name})");
                            }
                        }
                        continue;
                    }
                    var arguments = spec.Args ?? [];
                    var exact = ClrMemberReferences.MemberRefOf(refs,context.LocalNames,method,MemberRefNode.Kinds.Method,
                        native,arguments);
                    var slotParameters = exact.ParameterTypes.Select(type => SupertypeGraph.SubstOwnerTvs(type,arguments)).ToArray();
                    var slotReturn = SupertypeGraph.SubstOwnerTvs(exact.ReturnType,arguments);
                    var exactDescriptor = SourceImplDescriptor(spec,method.Name,arity,slotParameters,slotReturn,null,false);
                    exactDescriptor.MemberRef = BirMemberReference.FromPhysical(exact);
                    Add(fact.PropertyName.Value,fact.PropertyAccessor.Value,spec,FinalMethodHeader(method.Name,slotParameters,slotReturn,arity),
                        "inherited-default:"+fact.PropertyName.Value+":"+fact.PropertyAccessor.Value,new[] { exactDescriptor },[],[],false,exact);
                    continue;
                }
                var referenced = refs.ReferencedPropertyMethodImpls(spec,implementation.Member.Value,accessor,
                    fact.Params.Value.Length,arity,fact.Params.Value,spec.Args ?? [],selectedAccessorId);
                if (referenced.Count != 0)
                {
                    foreach (var selected in referenced)
                    {
                        var arguments = spec.Args ?? [];
                        var slotParameters = selected.Parameters.Select(type => SupertypeGraph.SubstOwnerTvs(
                            NullableGenericErasure.EraseNullableTv(type,context.IsValue),arguments)).ToArray();
                        var slotReturn = SupertypeGraph.SubstOwnerTvs(NullableGenericErasure.EraseNullableTv(selected.Return,context.IsValue),arguments);
                        if (SupertypeGraph.SubstOwnerTvs(selected.DeclarationOwner,arguments) is not TypeNode.Fqn descriptorOwner) continue;
                        Add(fact.PropertyName.Value,fact.PropertyAccessor.Value,spec,
                            FinalMethodHeader(selected.SourceDeclaration.Name,fact.Params.Value,fact.Ret.Value,arity,parameters),
                            "inherited-default:"+fact.PropertyName.Value+":"+fact.PropertyAccessor.Value,
                            [ImportedMethodImplDescriptor(selected,descriptorOwner,slotParameters,slotReturn,
                                SubstituteParameters(selected.TypeParams,arguments))],[],[],true,ImportedBody(selected,arguments));
                    }
                    continue;
                }
                if (selectedAccessorId != null)
                {
                    if (!refs.TrySelectedNullableDeclaration(spec,selectedAccessorId,accessor,false,
                            fact.Params.Value.Length,arity,out var selectedAccessor)) continue;
                    var selectedMethod = refs.IsAliasedOwner(spec)
                        ? refs.SelectAliasedPropertyOverride(spec,spec,selectedAccessor,out _,out _)
                        : refs.SelectedReferenceMethod(selectedAccessor);
                    if (selectedMethod == null) continue;
                    var arguments = spec.Args ?? [];
                    var exact = ClrMemberReferences.MemberRefOf(refs,context.LocalNames,selectedMethod,MemberRefNode.Kinds.Method,
                        selectedMethod.DeclaringType,arguments);
                    var parameterTypes = exact.ParameterTypes.Select(type => SupertypeGraph.SubstOwnerTvs(type,arguments)).ToArray();
                    var returnType = SupertypeGraph.SubstOwnerTvs(exact.ReturnType,arguments);
                    var callOwner = (TypeNode.Fqn)exact.DeclaringType;
                    var isCallable = selectedMethod.IsPublic && !selectedMethod.IsAbstract;
                    if (!HasFinalSourceCollision(definition,declaration,selectedMethod.Name,arity,parameterTypes,returnType,
                            context,isCallable)) continue;
                    if (!isCallable) throw UnrepresentableInheritedDefault(definition.Name,implementationOwner.Name,
                        implementation.Member.Value,accessor,$"the selected external body is not a public concrete MethodDef ({callOwner.Name}.{selectedMethod.Name})");
                    var exactDescriptor = SourceImplDescriptor(callOwner,selectedMethod.Name,arity,parameterTypes,returnType,null,false);
                    exactDescriptor.MemberRef = BirMemberReference.FromPhysical(exact);
                    Add(fact.PropertyName.Value,fact.PropertyAccessor.Value,callOwner,
                        FinalMethodHeader(selectedMethod.Name,parameterTypes,returnType,arity),
                        selectedAccessor.PropertyAssociation ?? selectedAccessorId,
                        [exactDescriptor],[],[],false,exact);
                    continue;
                }
                if (!refs.TryExternalPropertyAccessor(spec.Name,implementation.Member.Value,accessor,fact.Params.Value.Length,
                        arity,fact.Params.Value,spec.Args ?? [],out var physicalOwner,out _,out var physicalMember)) continue;
                var provisional = HasFinalSourceCollision(definition,declaration,physicalMember,arity,fact.Params.Value,fact.Ret.Value,
                    context,includeNonVirtual:false);
                if (!refs.TryNullableGenericPropertySlot(spec.Name,implementation.Member.Value,accessor,false,fact.Params.Value.Length,
                        arity,fact.Params.Value,spec.Args ?? [],out var result0,out var parameters0,out var refused,includeUnchanged:true)
                    || parameters0 == null || parameters0.Any(type => type == null) || refused?.Any(value => value) == true)
                {
                    if (provisional) throw UnrepresentableInheritedDefault(definition.Name,implementationOwner.Name,implementation.Member.Value,
                        accessor,"its exact CLR slot signature could not be resolved");
                    continue;
                }
                var arguments0 = spec.Args ?? [];
                var slotParameters0 = parameters0.Select(type => SupertypeGraph.SubstOwnerTvs(
                    NullableGenericErasure.EraseNullableTv(type,context.IsValue),arguments0)).ToArray();
                var slotReturn0 = result0 == null ? fact.Ret.Value : SupertypeGraph.SubstOwnerTvs(
                    NullableGenericErasure.EraseNullableTv(result0,context.IsValue),arguments0);
                var callable = refs.IsPublicConcreteInstanceMethod(physicalOwner,physicalMember,arity,slotParameters0,slotReturn0);
                if (!HasFinalSourceCollision(definition,declaration,physicalMember,arity,slotParameters0,slotReturn0,context,callable)) continue;
                if (!callable) throw UnrepresentableInheritedDefault(definition.Name,implementationOwner.Name,implementation.Member.Value,
                    accessor,$"the selected external body is not a public concrete MethodDef ({physicalOwner}.{physicalMember})");
                var descriptor = new TypeNode.Fqn(physicalOwner,spec.Args);
                Add(fact.PropertyName.Value,fact.PropertyAccessor.Value,descriptor,FinalMethodHeader(physicalMember,slotParameters0,slotReturn0,arity),
                    "inherited-default:"+fact.PropertyName.Value+":"+fact.PropertyAccessor.Value,
                    new[] { SourceImplDescriptor(descriptor,physicalMember,arity,slotParameters0,slotReturn0,null,false) },[],[],false);
            }
        }
    }

    internal static BirMethodImpl ImportedMethodImplDescriptor(ReferencedMethodImpl slot, TypeNode.Fqn owner,
        TypeNode[] parameters, TypeNode result, BirTypeParameter[] typeParameters) =>
        SourceImplDescriptor(owner, slot.DeclarationMember, slot.MethodArity, parameters, result, typeParameters, false)
            with { SelectedReferenceMethod = slot.Declaration };

    static SelectedMethodHeader FinalMethodHeader(string name,TypeNode[] parameters,TypeNode result,int arity,BirTypeParameter[] typeParameters=null)
        => new() {
            Name=name, Params=parameters.Select((type,index)=>new SelectedParameterHeader { Name="p"+index, Type=BirGraphValue.CopyType(type) }).ToArray(),
            Ret=BirGraphValue.CopyType(result), TypeParams=typeParameters != null
                ? typeParameters.Select(parameter=>(BirTypeParameter)parameter.DeepClone()).ToArray()
                : arity > 0 ? Enumerable.Range(0,arity).Select(index=>new BirTypeParameter { Name="T"+index }).ToArray() : default,
        };

    static void AddFinalSourceDefaultBridge(Def definition,IBirTypeDeclaration declaration,FinalSourceContext context,
        Dictionary<string,BirFunctionDeclaration> bridges,ref int ordinal,string name,string accessor,TypeNode.Fqn callOwner,
        SelectedMethodHeader source,string association,IEnumerable<BirMethodImpl> descriptors,
        TypeNode[] sourceArguments,TypeNode[] descriptorArguments,bool virtualCall,MemberRefNode callReference,string nativeMethodKey)
    {
        if (!source.Params.HasValue || !source.Ret.HasValue) return;
        var sourceParameters = source.Params.Value.Select(parameter=>parameter.Type.OrDefault() is {} type
            ? SupertypeGraph.SubstOwnerTvs(SignatureValueTypes.Of(type),sourceArguments) : null).ToArray();
        if (sourceParameters.Any(type=>type==null)) return;
        var callSignature = source.Params.Value.Select(parameter=>SupertypeGraph.SubstOwnerTvs(
            FunctionSignatureIdentity.SignatureType(parameter.Type.Value,parameter.FunctionSignatureType.OrDefault()),sourceArguments)).ToArray();
        var result=SupertypeGraph.SubstOwnerTvs(source.Ret.Value,sourceArguments);
        var parameters=SubstituteParameters(source.TypeParams.OrDefault(),sourceArguments);
        var member=source.ExplicitClrName.OrDefault() ?? source.Name.OrDefault();
        if (callOwner.DeclarationAssembly == null && context.Index.Declarations.TryGetValue(callOwner.Name,out var target)
            && !target.Methods.OrEmpty().Any(method=>ReferenceEquals(method,source.Source)))
            throw new InvalidOperationException($"bir2cir: inherited-default call target {callOwner.Name}.{member} is absent from its declaring type");
        foreach (var descriptor in descriptors)
        {
            if (descriptor.Owner.OrDefault() is not TypeNode.Fqn originalOwner || !descriptor.Member.HasValue
                || !descriptor.Params.HasValue || !descriptor.Ret.HasValue || !descriptor.Arity.HasValue || descriptor.Arity.Value<0) continue;
            var slotParameters=descriptor.Params.Value.Select(type=>type==null ? null : SupertypeGraph.SubstOwnerTvs(type,descriptorArguments)).ToArray();
            if (slotParameters.Any(type=>type==null)) continue;
            var slotReturn=SupertypeGraph.SubstOwnerTvs(descriptor.Ret.Value,descriptorArguments);
            if (!HasFinalSourceCollision(definition,declaration,descriptor.Member.Value,descriptor.Arity.Value,slotParameters,slotReturn,context,true,
                    methodSignature:accessor==null)) continue;
            if (SupertypeGraph.SubstOwnerTvs(originalOwner,descriptorArguments) is not TypeNode.Fqn owner) continue;
            var slotTypeParameters=SubstituteParameters(descriptor.TypeParams.OrDefault(),descriptorArguments);
            var property=accessor is "get" or "set";
            var key=(property ? "dim-property:" : "dim-method:")+SupertypeGraph.TypeKey(owner)+":"+name+":"+accessor+"#"
                +MethodTypeParameterShapeKey(slotTypeParameters,[])+":"+descriptor.Arity.Value+"("
                +string.Join(",",slotParameters.Select(SupertypeGraph.TypeKey))+")->"+SupertypeGraph.TypeKey(slotReturn);
            if (!bridges.TryGetValue(key,out var bridge))
            {
                var header=source.Copy();
                header.Params=source.Params.Value.Select((parameter,index)=> {
                    var copy=parameter.Copy(); copy.Type=sourceParameters[index]; return copy;
                }).ToArray();
                header.Ret=result;
                if (parameters!=null) header.TypeParams=parameters;
                // Calling the DIM virtually would redispatch to the unrelated class
                // member if its signature also captures the implementation's own slot.
                var dispatch=virtualCall && !(property && HasFinalSourceCollision(definition,declaration,member,
                    descriptor.Arity.Value,sourceParameters,result,context,true));
                bridge=BuildBridgeSource(declaration,header,slotParameters,slotReturn,
                    $"dotkt${(property ? "$dimprop" : "$dimmethod")}${SafeName(name)}${ordinal++}",
                    context.IsValue,context.References,callOwner,dispatch,member,physicalImplementation:true,
                    declarationSignature:callSignature,nativeReference:callReference,nativeMethodKey:nativeMethodKey);
                if (!property) RoundtripMetadata.AddSourceMethodIdentity(bridge,name);
                else KotlinPropertyAccessors.MarkExactInterfaceBridgeProperty(bridge,name,accessor,association);
                bridges[key]=bridge;
                context.Append(declaration,bridge);
            }
            var projected=SourceImplDescriptor(owner,descriptor.Member.Value,descriptor.Arity.Value,
                slotParameters,slotReturn,slotTypeParameters,false);
            if (descriptor.MemberRef.HasValue) projected.MemberRef=(BirMemberReference)descriptor.MemberRef.Value.DeepClone();
            projected.LocalOverrideTarget = descriptor.LocalOverrideTarget;
            projected.SelectedReferenceMethod=descriptor.SelectedReferenceMethod;
            context.Attach(declaration,bridge,projected,true);
        }
    }

    static bool HasFinalSourceCollision(Def definition,IBirTypeDeclaration declaration,string member,int arity,
        TypeNode[] parameters,TypeNode result,FinalSourceContext context,bool includeNonVirtual,bool methodSignature=false)
    {
        // CLR prefers an ordinary class method over a selected DIM. The exact MethodImpl repair
        // protects that default even when the colliding public method is inherited from a base.
        bool Collision(IBirTypeDeclaration owner,TypeNode[] arguments)
        {
            foreach (var method in owner.Methods.OrEmpty())
            {
                // Match ilemit's MethodAttributes.Virtual projection. A nonvirtual collision matters
                // only when the selected DIM is publicly callable, not beside a private-final body.
                // CLR method collisions are physical: a property accessor can
                // occupy the same name and signature as a normal method.
                if (method.Static.OrDefault() || method.Name.OrDefault()!=member
                    || method.Vis.OrDefault() is not (null or "public") || method.TypeParams.OrEmpty().Length!=arity
                    || !method.Params.HasValue || method.Params.Value.Length!=parameters.Length || !method.Ret.HasValue
                    || !includeNonVirtual && !(method.Override.OrDefault() || method.Virtual.OrDefault() || method.Abstract.OrDefault()
                        || method.ObjectOverride.OrDefault() || method.PendingOverrideOwner.HasValue)) continue;
                // Property accessor facts supply value parameters; method descriptors carry exact declaration signatures.
                var types=method.Params.Value.Select(parameter=>methodSignature
                    ? FunctionSignatureIdentity.SignatureType(parameter) : parameter.Type.OrDefault()).ToArray();
                if (types.All(type=>type!=null) && SamePhysicalSignature(types.Select(type=>SupertypeGraph.SubstOwnerTvs(type,arguments)).ToArray(),
                        SupertypeGraph.SubstOwnerTvs(method.Ret.Value,arguments),parameters,result,context.References,context.IsValue,context.HasClassifier)) return true;
            }
            return false;
        }
        if (Collision(declaration,ClassOwnArgs(definition))) return true;
        var current=definition.Base; var seen=new HashSet<string>(StringComparer.Ordinal);
        while (current!=null && seen.Add(SupertypeGraph.TypeKey(current)))
        {
            if (context.Index.Definitions.TryGetValue(current.Name,out var parent) && parent.Kind=="class")
            {
                var arguments=SupertypeGraph.EffectiveArgs(current,parent.Arity);
                if (arguments==null) return false;
                if (Collision(context.Index.Declarations[parent.Name],arguments)) return true;
                current=parent.Base==null ? null : SupertypeGraph.SubstOwnerTvs(parent.Base,arguments) as TypeNode.Fqn;
                continue;
            }
            foreach (var candidate in context.References.AccessibleDeclaredInstanceMethods(current,member,arity,methodSignature))
                if ((includeNonVirtual || candidate.IsVirtual) && SamePhysicalSignature(candidate.Parameters,candidate.Return,
                        parameters,result,context.References,context.IsValue,context.HasClassifier)) return true;
            var args=current.Args ?? [];
            current=context.References.ReferencedSupertypes(current).Where(edge=>!edge.isInterface)
                .Select(edge=>SupertypeGraph.SubstOwnerTvs(edge.spec,args) as TypeNode.Fqn).FirstOrDefault(type=>type!=null);
        }
        return false;
    }
}
