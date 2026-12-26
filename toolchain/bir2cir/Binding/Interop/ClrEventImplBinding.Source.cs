using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrEventImplBinding
{
    internal static BirFileDeclaration BindImplementations(BirFileDeclaration file,
        ReferenceMetadataIndex refs, LocalEvents locals)
    {
        locals.IndexSource(file);
        foreach (var owner in file.Types.OrEmpty()) BindType(owner, refs, locals);
        return file;
    }

    static BirFunctionDeclaration FindAccessor(IEnumerable<BirFunctionDeclaration> methods, string declarationId, string kind) =>
        methods.SingleOrDefault(method => method.Body.OrDefault() is [BirClrEventAccessor marker]
            && marker.EventDeclarationId.OrDefault() == declarationId && marker.Kind.OrDefault() == kind);

    static void BindType(IBirTypeDeclaration type, ReferenceMetadataIndex refs, LocalEvents locals)
    {
        var backings = type.ClrEvents.OrEmpty();
        var forwarders = type is BirClassDefinition cls ? cls.ClrEventForwarders.OrEmpty()
            : Array.Empty<BirClrEventForwarder>();
        if (backings.Length == 0 && forwarders.Length == 0) return;
        var methods = type.Methods.OrEmpty();
        var fields = type.Fields.OrEmpty().ToList();
        var declarations = new List<BirClrEventBacking>();
        foreach (var backing in backings)
        {
            var name = backing.Name.OrDefault();
            if (name == null) continue;
            var declarationId = backing.EventDeclarationId.Value;
            var isStatic = backing.Static.OrDefault();
            var add = FindAccessor(methods, declarationId, "add");
            var remove = FindAccessor(methods, declarationId, "remove");
            var raise = FindAccessor(methods, declarationId, "raise");
            if (add == null || remove == null || raise == null)
                throw new InvalidOperationException($"bir2cir: clrEvent '{name}' is missing a synthesized add/remove/raise accessor — kotc synthesis defect");
            var classOwner = backing.ClassOverrideOwner.OrDefault() as TypeNode.Fqn;
            var openEvent = backing.Modality.OrDefault() switch {
                "open" => true, "final" => false,
                _ => throw new InvalidOperationException($"bir2cir: clrEvent '{name}' has no concrete source modality"),
            };
            if (backing.PropertyAssociation.HasValue)
                foreach (var getter in methods.Where(method =>
                    method.PropertyAssociation.OrDefault() == backing.PropertyAssociation.Value
                    && method.PropertyAccessor.OrDefault() == "get"))
                    getter.ClrFinal = !openEvent && getter.Virtual.OrDefault();
            var nativeOverrides = SelectEventOverrides(add, refs);
            var baseSlot = SelectClassEventOverride(nativeOverrides);
            var baseArguments = baseSlot?.Declaring.Args ?? [];
            var (delegateType, invokeParameters, signature, nativeSignature) =
                ResolveImplementationDelegate(name, add, backing, baseSlot, nativeOverrides.FirstOrDefault(), refs, locals);
            if (backing.PolicyField.HasValue)
                RewritePolicy(type, fields, name, backing.PolicyField.Value, add, remove, raise,
                    delegateType, invokeParameters, refs);
            else
            {
                var fieldName = name + "$delegate";
                var storage = new BirFieldDeclaration { Name = fieldName, Type = Copy(delegateType),
                    Vis = "private", Static = isStatic };
                fields.Add(storage);
                RewriteFieldLike(add, "add", storage, delegateType);
                RewriteFieldLike(remove, "remove", storage, delegateType);
                RewriteRaise(raise, storage, delegateType, invokeParameters);
            }

            void Slot(BirFunctionDeclaration method, string role, MethodInfo externalSlot, bool reusesSlot, bool needsInterfaceSlot)
            {
                var isVirtual = !isStatic && (reusesSlot || openEvent || needsInterfaceSlot);
                method.Override = !isStatic && reusesSlot;
                method.Virtual = isVirtual;
                method.ClrFinal = isVirtual && !openEvent;
                if (externalSlot == null)
                {
                    // A local base accessor can be renamed independently of
                    // this implementation. ReuseSlot alone cannot name that
                    // declaration once their physical spellings differ.
                    if (backing.ClassOverrideEventDeclarationId.OrDefault() is { } baseEvent)
                        method.ClrBaseImpls = new[] { new BirMethodImpl {
                            Owner = Copy(classOwner), Member = method.Name, Arity = 0,
                            Params = method.Params.Value.Select(FunctionSignatureIdentity.SignatureType).Select(Copy).ToArray(),
                            Ret = Copy(method.Ret.Value), LocalOverrideTarget = EventAccessorIdentity(baseEvent, role),
                        } };
                    return;
                }
                var descriptor = EventSlotDescriptor(refs, externalSlot, baseArguments);
                var parameters = descriptor.Params.Value;
                for (var i = 0; i < parameters.Length; i++)
                {
                    method.Params.Value[i].Type = Copy(parameters[i]);
                    method.Params.Value[i].FunctionSignatureType = default;
                }
                method.ClrBaseImpls = new[] { descriptor };
            }
            MethodInfo Overridable(MethodInfo method) => baseSlot?.Event.DeclaringType?.IsInterface == false
                && method is { IsVirtual: true, IsFinal: false }
                && (method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly) ? method : null;
            var localBase = classOwner is { DeclarationAssembly: null } && baseSlot == null;
            if (localBase)
                foreach (var method in new[] { add, remove })
                {
                    var parameter = method.Params.Value[0];
                    parameter.FunctionSignatureType = default;
                    if (nativeSignature != null) parameter.Type = Copy(nativeSignature);
                    else if (signature != null) parameter.FunctionSignatureType = Copy(signature);
                }
            var baseAdd = Overridable(baseSlot?.Add);
            var baseRemove = Overridable(baseSlot?.Remove);
            var baseRaise = Overridable(baseSlot?.Event.GetRaiseMethod(true));
            Slot(add, "add", baseAdd, localBase || baseAdd != null, true);
            Slot(remove, "remove", baseRemove, localBase || baseRemove != null, true);
            Slot(raise, "raise", baseRaise, localBase || baseRaise != null, false);
            BindEventInterfaceSlots(add, remove, nativeOverrides, refs);
            PublishEventAccessor(add, declarationId, "add");
            PublishEventAccessor(remove, declarationId, "remove");
            // Physical-only identity is the same scalar event-accessor identity used by late subscriptions.
            var identity = PublishEventAccessor(raise, declarationId, "raise");
            declarations.Add(new BirClrEventBacking { K = "clrEventDecl", Name = name,
                DelegateType = Copy(delegateType), EventRaiseDeclarationId = identity, EventDeclarationId = declarationId,
                SelectedEventAccessors = new(RuntimeMethodDefinitions.IdentityOf(add), RuntimeMethodDefinitions.IdentityOf(remove),
                    RuntimeMethodDefinitions.IdentityOf(raise)) });
        }
        foreach (var forwarder in forwarders)
        {
            var name = forwarder.Name.OrDefault();
            if (name == null) continue;
            var declarationId = forwarder.EventDeclarationId.Value;
            var add = FindAccessor(methods, declarationId, "add");
            var remove = FindAccessor(methods, declarationId, "remove");
            if (add == null || remove == null)
                throw new InvalidOperationException($"bir2cir: delegated clrEvent '{name}' is missing a synthesized add/remove forwarder — kotc synthesis defect");
            var binding = forwarder.NativeEvent.OrDefault();
            var owner = forwarder.OwnerType.OrDefault();
            var declaring = binding == null ? null : ApplySelectedEventOwner(owner, binding);
            var nativeOverrides = SelectEventOverrides(add, refs);
            var delegateType = binding == null
                ? ResolveDelegate(name, nativeOverrides.FirstOrDefault(), add.Params.Value[0].Type.OrDefault(), refs).Delegate
                : SelectedEventHandlerType(refs, declaring, binding.AddKey.Value);
            RewriteForwarder(add, "add", forwarder, delegateType, declaring, binding?.AddKey ?? default);
            RewriteForwarder(remove, "remove", forwarder, delegateType, declaring, binding?.RemoveKey ?? default);
            BindEventInterfaceSlots(add, remove, nativeOverrides, refs);
            PublishEventAccessor(add, declarationId, "add");
            PublishEventAccessor(remove, declarationId, "remove");
            declarations.Add(new BirClrEventBacking { K = "clrEventDecl", Name = name, DelegateType = Copy(delegateType),
                EventDeclarationId = forwarder.EventDeclarationId,
                SelectedEventAccessors = new(RuntimeMethodDefinitions.IdentityOf(add), RuntimeMethodDefinitions.IdentityOf(remove), null) });
        }
        type.Fields = fields.ToArray();
        type.ClrEvents = declarations.ToArray();
        if (type is BirClassDefinition classType) classType.ClrEventForwarders = default;
    }

    static TypeNode Copy(TypeNode type) => BirGraphValue.CopyType(type);

    internal static string EventAccessorIdentity(string declarationId, string role) =>
        DeclarationIdentityCodec.EventAccessorId(declarationId, role);

    static string RaiseIdentity(string declarationId) => EventAccessorIdentity(declarationId, "raise");

    static BirMethodImpl EventSlotDescriptor(ReferenceMetadataIndex refs, MethodInfo slot, TypeNode[] arguments)
    {
        var reference = ClrMemberReferences.MemberRefOf(refs, null, slot, MemberRefNode.Kinds.Method,
            slot.DeclaringType, arguments);
        // Keep the exact MethodDef and let the owner application undergo the
        // same representation projection as the selected inheritance edge.
        var declaring = ClrMemberResolution.ExactDeclaringOwner(reference) with { Args = arguments.Length == 0 ? null : arguments };
        TypeNode Close(TypeNode type) => SupertypeGraph.SubstOwnerTvs(type, arguments);
        return new BirMethodImpl { Owner = declaring, Member = reference.Name, Arity = reference.GenericArity,
            Params = reference.ParameterTypes.Select(Close).ToArray(), Ret = Close(reference.ReturnType),
            SelectedReferenceMethod = slot };
    }

    static void BindEventInterfaceSlots(BirFunctionDeclaration add, BirFunctionDeclaration remove,
        SelectedEvent[] selected, ReferenceMetadataIndex refs)
    {
        // A class's hidden completion can carry an interface accessor as its
        // selected target. Overriding that class surface does not re-list the
        // interface; only an actual interface override edge may claim its slot.
        var interfaces = selected.Where(slot => !slot.IsClassOverride && slot.Add.DeclaringType.IsInterface)
            .DistinctBy(slot => (slot.Declaring, slot.Add, slot.Remove)).ToArray();
        if (interfaces.Length == 0) return;
        add.ClrInterfaceImpls = interfaces.Select(slot => EventSlotDescriptor(refs, slot.Add, slot.Declaring.Args ?? [])).ToArray();
        remove.ClrInterfaceImpls = interfaces.Select(slot => EventSlotDescriptor(refs, slot.Remove, slot.Declaring.Args ?? [])).ToArray();
    }

    static string PublishEventAccessor(BirFunctionDeclaration method, string declarationId, string role)
    {
        var id = EventAccessorIdentity(declarationId, role);
        RoundtripMetadata.PublishPhysicalDeclaration(method, id);
        if (role == "add") RuntimeMethodDefinitions.IdentityOf(method).EventDeclaration = declarationId;
        return id;
    }

    static (TypeNode Delegate, TypeNode[] Parameters, TypeNode Signature, TypeNode NativeSignature)
        ResolveImplementationDelegate(string name, BirFunctionDeclaration add, BirClrEventBacking backing,
            SelectedEvent baseEvent, SelectedEvent nativeDefault, ReferenceMetadataIndex refs, LocalEvents locals)
    {
        if (backing.ClassOverrideEventDeclarationId.OrDefault() is { } baseId)
        {
            if (backing.ClassOverrideOwner.OrDefault() is not TypeNode.Fqn { DeclarationAssembly: null } owner
                || !locals.TryGetSource(owner, baseId, out var declaration))
                throw new InvalidOperationException($"bir2cir: local class override '{name}' has no selected event recipe '{baseId}'");
            var inherited = SelectEventOverrides(declaration.Add, refs);
            var (type, parameters, signature, nativeSignature) = ResolveImplementationDelegate(
                declaration.Backing.Name.Value, declaration.Add, declaration.Backing,
                SelectClassEventOverride(inherited), inherited.FirstOrDefault(), refs, locals);
            var arguments = owner.Args ?? Array.Empty<TypeNode>();
            return (SupertypeGraph.SubstOwnerTvs(type, arguments),
                parameters.Select(parameter => SupertypeGraph.SubstOwnerTvs(parameter, arguments)).ToArray(),
                signature == null ? null : SupertypeGraph.SubstOwnerTvs(signature, arguments),
                nativeSignature == null ? null : SupertypeGraph.SubstOwnerTvs(nativeSignature, arguments));
        }
        var (delegateType, invokeParameters) = ResolveDelegate(name, baseEvent ?? nativeDefault,
            backing.HandlerType.OrDefault(), refs, policyArguments: backing.PolicyField.HasValue);
        if (baseEvent != null)
            return (delegateType, invokeParameters, null, SupertypeGraph.SubstOwnerTvs(
                refs.DeclarationSignatureSlot(baseEvent.Add.GetParameters().Single()), baseEvent.Declaring.Args ?? []));
        var parameter = add.Params.OrEmpty().FirstOrDefault();
        var discriminator = parameter?.FunctionSignatureType.OrDefault();
        if (discriminator == null && FunctionValueRepresentation.ContainsOrdinaryFunction(parameter?.Type.OrDefault()))
            discriminator = parameter.Type.Value;
        if (discriminator != null) discriminator = FunctionSignatureIdentity.DeclarationType(discriminator);
        return (delegateType, invokeParameters, discriminator, null);
    }

    static void RewriteFieldLike(BirFunctionDeclaration method, string kind, BirFieldDeclaration field, TypeNode delegateType)
    {
        if (method.Params.OrEmpty().FirstOrDefault() is { } parameter) parameter.Type = Copy(delegateType);
        method.Body = new IBirStatement[] { AccessorImpl(kind, field, delegateType, method.Static.OrDefault()) };
        method.SpecialName = true;
        method.Overrides = default;
    }

    static void RewriteRaise(BirFunctionDeclaration method, BirFieldDeclaration field, TypeNode delegateType, TypeNode[] invokeParameters)
    {
        method.Params = invokeParameters.Select((type, index) => new BirParameter { Name = "arg" + index, Type = Copy(type) }).ToArray();
        method.Body = new IBirStatement[] { AccessorImpl("raise", field, delegateType, method.Static.OrDefault()) };
        method.SpecialName = true;
        method.Overrides = default;
    }

    static BirEventAccessorBody AccessorImpl(string kind, BirFieldDeclaration field, TypeNode delegateType, bool isStatic) =>
        LocalFieldDefinitions.Select(new BirEventAccessorBody {
            Kind = kind, DelegateType = Copy(delegateType), Static = isStatic,
        }, field);

    static TypeNode SelectedEventHandlerType(ReferenceMetadataIndex refs, TypeNode.Fqn declaring, string key)
    {
        var (_, accessor) = ClrMemberResolution.SelectedEventAccessor(refs, declaring, false, key);
        return SupertypeGraph.SubstOwnerTvs(SignatureValueTypes.Of(
            refs.DeclarationSignatureSlot(accessor.GetParameters().Single())), declaring.Args ?? []);
    }

    static void RewriteForwarder(BirFunctionDeclaration method, string kind, BirClrEventForwarder forwarder, TypeNode delegateType,
        TypeNode.Fqn selectedOwner, OptionalField<string> key)
    {
        var parameter = method.Params.Value.Single();
        parameter.Type = Copy(delegateType);
        var owner = forwarder.OwnerType.OrDefault()
            ?? throw new InvalidOperationException("bir2cir: delegated clrEvent forwarder is missing its delegate owner type");
        var receiver = forwarder.Recv.OrDefault()
            ?? throw new InvalidOperationException("bir2cir: delegated clrEvent forwarder is missing its delegate receiver");
        var handler = new BirLocal { Binding = parameter.Binding, Sty = Copy(delegateType) };
        IBirExpression operation = kind == "add"
            ? new BirEventAdd { Type = Copy(owner), Event = forwarder.Name, Static = false,
                EventDeclarationId = forwarder.TargetEventDeclarationId,
                NativeMethodKey = key, NativeDeclaringOwner = selectedOwner == null ? default : Copy(selectedOwner),
                Recv = OptionalField<IBirExpression>.Of((IBirExpression)((BirGraphValue)receiver).DeepClone()),
                Handler = handler, HandlerExact = true }
            : new BirEventRemove { Type = Copy(owner), Event = forwarder.Name, Static = false,
                EventDeclarationId = forwarder.TargetEventDeclarationId,
                NativeMethodKey = key, NativeDeclaringOwner = selectedOwner == null ? default : Copy(selectedOwner),
                Recv = OptionalField<IBirExpression>.Of((IBirExpression)((BirGraphValue)receiver).DeepClone()),
                Handler = handler, HandlerExact = true };
        method.Body = new IBirStatement[] { new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(operation) } };
        method.SpecialName = true;
        method.Overrides = default;
    }

    static void RewritePolicy(IBirTypeDeclaration type, List<BirFieldDeclaration> fields, string eventName, string fieldName,
        BirFunctionDeclaration add, BirFunctionDeclaration remove, BirFunctionDeclaration raise,
        TypeNode delegateType, TypeNode[] invokeParameters, ReferenceMetadataIndex refs)
    {
        bool ObjectArgument(TypeNode argument) => argument switch {
            TypeNode.Nullable nullable => ObjectArgument(nullable.Of),
            TypeNode.Oblivious oblivious => ObjectArgument(oblivious.Of),
            TypeNode.Mod modified => ObjectArgument(modified.Of),
            TypeNode.ByRef or TypeNode.Ptr or TypeNode.FnPtr => false,
            TypeNode.Fqn named => !refs.IsByRefLikeFqn(named), _ => true,
        };
        for (var i = 0; i < invokeParameters.Length; i++)
            if (!ObjectArgument(invokeParameters[i]))
                throw new InvalidOperationException($"bir2cir: custom CLR event '{eventName}' parameter {i} "
                    + "cannot be represented in the ClrEventPolicy.invoke Any? argument array: "
                    + TypeNode.ToJson(invokeParameters[i]));
        var field = fields.Single(candidate => candidate.Name.OrDefault() == fieldName);
        var policyType = field.Type.OrDefault() ?? throw new InvalidOperationException("CLR event policy field has no type");
        var ownerArguments = TypeParameterFrame.Declarations(type)
            .Select((_, index) => (TypeNode)new TypeNode.Tv("type", index)).ToArray();
        var owner = new TypeNode.Fqn(type.Name.OrDefault(), ownerArguments.Length == 0 ? null : ownerArguments);
        var isStatic = add.Static.OrDefault();
        IBirExpression Receiver() => isStatic
            ? LocalFieldDefinitions.Select(new BirStaticFieldGet {
                OwnerType = Copy(owner), Name = field.Name, Sty = Copy(policyType) }, field)
            : LocalFieldDefinitions.Select(new BirFieldGet {
                OwnerType = Copy(owner), Name = field.Name, Sty = Copy(policyType),
                Recv = new BirThis { Sty = Copy(owner) } }, field);
        BirCallInstance Call(string name, TypeNode parameter, IBirExpression argument)
        {
            var declaration = refs.AuthoredKotlinHelper("kotlin.clr.ClrEventPolicy", name, 0, new[] { parameter }, isStatic: false);
            var target = new SelectedKotlinInstance(policyType, declaration.DeclarationId, name);
            return target.Call(OptionalField<IBirExpression>.Of(Receiver()), [Copy(parameter)], [argument],
                new TypeNode.Fqn("kotlin.Unit")) with { Sty = new TypeNode.Fqn("kotlin.Unit") };
        }
        void Accessor(BirFunctionDeclaration method, string name)
        {
            var parameter = method.Params.Value[0];
            parameter.Type = Copy(delegateType);
            method.Body = new IBirStatement[] { new BirExpressionStatement { Expr = Call(name,
                new TypeNode.Tv("type", 0), new BirLocal { Binding = parameter.Binding, Sty = Copy(delegateType) }) } };
            method.SpecialName = true;
            method.Overrides = default;
        }
        Accessor(add, "addHandler");
        Accessor(remove, "removeHandler");
        raise.Params = invokeParameters.Select((parameter, index) => new BirParameter { Name = "arg" + index, Type = Copy(parameter) }).ToArray();
        var arguments = raise.Params.Value.Select(parameter => (IBirExpression)new BirLocal {
            Binding = parameter.Binding, Sty = Copy(parameter.Type.Value),
        }).ToArray();
        var element = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any"));
        var arrayType = new TypeNode.Array(element);
        raise.Body = new IBirStatement[] { new BirExpressionStatement { Expr = Call("invoke", arrayType,
            new BirNewArray { Elem = Copy(element), Elems = arguments, Sty = Copy(arrayType) }) } };
        raise.SpecialName = true;
        raise.Overrides = default;
    }
}
