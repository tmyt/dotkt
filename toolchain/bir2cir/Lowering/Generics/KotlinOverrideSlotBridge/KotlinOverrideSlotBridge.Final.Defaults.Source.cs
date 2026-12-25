using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using Def = SupertypeGraph.Def;

static partial class KotlinOverrideSlotBridge
{
    // Local definition handles compare by occurrence; MemberRefNode compares
    // the exact external declaration, including its scoped application.
    readonly record struct DefaultForwarderKey(object Definition, TypeNode.Fqn Owner, bool Virtual, string Shape);

    static void RepairFinalSourceDefaults(Def definition, FinalSourceContext context)
    {
        if (context.Index.Declarations[definition.Name] is not BirClassDefinition declaration || !declaration.Methods.HasValue) return;
        var bridges = new Dictionary<DefaultForwarderKey,BirFunctionDeclaration>();
        var ordinal = 0;
        // The same scoped TypeSpec can be reached through a source edge and
        // through a reference assembly's physical hierarchy. Compare their
        // selected physical identities, not the spelling of the two edges.
        var reachable = SupertypeGraph.Reachable(definition,context.Index.Definitions,context.References)
            .Where(edge => edge.isInterface).Select(edge => edge.spec)
            .DistinctBy(spec => context.InterfaceApplicationKey(spec)).ToArray();
        var selectedInterfaceApplication = context.SelectedInheritedInterfaceApplication(definition);
        foreach (var fact in declaration.InheritedDefaultAccessors.OrEmpty())
            RepairProperty(fact);
        foreach (var fact in declaration.InheritedDefaultMethods.OrEmpty())
            RepairMethod(fact);

        void Add(string name,string accessor,TypeNode.Fqn callOwner,SelectedMethodHeader source,
            string association,IEnumerable<BirMethodImpl> descriptors,TypeNode[] sourceArguments,
            TypeNode[] descriptorArguments,bool virtualCall,MemberRefNode callReference=null)
            => AddFinalSourceDefaultBridge(definition,declaration,context,bridges,ref ordinal,name,accessor,
                callOwner,source,association,descriptors,sourceArguments,descriptorArguments,virtualCall,callReference);

        MemberRefNode ImportedBody(ReferencedMethodImpl slot, TypeNode[] arguments) =>
            ImportedDefaultBodyReference(context.References, context.LocalNames, slot.SourceDeclaration,
                arguments, context.ReferenceBuild);

        SelectedMethodHeader ImportedHeader(System.Reflection.MethodInfo method, MemberRefNode reference)
        {
            var arguments = ((TypeNode.Fqn)reference.DeclaringType).Args ?? [];
            var signatureOwner = context.ReferenceBuild ? method : context.References.EmittedMethodOf(method);
            TypeNode Close(TypeNode slot) => SupertypeGraph.SubstOwnerTvs(slot, arguments);
            return FinalMethodHeader(reference.Name, reference.ParameterTypes.Select(Close).ToArray(),
                Close(reference.ReturnType), reference.GenericArity, SubstituteParameters(
                    signatureOwner.GetGenericArguments().Select(context.References.SelectedNativeTypeParameter).ToArray(), arguments));
        }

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
            // The fact names its implementation by Kotlin declaration ID or imported MethodDef key.
            var selectedId = implementation.DeclarationId.OrDefault();
            var nativeMethodKey = implementation.NativeMethodKey.OrDefault();
            if (selectedId == null && nativeMethodKey == null)
                throw new InvalidOperationException($"bir2cir: inherited default '{implementationOwner.Name}.{implementation.Member.Value}' has no selected declaration");
            var candidates = reachable.Where(selectedOwner).ToArray();
            // A MethodDef is shared by all instantiations of its declaring interface.
            // Close the selected default in its own reached application, never in a sibling.
            var selectedApplications = DeclarationIdentityBinding.SelectedMethodApplications(
                fact.Overrides.OrEmpty(), "method", selectedId, nativeMethodKey).Where(selectedOwner).Distinct().ToArray();
            if (selectedApplications.Length > 0)
            {
                // A view may select several distinct slots. Only a single
                // selected application projecting to multiple slots is ambiguous.
                var reached = new HashSet<TypeNode.Fqn>();
                foreach (var application in selectedApplications)
                {
                    var matches = candidates.Where(spec => application == spec
                        || selectedInterfaceApplication(application, spec)).Take(2).ToArray();
                    if (matches.Length > 1)
                        throw new InvalidOperationException($"bir2cir: inherited default '{implementationOwner.Name}.{implementation.Member.Value}' has multiple declaring interface applications for one selected edge");
                    if (matches.Length == 1) reached.Add(matches[0]);
                }
                candidates = candidates.Where(reached.Contains).ToArray();
            }
            else if (candidates.Any(spec => spec.Args is { Length: > 0 }))
                throw new InvalidOperationException($"bir2cir: inherited default '{implementationOwner.Name}.{implementation.Member.Value}' has no selected interface application");
            foreach (var spec in candidates)
            {
                if (spec.DeclarationAssembly == null && context.Index.Definitions.TryGetValue(spec.Name,out var parent) && parent.Kind == "interface")
                {
                    var arguments = SupertypeGraph.EffectiveArgs(spec,parent.Arity);
                    if (arguments == null) continue;
                    var methods = context.Index.Declarations[parent.Name].Methods.OrEmpty();
                    var sources = context.Views.InheritedBodies(context.Views.Owner(parent), implementationOwner,
                        implementation.Member.Value, implementation.DeclarationId.OrDefault());
                    foreach (var chosen in sources)
                    {
                        var source = chosen.Source;
                        var slotParameters = source.Params.OrEmpty().Select(parameter =>
                            SupertypeGraph.SubstOwnerTvs(FunctionSignatureIdentity.SignatureType(parameter),arguments)).ToArray();
                        var result = SupertypeGraph.SubstOwnerTvs(source.Ret.OrDefault(),arguments);
                        Add(fact.Member.Value,null,spec,SelectedMethodHeader.FromSource(source),null,
                            new[] { SourceImplDescriptor(spec,context.PreferredName(source),arity,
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
                var semanticArguments = refs.SourceArgumentsOfPhysicalOwner(spec);
                ReferencedMethodDeclaration selected;
                var found = nativeMethodKey is { } key
                    ? refs.TrySelectedInheritedNativeDeclaration(spec,implementation.Member.Value,key,out selected)
                    : selectedId != null && spec.DeclarationAssembly != null
                    ? refs.TrySelectedInheritedKotlinDeclaration(spec,selectedId,out selected)
                    : selectedId != null && refs.HasDotKtOwner(spec)
                    ? refs.TrySelectedSourceOverrideDeclaration(spec,implementation.Member.Value,arity,
                        selectedArguments,SemanticMethodTypeParameters(implementation),semanticArguments,false,selectedId,out selected)
                    : refs.TrySelectedSourceMethodDeclaration(spec,selectedId,arity,
                        selectedArguments,SemanticMethodTypeParameters(implementation),semanticArguments,out selected);
                if (!found || selected.Return == null || selected.Parameters == null || selected.Parameters.Any(type => type == null)) continue;
                var owner = spec.DeclarationAssembly != null ? spec
                    : refs.PhysicalOwnerNode(spec);
                var native = selected.PhysicalDeclaration ?? selected.MethodDefinition;
                // The selected Kotlin default may not be a CLR interface slot
                // at all. In particular an aliased source interface can have
                // extra Kotlin members that its physical interface does not.
                if (native is { DeclaringType.IsInterface: true } && refs.ScopeDenotes(owner, native.DeclaringType)
                    && (context.ReferenceBuild ? native : refs.EmittedMethodOf(native, requireCounterpart: false))
                        is { IsStatic: false, IsVirtual: true, IsFinal: false })
                {
                    var reference = ClrMemberResolution.NativeInterfaceDeclarationReference(
                        refs, context.LocalNames, native, owner, context.ReferenceBuild);
                    var header = ImportedHeader(native, reference);
                    var exactSlot = SourceImplDescriptor(owner, reference.Name, reference.GenericArity,
                        header.Params.Value.Select(parameter => parameter.Type.Value).ToArray(),
                        header.Ret.Value, header.TypeParams.OrEmpty(), false);
                    exactSlot.SelectedReferenceMethod = native;
                    Add(fact.Member.Value, null, owner, header, null, [exactSlot], [], [], false, reference);
                }
                foreach (var slot in refs.ReferencedMethodImpls(selected))
                {
                    var reference = ImportedBody(slot, selectedArguments);
                    Add(fact.Member.Value,null,ClrMemberResolution.ExactDeclaringOwner(reference),
                        ImportedHeader(slot.SourceDeclaration, reference),null,
                        [ImportedMethodImplDescriptor(slot,slot.DeclarationOwner,slot.Parameters,slot.Return,slot.TypeParams)],
                        [],selectedArguments,true,reference);
                }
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
            foreach (var spec in reachable.Where(selectedOwner))
            {
                if (spec.DeclarationAssembly == null && context.Index.Definitions.TryGetValue(spec.Name,out var parent) && parent.Kind == "interface")
                {
                    var arguments = SupertypeGraph.EffectiveArgs(spec,parent.Arity);
                    if (arguments == null) continue;
                    var methods = context.Index.Declarations[parent.Name].Methods.OrEmpty();
                    var source = context.Views.InheritedBodies(context.Views.Owner(parent), implementationOwner,
                        implementation.Member.Value, selectedAccessorId).SingleOrDefault()?.Source;
                    if (source == null) continue;
                    var association = source.PropertyAssociation.OrDefault();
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
                    if (arity != 0) continue;
                    if (refs.SelectedNativeDefaultAccessor(spec,implementation.Member.Value,accessor,
                            implementation.NativeMethodKey.OrDefault(),fact.Overrides.OrEmpty(),selectedInterfaceApplication)
                        is not { } selection) continue;
                    var (contract, body) = selection;
                    var slotArgs = contract.Owner.Owner.Args ?? [];
                    var signature = ClrMemberReferences.MemberRefOf(refs,context.LocalNames,contract.Method,
                        MemberRefNode.Kinds.Method,contract.Owner.Definition,slotArgs);
                    var slotParameters = signature.ParameterTypes.Select(type => SupertypeGraph.SubstOwnerTvs(type,slotArgs)).ToArray();
                    var slotReturn = SupertypeGraph.SubstOwnerTvs(signature.ReturnType,slotArgs);
                    if (!body.Method.IsPublic)
                    {
                        if (HasFinalSourceCollision(definition,declaration,contract.Method.Name,arity,slotParameters,slotReturn,
                                context,includeNonVirtual:false))
                            throw UnrepresentableInheritedDefault(definition.Name,implementationOwner.Name,implementation.Member.Value,
                                accessor,$"the selected external body is not a public concrete MethodDef ({spec.Name}.{body.Method.Name})");
                        continue;
                    }
                    var bodyArgs = body.Owner.Owner.Args ?? [];
                    var exact = ClrMemberReferences.MemberRefOf(refs,context.LocalNames,body.Method,MemberRefNode.Kinds.Method,
                        body.Owner.Definition,bodyArgs);
                    var bodyParameters = exact.ParameterTypes.Select(type => SupertypeGraph.SubstOwnerTvs(type,bodyArgs)).ToArray();
                    var bodyReturn = SupertypeGraph.SubstOwnerTvs(exact.ReturnType,bodyArgs);
                    var exactDescriptor = SourceImplDescriptor(contract.Owner.Owner,contract.Method.Name,arity,slotParameters,slotReturn,null,false);
                    exactDescriptor.MemberRef = BirMemberReference.FromPhysical(signature);
                    Add(fact.PropertyName.Value,fact.PropertyAccessor.Value,(TypeNode.Fqn)exact.DeclaringType,
                        FinalMethodHeader(body.Method.Name,bodyParameters,bodyReturn,arity),
                        "inherited-default:"+fact.PropertyName.Value+":"+fact.PropertyAccessor.Value,[exactDescriptor],[],[],false,exact);
                    continue;
                }
                if (selectedAccessorId == null)
                    throw new InvalidOperationException($"bir2cir: inherited Kotlin default accessor '{implementationOwner.Name}.{implementation.Member.Value}' has no selected declaration");
                var referenced = refs.ReferencedPropertyMethodImpls(spec,selectedAccessorId,accessor,fact.Params.Value.Length,arity);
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
                if (!refs.TrySelectedNullableDeclaration(spec,selectedAccessorId,accessor,false,
                        fact.Params.Value.Length,arity,out var selectedAccessor)) continue;
                var selectedMethod = refs.IsAliasedOwner(spec)
                    ? refs.SelectAliasedPropertyOverride(spec,spec,selectedAccessor,out _,out _)
                    : refs.SelectedReferenceMethod(selectedAccessor);
                if (selectedMethod == null) continue;
                var kotlinArguments = spec.Args ?? [];
                var target = ClrMemberReferences.MemberRefOf(refs,context.LocalNames,selectedMethod,MemberRefNode.Kinds.Method,
                    selectedMethod.DeclaringType,kotlinArguments);
                var parameterTypes = target.ParameterTypes.Select(type => SupertypeGraph.SubstOwnerTvs(type,kotlinArguments)).ToArray();
                var returnType = SupertypeGraph.SubstOwnerTvs(target.ReturnType,kotlinArguments);
                var callOwner = (TypeNode.Fqn)refs.SelectedOwner(target);
                var isCallable = selectedMethod.IsPublic && !selectedMethod.IsAbstract;
                if (!HasFinalSourceCollision(definition,declaration,selectedMethod.Name,arity,parameterTypes,returnType,
                        context,isCallable)) continue;
                if (!isCallable) throw UnrepresentableInheritedDefault(definition.Name,implementationOwner.Name,
                    implementation.Member.Value,accessor,$"the selected external body is not a public concrete MethodDef ({callOwner.Name}.{selectedMethod.Name})");
                var descriptor = SourceImplDescriptor(callOwner,selectedMethod.Name,arity,parameterTypes,returnType,null,false);
                descriptor.MemberRef = BirMemberReference.FromPhysical(target);
                Add(fact.PropertyName.Value,fact.PropertyAccessor.Value,callOwner,
                    FinalMethodHeader(selectedMethod.Name,parameterTypes,returnType,arity),
                    selectedAccessor.PropertyAssociation ?? selectedAccessorId,
                    [descriptor],[],[],false,target);
            }
        }
    }

    // The body and the MethodImpl target are different declarations. Close the
    // body's own frame in the same image used for its forwarding signature.
    static MemberRefNode ImportedDefaultBodyReference(ReferenceMetadataIndex refs, IReadOnlySet<string> localNames,
        System.Reflection.MethodInfo method, TypeNode[] arguments, bool metadataBuild)
    {
        var declaring = ClrDeclarationMatching.SafeDef(method.DeclaringType);
        return metadataBuild
            ? ClrMemberReferences.MetadataDeclaration(refs, method,
                ReferenceMetadataIndex.ClrDefinitionType(declaring) with { Args = arguments })
            : ClrMemberReferences.MemberRefOf(refs, localNames, method,
                MemberRefNode.Kinds.Method, declaring, arguments);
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
        Dictionary<DefaultForwarderKey,BirFunctionDeclaration> bridges,ref int ordinal,string name,string accessor,TypeNode.Fqn callOwner,
        SelectedMethodHeader source,string association,IEnumerable<BirMethodImpl> descriptors,
        TypeNode[] sourceArguments,TypeNode[] descriptorArguments,bool virtualCall,MemberRefNode callReference)
    {
        if (!source.Params.HasValue || !source.Ret.HasValue) return;
        var sourceParameters = source.Params.Value.Select(parameter=>parameter.Type.OrDefault() is {} type
            ? SupertypeGraph.SubstOwnerTvs(SignatureValueTypes.Of(type),sourceArguments) : null).ToArray();
        if (sourceParameters.Any(type=>type==null)) return;
        var callSignature = source.Params.Value.Select(parameter=>SupertypeGraph.SubstOwnerTvs(
            FunctionSignatureIdentity.SignatureType(parameter.Type.Value,parameter.FunctionSignatureType.OrDefault()),sourceArguments)).ToArray();
        var result=SupertypeGraph.SubstOwnerTvs(source.Ret.Value,sourceArguments);
        var parameters=SubstituteParameters(source.TypeParams.OrDefault(),sourceArguments);
        var member=source.Source != null ? context.PreferredName(source.Source) : source.Name.OrDefault();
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
            var slotName=context.PreferredName(descriptor.LocalOverrideTarget,descriptor.Member.Value);
            if (!HasFinalSourceCollision(definition,declaration,slotName,descriptor.Arity.Value,slotParameters,slotReturn,context,true,
                    methodSignature:accessor==null)) continue;
            if (SupertypeGraph.SubstOwnerTvs(originalOwner,descriptorArguments) is not TypeNode.Fqn owner) continue;
            var slotTypeParameters=SubstituteParameters(descriptor.TypeParams.OrDefault(),descriptorArguments);
            var property=accessor is "get" or "set";
            var shape=(property ? "dim-property:" : "dim-method:")+SupertypeGraph.TypeKey(owner)+":"+name+":"+accessor+"#"
                +MethodTypeParameterShapeKey(slotTypeParameters,[])+":"+descriptor.Arity.Value+"("
                +string.Join(",",slotParameters.Select(SupertypeGraph.TypeKey))+")->"+SupertypeGraph.TypeKey(slotReturn);
            // A virtual call can redispatch to the colliding class member.
            var dispatch=virtualCall && !(property && HasFinalSourceCollision(definition,declaration,member,
                descriptor.Arity.Value,sourceParameters,result,context,true));
            var key=new DefaultForwarderKey((object)callReference ?? RuntimeMethodDefinitions.IdentityOf(source.Source),
                callOwner,dispatch,shape);
            if (!bridges.TryGetValue(key,out var bridge))
            {
                var header=source.Copy();
                header.Params=source.Params.Value.Select((parameter,index)=> {
                    var copy=parameter.Copy(); copy.Type=sourceParameters[index]; return copy;
                }).ToArray();
                header.Ret=result;
                if (parameters!=null) header.TypeParams=parameters;
                var forward = callReference != null ? new ForwardingTarget.Exact(callReference)
                    : ForwardingTarget.Local(callOwner,source.Source,member);
                bridge=BuildBridgeSource(declaration,header,forward,slotParameters,slotReturn,
                    $"dotkt${(property ? "$dimprop" : "$dimmethod")}${SafeName(name)}${ordinal++}",
                    context.IsValue,context.References,dispatch,physicalImplementation:true,
                    declarationSignature:callSignature);
                if (!property) RoundtripMetadata.AddSourceMethodIdentity(bridge,name);
                else KotlinPropertyAccessors.MarkExactInterfaceBridgeProperty(bridge,name,accessor,association);
                bridges[key]=bridge;
                context.Append(declaration,bridge);
            }
            var projected=SourceImplDescriptor(owner,slotName,descriptor.Arity.Value,
                slotParameters,slotReturn,slotTypeParameters,false);
            if (descriptor.MemberRef.HasValue) projected.MemberRef=(BirMemberReference)descriptor.MemberRef.Value.DeepClone();
            projected.LocalOverrideTarget = descriptor.LocalOverrideTarget;
            projected.LocalMethodDefinition = descriptor.LocalMethodDefinition;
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
                if (method.Static.OrDefault() || context.PreferredName(method)!=member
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
            if (context.Index.Definitions.TryGetLocalOwner(current,out var parent) && parent.Kind=="class")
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
