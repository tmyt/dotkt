using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    internal enum ProtectedStorageOperation { Get, Set, Address }
    internal sealed record ProtectedStorageSlot(TypeNode.Fqn Carrier, BirFunctionDeclaration Method, bool ExactReference);
    sealed record ProtectedStorageField(object Identity, TypeNode.Fqn Owner, string Name, TypeNode Element,
        FieldDefinitionIdentity Local, BirMemberReference Reference, bool InitOnly, bool Volatile);

    static BirGraphValue BindProjectedProtectedStorageSource(BirGraphValue node, TypeNode.Fqn declaringOwner,
        IBirExpression receiver, IBirExpression value, TypeNode sourceResult, TypeNode.Fqn qualifier,
        TypeNode.Fqn lexical, SourceRewriteState state)
    {
        var context = state.Realization;
        // The bridge belongs to the local lexical subtype, not necessarily
        // the qualifier's TypeDef (there may be a subclass on that bound).
        if (!state.Owners.TryGetValue(lexical.Name, out var host) || !host.Needed
            || context.Definition(host) is not BirClassDefinition implementation
            || state.ProjectArguments(qualifier, lexical) is not { } actualOwner
            || !state.Projection.TryExistentialCarrier(lexical, out var carrier)
            || context.Root(host).Types.OrEmpty().SingleOrDefault(type =>
                type.Name.OrDefault() == carrier.Name) is not BirInterfaceDefinition contract)
            return node;
        var storage = SelectProtectedStorageField(node, declaringOwner, lexical, state);
        if (storage == null) return node;
        var operation = node is BirFieldGet addressed && addressed._nativeFieldAddress.OrDefault()
            ? ProtectedStorageOperation.Address
            : value != null ? ProtectedStorageOperation.Set : ProtectedStorageOperation.Get;
        if (storage.InitOnly && operation != ProtectedStorageOperation.Get) return node;
        var key = (host, storage.Identity, operation);
        if (!context.ProtectedStorage.TryGetValue(key, out var slot))
        {
            slot = CreateProtectedStorageSlot(host, implementation, contract, carrier, storage, operation, context);
            context.ProtectedStorage.Add(key, slot);
        }
        var selectedOwner = slot.Carrier;
        if (slot.ExactReference)
        {
            var frame = state.Projection.ReferencePrimaryArguments(lexical with { Args = actualOwner.ToArray() });
            selectedOwner = selectedOwner with { Args = selectedOwner.Args.Select(argument =>
                SubstituteDeclarationTypeArguments(argument, frame, [])).ToArray() };
        }
        var result = SubstituteDeclarationTypeArguments(slot.Method.Ret.Value, selectedOwner.Args ?? [], []);
        var call = ClrMemberResolution.SelectedPhysicalInstanceCall(selectedOwner, slot.Method, new BirCast {
            Type = BirGraphValue.CopyType(selectedOwner), E = OptionalField<IBirExpression>.Of(receiver), _exactBridgeCast = true,
        }, value == null ? [] : [value], slot.Method.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(),
            result) with { _exactExistentialBridgeOwnerCall = true, ClrOwnerResolved = true };
        if (operation == ProtectedStorageOperation.Address)
        {
            call.ReplayableFieldAddress = true;
            return new BirByRefLoad { Ptr = call, Elem = BirGraphValue.CopyType(((TypeNode.ByRef)result).Of) };
        }
        if (operation == ProtectedStorageOperation.Set)
            return node is BirSetField ? new BirExpressionStatement { Expr = call } : call;
        var semantic = sourceResult ?? SubstituteDeclarationTypeArguments(storage.Element, actualOwner.ToArray(), []);
        call.Sty = BirGraphValue.CopyType(semantic);
        var read = AlignProjectedInvocation(call, result, semantic, [], [], state);
        return node is BirLateinitGet lateinit
            ? new BirLateinitGet { Name = lateinit.Name, Value = OptionalField<IBirExpression>.Of((IBirExpression)read),
                Sty = semantic, LateinitSourceName = lateinit.LateinitSourceName }
            : read;
    }

    static ProtectedStorageField SelectProtectedStorageField(BirGraphValue node, TypeNode.Fqn owner,
        TypeNode.Fqn lexical, SourceRewriteState state)
    {
        if (owner.DeclarationAssembly == null)
        {
            if (node.LocalFieldDefinition is not { } localId
                || state.Definition(owner.Name)?.Fields.OrEmpty().SingleOrDefault(field => field.LocalFieldDefinition == localId) is not { } field
                || field.Vis.OrDefault() != "protected" || field.Static.OrDefault()
                || state.ProjectArguments(lexical, owner) is not { } args)
                return null;
            return new(localId, owner with { Args = args.Count == 0 ? null : args.ToArray() }, field.Name.Value,
                SubstituteDeclarationTypeArguments(field.Type.Value, args.ToArray(), []), localId, null,
                field.InitOnly.OrDefault(), field.Volatile.OrDefault());
        }

        var (member, nativeKey) = node switch {
            BirFieldGet read => (read.MemberRef.OrDefault(), read.NativeFieldKey.OrDefault()),
            BirFieldSetExpression write => (write.MemberRef.OrDefault(), write.NativeFieldKey.OrDefault()),
            BirSetField write => (write.MemberRef.OrDefault(), write.NativeFieldKey.OrDefault()),
            BirLateinitGet read => (read.FieldRef.OrDefault(), null),
            _ => default,
        };
        var refs = state.References;
        var selected = member != null ? refs.ResolveSelectedField(member, isStatic: false)
            : nativeKey != null ? NetInteropBinding.SelectedProjectedField(refs, owner, nativeKey, false, out _, out _)
            : LocalFieldDefinitions.PublishedFieldId(node, owner) is { } id
                ? refs.ReadPublishedField(refs.ResolveSelectedType(owner), id, isStatic: false) : null;
        if (selected == null || !(selected.IsFamily || selected.IsFamilyOrAssembly)) return null;
        var definition = ClrDeclarationMatching.SafeDef(selected.DeclaringType);
        var open = refs.ScopedTypeNode(definition);
        if (state.ProjectArguments(lexical, open) is not { } arguments) return null;
        var reference = BirMemberReference.FromPhysical(ClrMemberReferences.FieldRefOf(refs, null, selected,
            definition, arguments.ToArray()));
        return new((selected.Module.ModuleVersionId, selected.MetadataToken), ClrMemberResolution.ExactDeclaringOwner(reference),
            selected.Name, SubstituteDeclarationTypeArguments(SignatureValueTypes.Of(reference.ReturnType.Value), arguments.ToArray(), []),
            null, reference, selected.IsInitOnly, VolatileFieldLowering.IsVolatileSignature(reference.ReturnType.Value));
    }

    static ProtectedStorageSlot CreateProtectedStorageSlot(Owner host, BirClassDefinition implementation,
        BirInterfaceDefinition contract, TypeNode.Fqn carrier, ProtectedStorageField field, ProtectedStorageOperation operation,
        CarrierRealizationContext context)
    {
        var used = implementation.Methods.OrEmpty().Concat(contract.Methods.OrEmpty())
            .Select(method => method.Name.OrDefault()).ToHashSet(StringComparer.Ordinal);
        string name;
        var index = 0;
        do name = "$protectedStorage$" + index++; while (!used.Add(name));
        var element = BirGraphValue.CopyType(field.Element);
        var erased = EraseOwnerTv(element, context.Owners, context.References);
        var write = operation == ProtectedStorageOperation.Set;
        var address = operation == ProtectedStorageOperation.Address;
        var result = write ? new TypeNode.Fqn("kotlin.Unit") : address ? new TypeNode.ByRef(element) : erased;
        var parameter = write ? new BirParameter { Name = "value", Type = BirGraphValue.CopyType(erased) } : null;
        BirParameter[] Parameters() => parameter == null ? [] : [parameter];
        var slot = new BirFunctionDeclaration {
            Name = name, Static = false, Virtual = true, Abstract = true, Vis = "internal", Generated = true,
            Params = parameter == null ? Array.Empty<BirParameter>()
                : new[] { new BirParameter { Name = "value", Type = BirGraphValue.CopyType(erased) } },
            Ret = BirGraphValue.CopyType(result), Body = Array.Empty<IBirStatement>(),
        };
        TypeNode.Fqn addressContract = null;
        if (address)
        {
            var dependencies = new HashSet<int>();
            VisitSourceReferenceVariables(element, dependencies);
            if (dependencies.Count != 0)
                addressContract = SignatureValueTypes.Of(element) is TypeNode.Ptr or TypeNode.FnPtr
                    ? CreateReferenceContractSource(host, [], default, slot, context, (TypeNode.ByRef)result)?.Owner
                    : CreateProtectedAddressContract(host, implementation, slot, element, context);
        }
        if (addressContract == null) context.AttachMethod(contract, slot);
        var selectedOwner = addressContract ?? carrier;
        IBirStatement body;
        if (write)
        {
            // Coerce at the stamped FieldDef store. A second source cast can
            // erase a physical array rank before the store sees the operand.
            IBirExpression operand = new BirLocal { Binding = parameter.Binding };
            var store = new BirSetField {
                OwnerType = BirGraphValue.CopyType(field.Owner), Name = field.Name, Recv = new BirThis(),
                Value = OptionalField<IBirExpression>.Of(operand), MemberType = BirGraphValue.CopyType(element), Volatile = field.Volatile,
            };
            SelectProtectedStorageFieldUse(store, field);
            body = store;
        }
        else
        {
            var read = new BirFieldGet {
                OwnerType = BirGraphValue.CopyType(field.Owner), Name = field.Name, Recv = new BirThis(), Ret = BirGraphValue.CopyType(element),
                MemberType = BirGraphValue.CopyType(element), Volatile = field.Volatile,
            };
            SelectProtectedStorageFieldUse(read, field);
            body = new BirReturn { Value = address ? new BirByRefOf { Inner = read } : read };
        }
        var target = new BirMethodImpl {
            Owner = BirGraphValue.CopyType(selectedOwner), Member = name, Arity = 0,
            Params = slot.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(), Ret = BirGraphValue.CopyType(result),
            LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(slot),
        };
        var method = new BirFunctionDeclaration {
            Name = name, Static = false, Virtual = true, Abstract = false, Vis = "private",
            DeclarationId = DeclarationIdentityBinding.PhysicalOnlyId(host.Name, "protected-storage:" + name),
            Generated = true, GeneratedNameCanMove = true, PhysicalSlotBridge = true, Params = Parameters(),
            Ret = BirGraphValue.CopyType(result), Body = new[] { body }, ClrInterfaceImpls = new[] { target },
        };
        DeclarationSignatureIdentity.RecordSelectedImplementationSlot(method, slot);
        context.AttachMethod(implementation, method);
        return new(selectedOwner, slot, addressContract != null);
    }

    static TypeNode.Fqn CreateProtectedAddressContract(Owner host, BirClassDefinition implementation,
        BirFunctionDeclaration slot, TypeNode element, CarrierRealizationContext context)
    {
        // Close the address over the exact pointee, not the arguments or
        // constraints used to construct it on a particular storage sibling.
        // Slot-specific TypeDefs also avoid duplicate InterfaceImpls when
        // two distinct pointees become equal in the same construction.
        var name = context.Demand.AllocateTypeName(host.ErasedName + "$address$" + slot.Name.Value);
        var root = context.Root(host);
        var (scope, _) = context.ExistentialPlacement(root, implementation);
        slot.Ret = new TypeNode.ByRef(new TypeNode.Tv("type", 0));
        var contract = new BirInterfaceDefinition {
            Name = name, Kind = "interface", Generated = true, Vis = "internal",
            TypeParams = new[] { new BirTypeParameter { Name = "Element" } },
            Methods = new[] { slot },
        };
        if (scope != null) contract.NestedIn = scope;
        context.AttachType(root, contract);
        var face = new TypeNode.Fqn(name, [BirGraphValue.CopyType(element)]);
        implementation.Interfaces = implementation.Interfaces.OrEmpty().Append(BirGraphValue.CopyType(face)).ToArray();
        return face;
    }

    static void SelectProtectedStorageFieldUse(BirGraphValue node, ProtectedStorageField field)
    {
        if (field.Local != null) LocalFieldDefinitions.Select(node, field.Local);
        else ClrMemberResolution.StampSelectedField(node, field.Owner, (BirMemberReference)field.Reference.DeepClone());
    }
}
