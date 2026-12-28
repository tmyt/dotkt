using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using AccessorKind = TargetRuntimeCapabilities.AccessorKind;

static partial class UnsafeAccessorLowering
{
    sealed record SourceFieldEdge(TypeNode Owner, string Name, string Visibility, TypeNode MemberType,
        BirTypeParameter[] OwnerParameters, IBirExpression Receiver, IBirExpression Value, TypeNode Return,
        TypeNode Stamp, bool Static, bool Volatile);
    static SourceFieldEdge SourceFieldEdgeOf(BirGraphValue node) => node switch {
        BirFieldGet n => new(n.OwnerType.OrDefault(), n.Name.OrDefault(), n.MemberVisibility.OrDefault(), n.MemberType.OrDefault(),
            n.MemberOwnerTypeParams.OrDefault(), n.Recv.OrDefault(), null, n.Ret.OrDefault(), n.Sty.OrDefault(), false, n.Volatile.OrDefault()),
        BirSetField n => new(n.OwnerType.OrDefault(), n.Name.OrDefault(), n.MemberVisibility.OrDefault(), n.MemberType.OrDefault(),
            n.MemberOwnerTypeParams.OrDefault(), n.Recv.OrDefault(), n.Value.OrDefault(), null, null, false, n.Volatile.OrDefault()),
        BirFieldSetExpression n => new(n.OwnerType.OrDefault(), n.Name.OrDefault(), n.MemberVisibility.OrDefault(), n.MemberType.OrDefault(),
            n.MemberOwnerTypeParams.OrDefault(), n.Recv.OrDefault(), n.Value.OrDefault(), n.Ret.OrDefault(), null, false, n.Volatile.OrDefault()),
        BirStaticFieldGet n => new(n.OwnerType.OrDefault(), n.Name.OrDefault(), n.MemberVisibility.OrDefault(), n.MemberType.OrDefault(),
            n.MemberOwnerTypeParams.OrDefault(), null, null, n.Ret.OrDefault(), n.Sty.OrDefault(), true, n.Volatile.OrDefault()),
        BirStaticFieldSet n => new(n.OwnerType.OrDefault(), n.Name.OrDefault(), n.MemberVisibility.OrDefault(), n.MemberType.OrDefault(),
            n.MemberOwnerTypeParams.OrDefault(), null, n.Value.OrDefault(), null, null, true, n.Volatile.OrDefault()),
        BirLateinitGet n => new(n.OwnerType.OrDefault(), n.Name.OrDefault(), n.MemberVisibility.OrDefault(), n.MemberType.OrDefault(),
            n.MemberOwnerTypeParams.OrDefault(), n.Recv.OrDefault(), n.Value.OrDefault(), n.Ret.OrDefault(), n.Sty.OrDefault(), n.Static.OrDefault(), n.Volatile.OrDefault()),
        _ => throw new InvalidOperationException("not an UnsafeAccessor field edge"),
    };
    static BirGraphValue RewriteSourceField(BirGraphValue node, SourceHost caller, SourceAccessContext context,
        IReadOnlyDictionary<BirLocalBinding, TypeNode> scope)
    {
        if (node is BirStaticFieldGet { LocalFieldDefinition: null, PendingStdlibSingleton.IsPresent: false } singleton
            && singleton.ObjectValue.OrDefault()
            && singleton.OwnerType.OrDefault() is TypeNode.Fqn singletonOwner
            && context.NeedsReferencedTypeAccess(caller, singletonOwner))
            ClrMemberResolution.BindReferencedObjectField(singleton, context.References);
        var edge = SourceFieldEdgeOf(node);
        DropSourceMemberFacts(node);
        var selected = node switch {
            BirFieldGet read => read.MemberRef.OrDefault(),
            BirSetField write => write.MemberRef.OrDefault(),
            BirFieldSetExpression write => write.MemberRef.OrDefault(),
            BirStaticFieldGet read => read.FieldRef.OrDefault(),
            BirStaticFieldSet write => write.FieldRef.OrDefault(),
            BirLateinitGet read => read.FieldRef.OrDefault(),
            _ => null,
        };
        // An accessor is not a field, even if the operation carries a
        // source storage spelling and still has a field-shaped BIR node.
        if (selected != null && selected.Kind.OrDefault() != MemberRefNode.Kinds.Field) return node;
        if ((ClrMemberResolution.ExactDeclaringOwner(selected) ?? edge.Owner) is not TypeNode.Fqn owner || edge.Name == null)
            return node;
        // A delegate-storage read can name an open owner while its actual
        // receiver supplies the constructed declaring frame.
        if (owner.Args is not { Length: > 0 } && edge.Receiver is BirGraphNode receiver
            && BirNodeType.Of(receiver) is TypeNode.Fqn constructed && constructed.Args is { Length: > 0 }
            && (context.References?.SameNominalTypeDefinition(owner, constructed)
                ?? (owner.Name == constructed.Name && owner.DeclarationAssembly == constructed.DeclarationAssembly)))
            owner = owner with { Args = constructed.Args };
        context.CheckConstruction(caller, owner);
        var host = owner.DeclarationAssembly == null ? context.Hosts.GetValueOrDefault(owner.Name) : null;
        var publishedId = selected == null ? LocalFieldDefinitions.PublishedFieldId(node, owner) : null;
        if (host != null && SourcePrivateAccess(caller.Name, host.Name, context.Hosts)) return node;
        BirFieldDeclaration target = null;
        if (host != null)
        {
            if (node.LocalFieldDefinition is not { } selectedField) return node;
            target = host.LookupFields.SingleOrDefault(f => ReferenceEquals(f.LocalFieldDefinition, selectedField));
            if (target == null)
                throw new InvalidOperationException($"UnsafeAccessor field '{owner.Name}.{edge.Name}' has no selected local FieldDef");
            if (target.Vis.OrDefault() is not ("private" or "protected")) return node;
        }
        else if (publishedId == null && edge.Visibility is not ("private" or "protected" or "internal")
            && (selected == null || !context.NeedsReferencedTypeAccess(caller, owner))) return node;
        var isStatic = target?.Static.OrDefault() ?? edge.Static;
        var frontendType = edge.MemberType;
        var ownerParameters = edge.OwnerParameters;
        var memberAccessible = false;
        if (selected == null && target == null)
        {
            if (publishedId == null || context.References == null)
                throw new InvalidOperationException($"UnsafeAccessor field '{owner.Name}.{edge.Name}' has no selected external FieldDef");
            var reference = ClrMemberResolution.ResolveFieldForUnsafeAccessor(context.References, owner, publishedId, isStatic,
                out ownerParameters, out memberAccessible);
            selected = BirMemberReference.FromPhysical(reference);
            LocalFieldDefinitions.ConsumePublishedFieldId(node);
        }
        if (selected != null)
        {
            owner = ClrMemberResolution.ExactDeclaringOwner(selected);
            edge = edge with { Name = selected.Name.Value };
            // The selected field remains authoritative; custom modifiers
            // do not become the accessor's Kotlin-visible value type.
            frontendType = SignatureValueTypes.Of(selected.ReturnType.Value);
        }
        var fieldType = target?.Type.OrDefault() ?? frontendType ?? edge.Return ?? edge.Stamp;
        if (fieldType == null) return node;
        if ((memberAccessible && !context.NeedsReferencedTypeAccess(caller, owner))
            || context.Allows(caller, edge.Receiver, owner, target?.Vis.OrDefault() ?? edge.Visibility,
            isStatic, scope, new[] { fieldType }))
        {
            // Retain the exact inherited FieldDef even when access is already
            // legal, so later readers cannot reselect through a derived owner.
            if (selected != null) ClrMemberResolution.StampSelectedField(node, owner, selected);
            return node;
        }
        var actualType = owner.Args is { Length: > 0 } ? SubstituteOwnerSlots(fieldType, owner.Args) : fieldType;
        var name = target?.Name.OrDefault() ?? edge.Name;
        var kind = isStatic ? AccessorKind.StaticField : AccessorKind.Field;
        var volatileAccess = edge.Volatile || target?.Volatile.OrDefault() == true
            || VolatileFieldLowering.IsVolatileSignature(selected?.ReturnType.OrDefault());
        BirCallStatic access;
        bool valueGetter = false;
        if (target != null && NeedsGenericRelay(host, context, kind, named: true))
        {
            // ReadOnly describes the projected Kotlin surface, not the CLR
            // storage. Only an actual init-only field must not expose an address.
            valueGetter = target.InitOnly.OrDefault();
            if (valueGetter && node is BirSetField or BirStaticFieldSet or BirFieldSetExpression)
                throw new InvalidOperationException($"Cannot relocate initialization of init-only field '{owner.Name}.{name}'");
            access = SourceFieldRelayCall(host, target, owner, edge.Receiver, actualType, context);
        }
        else
        {
            var key = $"{caller.Name}|field|{SourceOpenOwnerKey(owner)}|{name}|{isStatic}|{SourceTypeKey(fieldType)}";
            var nullableReturn = target?.NullableGeneric.OrDefault() is { } nullable ? new TypeNode.ByRef(nullable) : null;
            var definition = EnsureSourceAccessor(caller, context, key, name, kind, owner,
                SourceOwnerParameters(host, ownerParameters, owner, context.References), null,
                new TypeNode.ByRef(fieldType), Array.Empty<TypeNode>(), true, nullableReturn: nullableReturn, ownershipKnown: target != null);
            access = SourceAccessorCall(caller, definition, owner,
                new IBirExpression[] { isStatic ? new BirDefaultValue { Type = CopySourceType(owner) } : edge.Receiver }, new TypeNode.ByRef(actualType));
        }
        if (node is BirFieldGet or BirStaticFieldGet or BirLateinitGet)
        {
            IBirExpression read = valueGetter ? access : new BirByRefLoad {
                Ptr = OptionalField<IBirExpression>.Of(access), Elem = CopySourceType(actualType),
                Volatile = volatileAccess ? OptionalField<bool>.Of(true) : default,
            };
            if (node is not BirLateinitGet lateinit) return (BirGraphValue)read;
            var replacement = new BirLateinitGet { Name = edge.Name, Value = OptionalField<IBirExpression>.Of(read), Sty = CopySourceType(actualType) };
            if (lateinit.LateinitSourceName.HasValue) replacement.LateinitSourceName = lateinit.LateinitSourceName;
            return replacement;
        }
        var store = new BirByRefStore { Ptr = OptionalField<IBirExpression>.Of(access), Elem = CopySourceType(actualType), Value = OptionalField<IBirExpression>.Of(edge.Value) };
        if (volatileAccess) store.Volatile = true;
        return node is BirSetField ? new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(store) } : store;
    }

    static BirCallStatic SourceFieldRelayCall(SourceHost selectedHost, BirFieldDeclaration field, TypeNode.Fqn owner,
        IBirExpression receiver, TypeNode actualType, SourceAccessContext context)
    {
        var identity = LocalFieldDefinitions.IdentityOf(field);
        var host = selectedHost.Occurrences.Single(candidate => candidate.Fields.Any(actual => ReferenceEquals(actual, field)));
        var isStatic = field.Static.OrDefault();
        var valueGetter = field.InitOnly.OrDefault();
        TypeNode Result(TypeNode type) => valueGetter ? type : new TypeNode.ByRef(type);
        if (!context.FieldRelays.TryGetValue(identity, out var relay))
        {
            var openOwner = SourceSelfType(host);
            var fieldType = field.Type.Value;
            var volatility = field.Volatile;
            BirParameter[] parameters = isStatic ? [] : new[] {
                SourceParameter("receiver", openOwner),
            };
            IBirExpression storage;
            if (isStatic)
                storage = LocalFieldDefinitions.Select(new BirStaticFieldGet {
                    OwnerType = openOwner, Name = field.Name, Ret = CopySourceType(fieldType), Volatile = volatility,
                }, identity);
            else
                storage = LocalFieldDefinitions.Select(new BirFieldGet {
                    OwnerType = openOwner, Name = field.Name, Recv = SourceLocal(parameters[0]),
                    Ret = CopySourceType(fieldType), Volatile = volatility,
                }, identity);
            var body = valueGetter ? storage : new BirByRefOf { Inner = OptionalField<IBirExpression>.Of(storage) };
            var unitValue = valueGetter && SignatureValueTypes.IsUnitOrVoid(fieldType);
            relay = SourceRelayDeclaration(host, context, field.Name.Value, isStatic: true, parameters, Result(fieldType), body,
                unitValue ? OptionalField<bool>.Of(true) : default);
            var nullableReturn = field.NullableGeneric.OrDefault() is { } nullable ? Result(nullable) : null;
            StampSourceNullableOwnership(relay, nullableReturn, known: true);
            host.Append(relay, context.Transitions);
            context.FieldRelays.Add(identity, relay);
        }
        IBirExpression[] arguments = isStatic ? [] : new[] { receiver };
        return LocalRelayStaticCall(owner, relay, arguments,
            CopySourceTypes(relay.Params.Value.Select(FunctionSignatureIdentity.SignatureType)), Result(actualType));
    }

    static BirGraphValue DropSourceMemberFacts(BirGraphValue node, bool preserveConstructorSignature = false)
    {
        switch (node)
        {
            case BirCallInstance n: n.MemberVisibility = default; n.MemberOwnerTypeParams = default; n.MemberMethodTypeParams = default; n.MemberReturnType = default; n.MemberSignature = default; break;
            case BirCallStatic n: n.MemberVisibility = default; n.MemberOwnerTypeParams = default; n.MemberMethodTypeParams = default; n.MemberReturnType = default; n.MemberSignature = default; break;
            case BirConstrainedCall n: n.MemberVisibility = default; n.MemberOwnerTypeParams = default; n.MemberMethodTypeParams = default; n.MemberReturnType = default; n.MemberSignature = default; break;
            case BirNewBoundDelegate n: n.MemberVisibility = default; n.MemberOwnerTypeParams = default; n.MemberMethodTypeParams = default; n.MemberReturnType = default; n.MemberSignature = default; break;
            case BirNew n:
                n.MemberVisibility = default; n.MemberOwnerTypeParams = default; n.MemberMethodTypeParams = default; n.MemberReturnType = default;
                if (!preserveConstructorSignature) n.MemberSignature = default;
                break;
            case BirNewClr n: if (!preserveConstructorSignature) n.MemberSignature = default; break;
            case BirFieldGet n: n.MemberVisibility = default; n.MemberType = default; n.MemberOwnerTypeParams = default; break;
            case BirSetField n: n.MemberVisibility = default; n.MemberType = default; n.MemberOwnerTypeParams = default; break;
            case BirFieldSetExpression n: n.MemberVisibility = default; n.MemberType = default; n.MemberOwnerTypeParams = default; break;
            case BirStaticFieldGet n: n.MemberVisibility = default; n.MemberType = default; n.MemberOwnerTypeParams = default; break;
            case BirStaticFieldSet n: n.MemberVisibility = default; n.MemberType = default; n.MemberOwnerTypeParams = default; break;
            case BirLateinitGet n: n.MemberVisibility = default; n.MemberType = default; n.MemberOwnerTypeParams = default; break;
            case BirEventGet n: n.MemberVisibility = default; break;
            case BirEventAdd n: n.MemberVisibility = default; break;
            case BirEventRemove n: n.MemberVisibility = default; break;
        }
        return node;
    }
}
