using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using AccessorKind = TargetRuntimeCapabilities.AccessorKind;

static partial class UnsafeAccessorLowering
{
    static BirParameter SourceParameter(string name, TypeNode type) => new() { Name = name, Type = CopySourceType(type) ?? new TypeNode.Fqn("kotlin.Any") };
    static BirLocal SourceLocal(BirParameter parameter) => new() { Binding = parameter.Binding };
    static BirTypeParameter[] CopySourceParameters(BirTypeParameter[] parameters, string prefix = null,
        TypeNode[] ownerArgs = null)
    {
        if (parameters == null) return null;
        return parameters.Select((parameter, index) => {
            var copy = (BirTypeParameter)parameter.DeepClone();
            if (prefix != null) copy.Name = prefix + index;
            if (ownerArgs != null) copy.RewriteTypeFieldsInPlace(type => SubstituteOwnerSlots(type, ownerArgs));
            return copy;
        }).ToArray();
    }
    static IBirStatement[] SourceReturningBody(IBirExpression expression, TypeNode type, bool unitIsValue = false)
        => SignatureValueTypes.IsVoid(type) || !unitIsValue && SignatureValueTypes.IsUnitOrVoid(type)
            ? new IBirStatement[] { new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(expression) }, new BirReturn() }
            : new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(expression) } };

    static BirFunctionDeclaration SourceAccessorDeclaration(string name, TypeNode result,
        BirParameter[] parameters, AccessorKind kind, string target, ReferenceMetadataIndex refs)
    {
        // The runtime-floor policy is independent of this encoding. Selecting an alternative
        // for unavailable generic support requires a legal bridge, not a different attribute.
        var encoding = refs.RuntimeCapabilities.UnsafeAccessor(kind, named: target != null)
            ?? throw new InvalidOperationException($"bir2cir: target references do not supply the UnsafeAccessor {kind} encoding"
                + (target == null ? "" : $" for '{target}'"));
        var ctor = encoding.Constructor;
        var attribute = new BirAttribute {
            Attr = encoding.Attribute, AttrExternal = true, AttrAssembly = ctor.Assembly,
            ArgTypes = ctor.ParameterTypes.ToArray(), MemberRef = BirMemberReference.FromPhysical(ctor),
            Args = new IBirAttributeValue[] { new BirAttributeLiteral { Type = ctor.ParameterTypes[0],
                Value = new BirLiteral.IntegerLiteral((int)kind) } },
        };
        if (target != null) attribute.NamedArgs = new[] { new BirAttributeNamedArgument {
            Kind = "property", Name = TargetRuntimeCapabilities.NameProperty, Type = encoding.NameType,
            Value = OptionalField<IBirAttributeValue>.Of(new BirAttributeLiteral {
                Type = encoding.NameType, Value = new BirLiteral.TextLiteral(target) }),
        } };
        return new() { Name = name, Generated = true, Static = true, Extern = true,
            Override = false, Virtual = false, Abstract = false, Vis = "private",
            Params = parameters, Ret = CopySourceType(result) ?? new TypeNode.Fqn("kotlin.Unit"), Attrs = new[] { attribute } };
    }
    static void StampSourceNullableOwnership(BirFunctionDeclaration method, TypeNode nullableReturn, bool known)
    {
        if (nullableReturn != null) method.NullableGenericRet = CopySourceType(nullableReturn);
        if (known) method.NullableErasureOwnershipKnown = true;
    }
    static SourceAccessor EnsureSourceAccessor(SourceHost caller, SourceAccessContext context, string key,
        string targetName, AccessorKind kind, TypeNode.Fqn owner, BirTypeParameter[] ownerParameters,
        BirTypeParameter[] methodParameters, TypeNode result, TypeNode[] signature, bool includeTarget,
        string targetDeclarationId = null, TypeNode nullableReturn = null, bool ownershipKnown = false,
        bool shareGenericEntry = false, bool localTarget = false, MethodDefinitionIdentity targetDefinition = null)
    {
        var cacheKey = (key, targetDefinition);
        if (context.Accessors.TryGetValue(cacheKey, out var existing)) return existing;
        var ownerCount = ownerParameters?.Length ?? 0;
        if (!localTarget && (ownerCount != 0 || methodParameters is { Length: > 0 }))
            context.CheckAccessor(caller, owner, kind, targetName != null);
        if (ownerCount != (owner.Args?.Length ?? 0))
            throw new InvalidOperationException($"UnsafeAccessor owner generic frame does not match its construction: {owner.Name} has " +
                $"{ownerCount} declaration parameters and {owner.Args?.Length ?? 0} constructed arguments ({key})");
        var parameters = new List<BirParameter>();
        if (includeTarget) parameters.Add(SourceParameter("target", OpenSourceOwner(owner, ownerCount)));
        parameters.AddRange(signature.Select((type, index) => SourceParameter("arg" + index, type)));
        var methodFrame = CopySourceParameters(methodParameters, "__method");
        var accessorName = AccessorName(targetName);
        var identity = DeclarationIdentityBinding.PhysicalOnlyId(caller.Name, "unsafe-accessor:" + accessorName);
        var accessor = SourceAccessorDeclaration(accessorName, result, parameters.ToArray(), kind, targetName, context.References);
        accessor.DeclarationId = identity;
        if (kind is AccessorKind.Method or AccessorKind.StaticMethod && methodFrame is { Length: > 0 } && targetDeclarationId != null)
            accessor.ProjectedAccessBinding = (identity, targetDeclarationId, !localTarget);
        if (targetDeclarationId != null && localTarget)
        {
            if (kind == AccessorKind.Constructor) accessor.UnsafeSignatureTargetDeclarationId = targetDeclarationId;
            else accessor.UnsafeTargetDeclarationId = targetDeclarationId;
        }
        if (methodFrame != null) accessor.TypeParams = CopySourceParameters(methodFrame);
        var declarationSignature = parameters.Select(p => CopySourceType(p.Type.Value)).ToArray();
        SourceAccessor definition;
        var callerIsGeneric = caller.Type != null && TypeParameterFrame.Count(caller.Type) != 0;
        // A generic enclosing TypeDef alone requires generic UnsafeAccessor support, even when
        // the selected target has no type parameters. Give that accessor a nongeneric holder.
        var separateHost = methodFrame is { Length: > 0 }
            ? shareGenericEntry || callerIsGeneric
            : ownerCount == 0 && callerIsGeneric &&
                !context.References.RuntimeCapabilities.SupportsGenericUnsafeAccessor(kind, named: targetName != null);
        if (ownerCount == 0 && !separateHost)
        {
            StampSourceNullableOwnership(accessor, nullableReturn, ownershipKnown);
            caller.Append(accessor, context.Transitions);
            definition = new(accessorName, null, declarationSignature, 0, methodFrame?.Length ?? 0, identity);
        }
        else
        {
            // TYPE variables stay on a physical holder, never on the accessor
            // method: UnsafeAccessor matches the exact target declaration frame.
            var holderParent = SourceAccessorHolderParent(context, owner with { Args = null }, result, declarationSignature,
                ownerParameters, methodParameters);
            string holderName;
            do { holderName = "dotkt$unsafe$holder$" + System.Threading.Interlocked.Increment(ref _counter); }
            while (context.Hosts.ContainsKey(holderName));
            var holderFrame = CopySourceParameters(ownerParameters, "__owner") ?? [];
            var entryName = accessorName + "$invoke";
            var wrapperIdentity = DeclarationIdentityBinding.PhysicalOnlyId(caller.Name, "unsafe-wrapper:" + accessorName);
            var holderSelf = (TypeNode.Fqn)OpenSourceOwner(new TypeNode.Fqn(holderName), ownerCount);
            var wrapperParameters = parameters.Select(ExecutableLocalBindings.Instantiate).ToArray();
            var call = new BirCallStatic {
                Target = BirStaticTarget.Kotlin(identity, owner: CopySourceType(holderSelf), ownerType: CopySourceType(holderSelf)),
                Method = accessorName,
                Sig = CopySourceTypes(declarationSignature),
                Args = wrapperParameters.Select(p => (IBirExpression)SourceLocal(p)).ToArray(), Ret = CopySourceType(result),
            };
            if (methodFrame is { Length: > 0 }) call.TypeArgs = Enumerable.Range(0, methodFrame.Length)
                .Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
            var wrapper = new BirFunctionDeclaration {
                Name = entryName, Generated = true, Static = true, Override = false, Virtual = false,
                Abstract = false, Vis = "internal", DeclarationId = wrapperIdentity,
                Params = wrapperParameters, Ret = CopySourceType(result),
                Body = SourceReturningBody(call, result), Attrs = Array.Empty<BirAttribute>(),
            };
            if (targetDeclarationId != null && localTarget) wrapper.UnsafeSignatureTargetDeclarationId = targetDeclarationId;
            if (accessor.ProjectedAccessBinding != null) wrapper.ProjectedAccessBinding = (wrapperIdentity, targetDeclarationId, !localTarget);
            if (methodFrame != null) wrapper.TypeParams = CopySourceParameters(methodFrame);
            StampSourceNullableOwnership(wrapper, nullableReturn, ownershipKnown);
            var holder = new BirClassDefinition {
                Name = holderName, Kind = "class", Generated = true, Vis = "internal", TypeParams = holderFrame,
                NestedIn = holderParent == null ? default : OptionalField<string>.Of(holderParent),
                Base = OptionalField<TypeNode>.Null, Interfaces = Array.Empty<TypeNode>(), Fields = Array.Empty<BirFieldDeclaration>(),
                Ctors = Array.Empty<BirConstructor>(), Methods = new[] { accessor, wrapper },
                Properties = Array.Empty<BirPropertyDeclaration>(), Attrs = Array.Empty<BirAttribute>(),
            };
            caller.File.Types = caller.File.Types.OrEmpty().Append(holder).ToArray();
            context.Transitions.PublishTypes(caller.File, new IBirTypeDeclaration[] { holder });
            context.Holders.Add(holderName);
            definition = new(entryName, holderName, declarationSignature, ownerCount, methodFrame?.Length ?? 0, wrapperIdentity);
        }
        context.Accessors.Add(cacheKey, definition);
        return definition;
    }

    static string SourceAccessorHolderParent(SourceAccessContext context, TypeNode owner, TypeNode result, TypeNode[] parameters,
        BirTypeParameter[] ownerFrame, BirTypeParameter[] methodFrame)
    {
        IBirTypeDeclaration Resolve(string name) => context.Hosts.GetValueOrDefault(name)?.Type;
        var scopes = new HashSet<string>(StringComparer.Ordinal);
        void Add(TypeNode type) => BirGraphNameFields.VisitTypeNodes(type, item => {
            if (item is TypeNode.Fqn { DeclarationAssembly: null } local && Resolve(local.Name) is { } declaration
                && LocalTypeAccessPlacement.RequiredScope(declaration, Resolve) is { } scope)
                scopes.Add(scope);
        });
        Add(owner);
        Add(result);
        foreach (var parameter in parameters) Add(parameter);
        foreach (var generic in (ownerFrame ?? []).Concat(methodFrame ?? []))
            foreach (var constraint in generic.Constraints.OrEmpty())
                Add(constraint);
        if (scopes.Count == 0) return null;
        return scopes.SingleOrDefault(candidate => scopes.All(scope => SourcePrivateAccess(candidate, scope, context.Hosts)))
            ?? throw new InvalidOperationException("UnsafeAccessor holder signature has no common CLR access scope");
    }

    static BirCallStatic SourceAccessorCall(SourceHost caller, SourceAccessor definition, TypeNode.Fqn target,
        IBirExpression[] arguments, TypeNode result)
    {
        var owner = SourceCallOwner(caller, definition, target);
        return new() { Target = BirStaticTarget.Kotlin(definition.Identity, owner: CopySourceType(owner), ownerType: CopySourceType(owner)),
        Method = definition.EntryName,
            Sig = CopySourceTypes(definition.Signature), Args = arguments,
            Ret = CopySourceType(result) };
    }
}
