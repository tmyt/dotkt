using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using ForwardingTarget = KotlinOverrideSlotBridge.ForwardingTarget;

// Materialize a CLR interface slot when Kotlin satisfies it with a NON-VIRTUAL method inherited from a base class.
//
// Kotlin fake-override resolution accepts `class D : B(), I` when B has the matching public concrete function. CLR
// implicit interface implementation cannot bind I.M to an inherited non-virtual method, so D is unloadable unless it
// owns a virtual slot. kotc records the selected inherited implementation and override closure; bir2cir resolves that
// exact declaration in its constructed owner frame. ilemit then emits an ordinary CIR method and wires its declared override; it
// performs no fake-override inference.
//
// Exact formal signature, generic arity and return equality are mandatory. Ambiguity is skipped, never guessed. This is
// hierarchy-driven and contains no library/type/member special cases.
static partial class InheritedClassInterfaceBridge
{
    public static void MaterializeEarlyDeclarations(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs)
    {
        // Source-known suspend forwarders must exist before inline carriers, signature ownership and hot/cold
        // lowering snapshot declarations. Inherited generic bodies also need the
        // declaration's lexical frame to adapt a newly introduced interface slot.
        var defs = SupertypeGraph.CollectSource(roots);
        var sourceOrder = new InnerApplicationOrder(roots, refs);
        var declarations = new Dictionary<string, IBirTypeDeclaration>(StringComparer.Ordinal);
        foreach (var declaration in roots.SelectMany(root => root.Types.OrEmpty()))
            if (declaration.Name.OrDefault() is { } name) declarations[name] = declaration;
        foreach (var cls in defs.Values.Where(d => d.Kind == "class"))
        {
            if (declarations[cls.Name] is not BirClassDefinition { InheritedClassMethods.HasValue: true } owner) continue;
            HashSet<TypeNode.Fqn> declaredFaces = null;
            HashSet<BirInheritedClassMethod> consumedAwait = null;
            foreach (var fact in owner.InheritedClassMethods.Value)
            {
                bool suspend = fact.Mods.OrDefault()?.Suspend.OrDefault() == true;
                if (fact.InheritedImplementation.OrDefault() is not { } selected
                    || selected.Owner.OrDefault() is not TypeNode.Fqn selectedOwner
                    || selected.Member.OrDefault() is not { } member
                    || !fact.Params.HasValue || !fact.Overrides.HasValue)
                    throw new InvalidOperationException($"bir2cir: inherited class method fact on '{cls.Name}' has no selected implementation");
                if (!suspend && (cls.Interfaces.Length == 0 || selected.TypeParams.OrEmpty().Length == 0)) continue;
                var declarationId = selected.DeclarationId.OrDefault();
                var projectedAwait = selected.AwaitProtocol.HasValue;
                if (selected.AwaitProtocol.IsPresent != projectedAwait
                    || selected.AwaitResult.IsPresent != projectedAwait
                    || projectedAwait && (!suspend || declarationId != null || selected.NativeMethodKey.HasValue
                        || selectedOwner.Assembly == null || !selected.AwaitResult.HasValue))
                    throw new InvalidOperationException($"Invalid selected await projection on '{cls.Name}.{member}'");
                if (!projectedAwait && declarationId == null)
                {
                    if (suspend)
                        throw new InvalidOperationException($"Selected inherited suspend declaration '{selectedOwner.Name}.{member}' has no identity");
                    continue;
                }
                var overrides = fact.Overrides.Value;
                IBirTypeDeclaration localOwner = null;
                if (selectedOwner.DeclarationAssembly == null)
                    declarations.TryGetValue(selectedOwner.Name, out localOwner);
                var selectedType = selectedOwner.DeclarationAssembly != null ? refs?.FindSelectedType(selectedOwner) : null;
                bool ReachesSelectedOwner(TypeNode.Fqn reached)
                {
                    if (localOwner != null)
                        return reached.DeclarationAssembly == null && reached.Name == selectedOwner.Name;
                    // The implementation fact names a declaration, not its
                    // construction. Reachability supplies that declaring frame.
                    return selectedType != null && reached.DeclarationAssembly != null
                        && refs.FindSelectedType(reached) == selectedType;
                }
                // This body runs through nullable representation lowering. Its Kotlin
                // target must still have source arguments, even across a referenced
                // base edge whose CLR signature has extra representation arguments.
                // Native await targets already select a physical CLR application.
                var owners = SupertypeGraph.Reachable(cls, defs, refs, sourceFrames: !projectedAwait,
                        sourceOrder: projectedAwait ? null : sourceOrder, includeInterfaces: false)
                    .Where(edge => !edge.isInterface && ReachesSelectedOwner(edge.spec))
                    .Select(edge => edge.spec).Distinct().ToList();
                // A class reaches its selected implementation's declaring class exactly once along its base chain.
                if (owners.Count != 1)
                    throw new InvalidOperationException($"bir2cir: '{cls.Name}' reaches the selected implementation owner '{selectedOwner.Name}' {owners.Count} times");
                var interfaceEdges = overrides.Where(edge =>
                    edge.Owner.OrDefault() is TypeNode.Fqn type
                    && (type.DeclarationAssembly == null
                        ? defs.TryGetValue(type.Name, out var definition) && definition.Kind == "interface"
                        : refs?.IsInterfaceType(type) == true))
                    .ToList();
                if (projectedAwait)
                {
                    interfaceEdges.RemoveAll(edge => edge.AwaitBridge.OrDefault());
                    // The projection is consumed by its new body here, never
                    // by the late reader for existing inherited MethodDefs.
                    (consumedAwait ??= new(ReferenceEqualityComparer.Instance)).Add(fact);
                }
                if (interfaceEdges.Count == 0) continue;
                if (!suspend)
                {
                    declaredFaces ??= SupertypeGraph.Reachable(new SupertypeGraph.Def { Interfaces = cls.Interfaces }, defs, refs,
                            sourceFrames: true, sourceOrder: sourceOrder)
                        .Where(edge => edge.isInterface).Select(edge => edge.spec).ToHashSet();
                    // The selected edge must survive whether the interface later
                    // publishes an ordinary slot or a separate witness frame.
                    interfaceEdges.RemoveAll(edge => !edge.DeclarationId.HasValue
                        || !declaredFaces.Contains((TypeNode.Fqn)edge.Owner.Value));
                    if (interfaceEdges.Count == 0) continue;
                }
                var selectedSignature = selected.Sig.OrDefault()
                    ?? throw new InvalidOperationException("Selected inherited implementation has no signature");
                // The bridge is a new executable occurrence of the declaration profile.
                var copy = ExecutableLocalBindings.Instantiate(fact);
                var arguments = copy.Params.Value.Select(p => (IBirExpression)new BirLocal {
                    Binding = p.Binding,
                }).ToArray();
                BirCallInstance call;
                if (projectedAwait)
                {
                    // An await projection selects a protocol, not a Kotlin method.
                    call = new BirCallInstance {
                        Target = BirInstanceTarget.Await(owners[0], selected.AwaitProtocol, selected.AwaitResult), Virtual = true, ClrOwnerResolved = true,
                        Recv = new BirThis(), Method = member, Sig = selectedSignature.ToArray(),
                        Args = arguments, Ret = fact.Ret,
                    };
                }
                else
                {
                    ForwardingTarget target;
                    if (localOwner != null)
                    {
                        var method = localOwner.Methods.OrEmpty().SingleOrDefault(candidate =>
                            candidate.DeclarationId.OrDefault() == declarationId && !candidate.Static.OrDefault());
                        if (method?.Name.OrDefault() is not { } targetName)
                            throw new InvalidOperationException($"Selected local declaration '{declarationId}' is unresolved");
                        if (suspend && (method.Virtual.OrDefault() || method.Override.OrDefault())) continue;
                        target = ForwardingTarget.Local(owners[0], method, targetName);
                    }
                    else
                    {
                        if (suspend)
                        {
                            if (!refs.TrySelectedInheritedSuspendVirtual(owners[0], declarationId, out var virtualSlot))
                                throw new InvalidOperationException($"Selected referenced suspend declaration '{declarationId}' is unresolved");
                            if (virtualSlot) continue;
                        }
                        target = new ForwardingTarget.Kotlin(owners[0], member, declarationId);
                    }
                    call = target.Call(selectedSignature.ToArray(), arguments, fact.Ret.OrDefault(), dispatch: true);
                }
                call.DynRet = call.Sty = fact.Ret;
                if (suspend) call.SuspendCall = true;
                if (fact.TypeParams.OrEmpty().Length > 0)
                    call.TypeArgs = Enumerable.Range(0, fact.TypeParams.Value.Length)
                        .Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
                // An independent declaration occurrence retains every source fact
                // owned by the inherited-method profile; its implementation edge
                // is consumed rather than copied onto the generated declaration.
                var bridge = new BirFunctionDeclaration {
                    Name = fact.Member, Params = copy.Params, Ret = copy.Ret, Mods = copy.Mods,
                    PropertyName = copy.PropertyName, PropertyAccessor = copy.PropertyAccessor,
                    PropertyAssociation = copy.PropertyAssociation, TypeParams = copy.TypeParams,
                    RetSuspendFnTypePre = copy.RetSuspendFnTypePre,
                    MethodTypeParameterBoundsPre = copy.MethodTypeParameterBoundsPre,
                    // The inherited class method is the callee, not a slot
                    // overridden by this bridge (including both suspend entries).
                    SignatureOverrideDeclarations = DeclarationSignatureIdentity.OverrideIds(interfaceEdges),
                    Static = false, Override = false, Abstract = false, Virtual = true, Vis = "public",
                    Attrs = Array.Empty<BirAttribute>(),
                    Overrides = interfaceEdges.Select(edge => (BirOverride)edge.Rewrite(node => node)).ToArray(),
                    Body = new IBirStatement[] { new BirReturn {
                        Value = OptionalField<IBirExpression>.Of(MaterializedExecutable.ReturnedCall(call)),
                    } },
                };
                if (suspend) bridge.SuspendRet = copy.Ret;
                bridge.DeclarationId = projectedAwait
                    ? DeclarationIdentityBinding.InheritedAwaitProjectionId(cls.Name, interfaceEdges)
                    : DeclarationIdentityBinding.InheritedProjectionId(cls.Name, new[] { declarationId });
                bridge.DeclarationSourceName = bridge.Name;
                bridge.Generated = true;
                if (!suspend)
                {
                    bridge.MaterialFrameOrigin = declarationId;
                    bridge.LocalBodyEntry = new(bridge.DeclarationId.Value, null);
                }
                owner.Methods = owner.Methods.OrEmpty().Append(bridge).ToArray();
            }
            if (consumedAwait != null)
                owner.InheritedClassMethods = owner.InheritedClassMethods.Value.Where(fact => !consumedAwait.Contains(fact)).ToArray();
        }
    }

    static TypeNode[] EffectiveArgs(TypeNode.Fqn spec, int arity)
    {
        if (arity == 0) return Array.Empty<TypeNode>();
        return spec.Args is { } args && args.Length == arity ? args : null;
    }


}
