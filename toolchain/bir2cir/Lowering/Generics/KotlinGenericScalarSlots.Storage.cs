using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinGenericScalarSlots
{
    static bool OwnsManagedAutoLayoutStorage(BirClassDefinition owner, GenericRepresentationPolicy policy,
        ReferenceMetadataIndex refs) =>
        owner.Kind.OrDefault() == "class" && owner.Name.OrDefault() is { } name
        && !owner.Generated.OrDefault() && owner.Mods.OrDefault()?.Value.OrDefault() != true
        && owner.Mods.OrDefault()?.Annotation.OrDefault() != true
        && !owner.Underlying.HasValue && !owner.Attrs.OrEmpty().Any(attr => HasFixedStorageLayout(attr, refs))
        && policy.IsManagedStorageType(new TypeNode.Fqn(name));

    // Scalar constructor entries and scalar backing slots share this narrower
    // policy. Opaque reference storage does not change a constructor slot.
    static bool OwnsScalarStorage(BirClassDefinition owner, GenericRepresentationPolicy policy, ReferenceMetadataIndex refs) =>
        owner.Mods.OrDefault()?.Inner.OrDefault() != true && owner.OuterTypeParamCount.OrDefault() == 0
        && owner.CapturedTypeParams.OrEmpty().Length == 0
        && owner.TypeParams.OrEmpty() is { Length: > 0 } binders
        && policy.OwnsValueSlots(new TypeNode.Fqn(owner.Name.Value))
        && HasOrdinaryScalarConstructors(owner, binders, refs);

    static bool IsOrdinaryOwnerBinder(TypeNode.Tv variable, BirTypeParameter[] parameters) =>
        variable.DefinitelyNotNull != true && IsManagedOwnerBinder(variable, parameters);

    // Qualification affects a scalar value, not whether the enclosing
    // constructed reference can be held in an opaque field.
    static bool IsManagedOwnerBinder(TypeNode.Tv variable, BirTypeParameter[] parameters) =>
        variable.Scope == "type" && (uint)variable.I < (uint)parameters.Length
        && !parameters[variable.I].SpecialConstraints.OrEmpty().Contains("allowsRefStruct");

    static IReadOnlyDictionary<FieldDefinitionIdentity, TypeNode> ProjectStorage(IReadOnlyList<BirFileDeclaration> roots,
        (BirClassDefinition Owner, bool Scalar)[] owners,
        GenericRepresentationPolicy policy, ReferenceMetadataIndex refs)
    {
        var fields = new Dictionary<FieldDefinitionIdentity, (TypeNode Storage, bool Nested)>();
        var initializerStorage = new Dictionary<FieldDefinitionIdentity, TypeNode>();
        var accessors = new Dictionary<string, (TypeNode Storage, bool Getter)>(StringComparer.Ordinal);
        foreach (var (owner, scalarStorage) in owners)
        {
            // The captured prefix is part of the storage type's lexical
            // frame, even though none of it belongs to an inner class's
            // own declarations or qualifies for scalar constructor erasure.
            var parameters = TypeParameterFrame.Declarations(owner).ToArray();
            if (parameters.Length == 0) continue;
            foreach (var field in owner.Fields.OrEmpty())
            {
                if (field.Vis.OrDefault() != "private" || field.Static.OrDefault()
                    || field.Outer.OrDefault() || field.Lateinit.OrDefault() || field.Volatile.OrDefault()
                    || !field.SourceFieldId.HasValue || field.AnnotationBackingRole.OrDefault() != "field"
                    || field.LocalFieldDefinition is not { ValueStorage: null } identity
                    || policy.IsNativeField(field) || field.Attrs.OrEmpty().Any(attr => HasFixedStorageLayout(attr, refs))) continue;

                var type = field.Type.OrDefault();
                var scalar = scalarStorage && type is TypeNode.Tv variable && IsOrdinaryOwnerBinder(variable, parameters);
                var physical = scalar ? new TypeNode.Fqn("object") : NestedStorage(type, parameters, policy);
                var chosen = physical ?? type;
                // Initialization needs only the chosen FieldDef slot. It
                // can transport a value without owning the producer's frame
                // whether this pass changed storage or it was already closed.
                if (NullableStorageInitializers.CanTransport(chosen))
                    initializerStorage.Add(identity, chosen);
                if (physical == null) continue;

                // Keep the original source slot. The new definition transports
                // the same value and does not require an exact closed type to hold it.
                if (!field.KotlinType.HasValue) field.KotlinType = field.NullableGeneric.OrDefault() ?? type;
                field.Type = physical;
                fields.Add(identity, (physical, !scalar));
                if (!scalar)
                {
                    ProjectStorageResult(field.Init.OrDefault(), physical);
                    ProjectPrivateStorageAccessors(owner, field, identity, physical, accessors);
                }
            }
        }
        if (fields.Count != 0)
            foreach (var root in roots) Rewrite(root);
        return initializerStorage;

        void Rewrite(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            if (node.LocalFieldDefinition is { } selected && fields.TryGetValue(selected, out var projection))
            {
                var (physical, nested) = projection;
                switch (node)
                {
                    // MemberType is the selected declaration descriptor, not the
                    // expression's Kotlin result type or the value being stored.
                    case BirFieldGet read when read.MemberType.HasValue: read.MemberType = physical; break;
                    case BirSetField write:
                        if (write.MemberType.HasValue) write.MemberType = physical;
                        if (nested) ProjectStorageResult(write.Value.OrDefault(), physical);
                        break;
                    case BirFieldSetExpression write:
                        if (write.MemberType.HasValue) write.MemberType = physical;
                        if (nested) ProjectStorageResult(write.Value.OrDefault(), physical);
                        break;
                    case BirFieldInfo info when info.FieldType.HasValue: info.FieldType = physical; break;
                }
            }
            if (node is BirCallInstance call && call.DeclarationId.OrDefault() is { } id &&
                accessors.TryGetValue(id, out var accessor))
            {
                // Ret and Sty still describe the value at the use-site. A
                // consuming operation can require the exact Kotlin argument.
                if (accessor.Getter) call.MemberReturnType = accessor.Storage;
                else
                {
                    call.MemberSignature = call.Sig = new[] { accessor.Storage };
                    if (call.Args.OrEmpty() is [var input]) ProjectStorageResult(input, accessor.Storage);
                }
            }
            node.VisitOwnChildSlots((_, role, slot) => {
                if (!NullableRepresentationViews.Frozen(role)) Rewrite(slot.Value);
            });
        }
    }

    // A join flowing directly to storage only has to transport each arm's
    // value. Keep the arm producers and all executable operands untouched:
    // construction, casts and element operations still own their exact types.
    static void ProjectStorageResult(IBirExpression value, TypeNode physical)
    {
        NullableStorageInitializers.ProjectResultType(value, physical);
        switch (value)
        {
            case BirConditional conditional:
                ProjectStorageResult(conditional.Then.OrDefault(), physical);
                ProjectStorageResult(conditional.Else.OrDefault(), physical);
                break;
            case BirValueBlock block:
                ProjectStorageResult(block.Result.OrDefault(), physical);
                break;
        }
    }

    static TypeNode NestedStorage(TypeNode type, BirTypeParameter[] parameters, GenericRepresentationPolicy policy)
    {
        if (type == null) return null;
        while (type is TypeNode.Nullable or TypeNode.Oblivious)
            type = type is TypeNode.Nullable nullable ? nullable.Of : ((TypeNode.Oblivious)type).Of;
        if (type is not (TypeNode.Array or TypeNode.Fn or TypeNode.Fqn { Args.Length: > 0 })) return null;

        // A selected generic type can require additional representation
        // arguments even for a plain T (e.g. its own public nullable slot).
        // The private carrier is independent of those transitive demands.
        var dependsOnOwner = false;
        BirGraphNameFields.VisitTypeNodes(type, node => {
            if (node is TypeNode.Tv variable && IsManagedOwnerBinder(variable, parameters))
                dependsOnOwner = true;
        });
        if (!dependsOnOwner) return null;
        return type switch {
            TypeNode.Array => policy.ArrayStorageType,
            TypeNode.Fn => new TypeNode.Fqn("object"),
            TypeNode.Fqn named when policy.IsManagedStorageType(named) => new TypeNode.Fqn("object"),
            _ => null,
        };
    }

    static void ProjectPrivateStorageAccessors(BirClassDefinition owner, BirFieldDeclaration field,
        FieldDefinitionIdentity identity, TypeNode physical, Dictionary<string, (TypeNode Storage, bool Getter)> accessors)
    {
        if (field.AnnotationBackingGetter.OrDefault() is not { } getterId) return;
        var getter = owner.Methods.OrEmpty().SingleOrDefault(method => method.DeclarationId.OrDefault() == getterId);
        if (getter == null || !PrivateAccessor(getter) || getter.PropertyAccessor.OrDefault() != "get" ||
            getter.PropertyAssociation.OrDefault() is not { } association ||
            getter.Body.OrEmpty() is not [BirReturn { Value.Value: BirFieldGet { Recv.Value: BirThis } read }] ||
            read.LocalFieldDefinition != identity)
            return;
        var property = owner.Properties.OrEmpty().SingleOrDefault(slot => slot.PropertyAssociation.OrDefault() == association);
        if (property == null || !property.KotlinAccessors.HasValue) return;

        // These are the selected accessors of this input property. Only a
        // storage relay can change its whole private signature: a custom
        // accessor can need the actual constructed type in its computation.
        BirFunctionDeclaration setter = null;
        BirLocal value = null;
        if (property.KotlinAccessors.Value.Contains("set"))
        {
            setter = owner.Methods.OrEmpty().SingleOrDefault(method => method.PropertyAssociation.OrDefault() == association
                && method.PropertyAccessor.OrDefault() == "set");
            if (setter == null || !PrivateAccessor(setter) || setter.Params.OrEmpty() is not [var parameter] || !parameter.Binding.HasValue ||
                setter.Body.OrEmpty() is not [BirSetField { Recv.Value: BirThis, Value.Value: BirLocal local } write] || write.LocalFieldDefinition != identity ||
                local.Binding.OrDefault() != parameter.Binding.OrDefault()) return;
            value = local;
        }

        if (!property.KotlinType.HasValue) property.KotlinType = property.Type;
        property.Type = physical;
        if (!getter.RetKotlinType.HasValue) getter.RetKotlinType = getter.Ret;
        getter.Ret = read.Sty = physical;
        if (read.Ret.HasValue) read.Ret = physical;
        accessors.Add(getterId, (physical, true));
        if (setter == null) return;
        var input = setter.Params.Value[0];
        if (!input.KotlinType.HasValue) input.KotlinType = input.Type;
        input.Type = value.Sty = physical;
        accessors.Add(setter.DeclarationId.Value, (physical, false));

        static bool PrivateAccessor(BirFunctionDeclaration method) => method.DeclarationId.HasValue &&
            method.Vis.OrDefault() == "private" && (method.RoundtripCallableVisibility.OrDefault() is null or "private") &&
            !method.Static.OrDefault() && !method.Virtual.OrDefault() && method.Mods.OrDefault()?.Inline.OrDefault() != true &&
            !method._physicalDeclarationSignature.OrDefault() && !Intrinsic(method.Attrs.OrEmpty()) && method.Overrides.OrEmpty().Length == 0;
    }

    static bool HasFixedStorageLayout(BirAttribute attribute, ReferenceMetadataIndex refs) =>
        attribute.Attr.OrDefault() is TypeNode.Fqn { DeclarationAssembly: not null } type
        && type.Name is "System.Runtime.InteropServices.StructLayoutAttribute" or "System.Runtime.InteropServices.FieldOffsetAttribute"
            or "System.Runtime.InteropServices.MarshalAsAttribute" or "System.Runtime.CompilerServices.InlineArrayAttribute"
            or "System.Runtime.CompilerServices.FixedBufferAttribute" or "System.Runtime.CompilerServices.IsByRefLikeAttribute"
        && IsExactPlatformAttribute(attribute, type.Name, refs);

    static bool IsExactPlatformAttribute(BirAttribute attribute, string name, ReferenceMetadataIndex refs) =>
        attribute.Attr.OrDefault() is TypeNode.Fqn { DeclarationAssembly: not null } type
        && type.Name == name && refs.FindSelectedType(type) is { } selected && selected == refs.PlatformTypeOrNull(name);
}
