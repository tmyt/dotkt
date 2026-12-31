using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinGenericScalarSlots
{
    static bool OwnsScalarStorage(BirClassDefinition owner, GenericRepresentationPolicy policy, ReferenceMetadataIndex refs) =>
        owner.Kind.OrDefault() == "class" && owner.Name.OrDefault() is { } name
        && !owner.Generated.OrDefault() && owner.Mods.OrDefault()?.Value.OrDefault() != true
        && owner.Mods.OrDefault()?.Annotation.OrDefault() != true
        && owner.Mods.OrDefault()?.Inner.OrDefault() != true && owner.OuterTypeParamCount.OrDefault() == 0
        && owner.CapturedTypeParams.OrEmpty().Length == 0
        && owner.TypeParams.OrEmpty() is { Length: > 0 } binders
        && !owner.Underlying.HasValue && !owner.Attrs.OrEmpty().Any(attr => HasFixedStorageLayout(attr, refs))
        && policy.OwnsValueSlots(new TypeNode.Fqn(name))
        && HasOrdinaryScalarConstructors(owner, binders, refs);

    static bool CanEraseOwnerScalar(TypeNode.Tv variable, BirTypeParameter[] parameters) =>
        variable is { Scope: "type", DefinitelyNotNull: not true } && (uint)variable.I < (uint)parameters.Length
        && !parameters[variable.I].SpecialConstraints.OrEmpty().Contains("allowsRefStruct");

    static void ProjectStorage(IReadOnlyList<BirFileDeclaration> roots, BirClassDefinition[] owners,
        GenericRepresentationPolicy policy, ReferenceMetadataIndex refs)
    {
        var physical = new TypeNode.Fqn("object");
        var erased = new HashSet<FieldDefinitionIdentity>();
        foreach (var owner in owners)
        {
            var parameters = TypeParameterFrame.Declarations(owner).ToArray();
            foreach (var field in owner.Fields.OrEmpty())
            {
                if (field.Type.OrDefault() is not TypeNode.Tv variable || !CanEraseOwnerScalar(variable, parameters)
                    || field.Vis.OrDefault() != "private" || field.Static.OrDefault()
                    || field.Outer.OrDefault() || field.Lateinit.OrDefault() || field.Volatile.OrDefault()
                    || !field.SourceFieldId.HasValue || field.AnnotationBackingRole.OrDefault() != "field"
                    || field.LocalFieldDefinition is not { ValueStorage: null } identity
                    || policy.IsNativeField(field) || field.Attrs.OrEmpty().Any(attr => HasFixedStorageLayout(attr, refs))) continue;

                // Match ordinary scalar parameters and results. Retain the Kotlin
                // slot, but do not demand an exact CLR witness merely to store it.
                if (!field.KotlinType.HasValue) field.KotlinType = field.NullableGeneric.OrDefault() ?? variable;
                field.Type = physical;
                erased.Add(identity);
            }
        }
        if (erased.Count == 0) return;
        foreach (var root in roots) Rewrite(root);

        void Rewrite(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            if (node.LocalFieldDefinition is { } selected && erased.Contains(selected))
                switch (node)
                {
                    // MemberType is the selected declaration descriptor, not the
                    // expression's Kotlin result type or the value being stored.
                    case BirFieldGet read when read.MemberType.HasValue: read.MemberType = physical; break;
                    case BirSetField write when write.MemberType.HasValue: write.MemberType = physical; break;
                    case BirFieldSetExpression write when write.MemberType.HasValue: write.MemberType = physical; break;
                    case BirFieldInfo info when info.FieldType.HasValue: info.FieldType = physical; break;
                }
            node.VisitOwnChildSlots((_, role, slot) => {
                if (!NullableRepresentationViews.Frozen(role)) Rewrite(slot.Value);
            });
        }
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
