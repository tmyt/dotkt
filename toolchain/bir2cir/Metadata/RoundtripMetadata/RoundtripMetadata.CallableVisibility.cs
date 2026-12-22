using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RoundtripMetadata
{
    // Compare after all physical moves and visibility widening. CLR family-or-
    // assembly members are projected as protected on the Kotlin surface.
    static string MemberVisibility(OptionalField<string> source, OptionalField<string> physical, string declared = null)
    {
        var projected = physical.OrDefault() switch {
            "private" => "private",
            "internal" => "internal",
            "protected" or "protectedInternal" => "protected",
            _ => "public",
        };
        return source.OrDefault() is { } visibility && visibility != (declared ?? projected) ? visibility : null;
    }

    static BirAttribute MemberAttribute(MemberMetadataTarget target, MemberMetadata value, int sourceArity = 0,
        MemberPhysicalFrame? physicalFrame = null, DefinitionOperands operands = null, TypeNode firProperty = null) => value.IsEmpty ? null :
        PlacementCarrier(MemberMetadataCodec.AttributeName, MemberMetadataCodec.Encode(value, target, sourceArity, physicalFrame, operands, firProperty));

    // Both binding codecs place their local definition rows in a final binary vector.
    static void LinkRows(BirAttribute binding, params string[] keys) => LinkRows(binding, keys, null);

    static void LinkRows(BirAttribute binding, string[] keys, DefinitionOperands operands)
    {
        var bytes = (BirOpaqueBytes)binding.Args.Value[1];
        var fixups = operands?.Fixups ?? [];
        for (int i = 0; i < keys.Length; ++i)
            fixups.Add((bytes.Bytes.Value.Length - sizeof(int) * (keys.Length - i), keys[i]));
        bytes.TokenKeys = fixups.Select(f => f.Key).ToArray();
        bytes.TokenOffsets = fixups.Select(f => f.Offset).ToArray();
    }

    // A linked MethodDef gets its source name, constructor kind and reified
    // positions from FIR. A lowered signature or extra witnesses are ABI facts.
    static DeclarationIdentityMetadata CallableDelta(DeclarationIdentityMetadata identity, IReadOnlySet<string> firLinks)
    {
        if (identity is not { PhysicalOnly: false }) return null;
        if (firLinks == null) return identity; // The stdlib has a separate declaration source.
        // Unlinked constructors have no source API. Saved bodies select the
        // exact MethodDef and do not need the primary/secondary distinction.
        var delta = firLinks.Contains(identity.Id) || identity.ConstructorPrimary.HasValue
            ? identity with { DistinctName = null, ConstructorPrimary = null, Reified = null }
            : identity;
        return delta == new DeclarationIdentityMetadata(identity.Id) ? null : delta;
    }

    static void FinalizeMethodMetadata(BirFunctionDeclaration method, BirTypeParameter[] ownerFrame, int physicalOwnerArity,
        DeclarationIdentityMetadata identity, bool runtimeMode, MemberPropertyAccessor accessor, string[] inherited = null,
        MethodRole role = MethodRole.Inherited, IReadOnlyDictionary<string, string> definitions = null,
        IReadOnlySet<string> firLinks = null)
    {
        if (!runtimeMode)
        {
            var callable = CallableDelta(identity, firLinks);
            var sourceTypes = firLinks is FirLinks links && identity is { PhysicalOnly: false } ? links.Types.GetValueOrDefault(identity.Id) : null;

            MemberOrigin origin = null;
            if (method.RoundtripMemberOrigin.OrDefault() is { } captured)
            {
                var name = captured.Name.OrDefault();
                var nativeName = name is null || name == method.Name.OrDefault();
                var useOwnName = !nativeName && identity is { PhysicalOnly: false } &&
                    name == method.RoundtripDeclarationIdentity.Value.DeclarationSourceName.OrDefault();
                origin = new MemberOrigin(captured.SourceDeclaration.OrDefault(), nativeName || useOwnName ? null : name, useOwnName);
            }

            MemberSuspendResult suspend = null;
            var flags = (MemberFlags)method.RoundtripMemberFlags.OrDefault();
            // A forwarding entry may be final in the CLI. Its source modality
            // belongs to the linked callable, not the generated method body.
            if (sourceTypes?.Modality == 1) flags &= ~MemberFlags.FacadeOpen;
            if (sourceTypes?.Modality == 2) flags &= ~MemberFlags.FacadeAbstract;
            // Only the lowering decision (the receiver is not a parameter
            // of this entry) is absent from the linked declaration.
            var extension = MemberExtension(method.RoundtripCompanionExtension);
            if (extension != null && sourceTypes?.Receiver is { } receiver &&
                extension.Kind == (sourceTypes.AccessorKind ?? "function") && extension.Name == sourceTypes.Name &&
                TypeNodeDataEquality.Equal(extension.Receiver, receiver))
            {
                flags |= MemberFlags.OmittedCompanionReceiver;
                extension = null;
            }
            if (method.SuspendResult.HasValue)
            {
                var result = method.SuspendResult.Value;
                // A closed result is self-contained. For type variables, only
                // the original occurrence in its original frame is comparable.
                bool open = false;
                BirGraphNameFields.VisitTypeNodes(result, node => open |= node is TypeNode.Tv);
                var sameFrame = !open || method.SlotSourceOrigin is { Slot.ParameterIndex: null, Declaration: { } occurrence } &&
                    occurrence.DeclarationId == identity?.Id &&
                    occurrence.Preserves(result, ownerFrame, method.TypeParams.OrEmpty());
                if (sameFrame && flags.HasFlag(MemberFlags.Suspend) && !flags.HasFlag(MemberFlags.NonPositionalSlots) &&
                    sourceTypes?.SuspendResult is { } firResult && TypeNodeDataEquality.Equal(result, firResult))
                    flags &= ~MemberFlags.Suspend;
                else
                    suspend = sameFrame && identity?.Signature is { } signature && TypeNodeDataEquality.Equal(result, signature.ReturnType)
                        ? new MemberSuspendResult.SourceReturn()
                        : new MemberSuspendResult.Literal(result);
            }

            var bounds = method.RoundtripMethodBounds.OrDefault()?.Bounds;
            if (callable?.Signature != null && sourceTypes != null)
            {
                callable = sourceTypes.Project(callable);
                // Sharing a Kotlin name with another declaration does not by
                // itself change the ABI. The exact token and its positional
                // slots already identify and describe this overload.
                if (callable.Projection.HasFlag(FirProjection.DirectSlots) && callable.SignatureOverrides == null &&
                    !identity.SignatureAllocated && identity.NullableFrame == null &&
                    identity.NullableWitness == null && identity.Reified == null && suspend == null)
                    callable = CallableDelta(identity with { Signature = null }, firLinks);
            }
            if (bounds is { Count: > 0 } && firLinks != null && !flags.HasFlag(MemberFlags.NonPositionalSlots))
            {
                if (sourceTypes?.Bounds != null) bounds = sourceTypes.BoundDeltas(bounds);
                else
                {
                    // Without FIR, both readers already use this GenericParam row.
                    // Keep projections and binder-dependent bounds explicit.
                    bounds = bounds.Where(pair => {
                        var index = identity?.NullableFrame?.SourcePosition(pair.Key) ?? pair.Key;
                        var row = method.TypeParams.Value[index].Constraints.OrEmpty();
                        return pair.Value.Any(t => t is not TypeNode.Fqn { Assembly: not null, Args: null }) ||
                            pair.Value.Length != row.Length || !pair.Value.Zip(row, TypeNodeDataEquality.Equal).All(equal => equal);
                    }).ToDictionary();
                }
            }
            var arity = identity?.NullableFrame?.SourceArity ?? method.TypeParams.OrEmpty().Length;
            // A link alone does not distinguish a callable from a physical helper.
            if (callable == null && identity is { PhysicalOnly: false } &&
                firLinks is FirLinks publication && !publication.Contains(identity.Id))
                publication.Supplemental.Add(identity.Id);
            var facts = new MemberMetadata(flags,
                MemberVisibility(method.RoundtripCallableVisibility, method.Vis, sourceTypes?.Visibility), origin,
                bounds is { Count: > 0 } ? bounds : null, suspend, Accessor: accessor?.Delta(sourceTypes),
                LateinitState: method.LateinitQuery.OrDefault(),
                CompanionExtension: extension,
                InnerFactory: method.ExistentialInnerConstructorFactory.OrDefault() is { } link
                    ? new(link.Inner.Value, link.Declaration.Value, link.TypeArgs.Value) : null,
                InvocationPlan: method.RoundtripInvocationPlan is { Publish: true } invocation ? invocation.Plan : null,
                Callable: callable);
            if (facts.InvocationPlan is MemberInvocationPlan.Method { Addresses.Length: > 0 } plan)
                MemberInvocationCodec.ValidateAddressOperands(plan, method.Params.OrEmpty().Select(p => p.Type.Value).ToArray());
            if (inherited != null && role is MethodRole.Inherited or MethodRole.InheritedProjection)
            {
                facts = facts with { Link = new(role, [], inherited), Origin = null };
                inherited = null;
            }
            else if (inherited != null)
                facts = facts with { Link = new(role, new byte[sizeof(int) * inherited.Length]), Origin = null };
            var operands = definitions == null || facts.IsEmpty ? null : new DefinitionOperands(definitions);
            var binding = MemberAttribute(MemberMetadataTarget.Method, facts, arity,
                new(method.TypeParams.OrEmpty().Length, method.Params.OrEmpty().Length, physicalOwnerArity, method.Static.OrDefault()), operands);
            if (inherited != null || operands?.Fixups.Count > 0) LinkRows(binding, inherited ?? [], operands);
            method.Attrs = Add(method.Attrs, binding);
        }
        method.RoundtripCallableVisibility = default;
        method.RoundtripMemberFlags = default;
        method.RoundtripMemberOrigin = default;
        method.RoundtripMethodBounds = default;
        method.LateinitQuery = default;
        method.ExtensionWrapper = default;
        method.RoundtripCompanionExtension = default;
        method.KotlinPropertyAccessorCarrier = default;
        method.SuspendResult = default;
        method.ExistentialInnerConstructorFactory = default;
        method.RoundtripInvocationPlan = null;
    }
}
