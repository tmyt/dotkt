using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// The Kotlin declaration keeps its nominal value-class face. Its direct
// storage face and the two exact conversion operands are a separate contract.
internal sealed record UnsignedArrayView(TypeNode.Fqn Classifier, TypeNode.Fqn Element,
    string ConstructorId, string GetterId, FieldDefinitionIdentity LocalBacking = null)
{
    internal TypeNode.Array Native => new(Element);
    internal static TypeNode.Fqn PhysicalElement(UnsignedArrayElementKind kind) => new(kind switch {
        UnsignedArrayElementKind.UByte => "System.Byte",
        UnsignedArrayElementKind.UShort => "System.UInt16",
        UnsignedArrayElementKind.UInt => "System.UInt32",
        UnsignedArrayElementKind.ULong => "System.UInt64",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    });
}

sealed partial class ReferenceMetadataIndex
{
    readonly Dictionary<string, UnsignedArrayView> localUnsignedArrayViews = new(StringComparer.Ordinal);
    readonly Dictionary<ReferenceTypeKey, UnsignedArrayView> unsignedArrayViews = new();
    readonly Dictionary<UnsignedArrayView, LocalUnsignedSlots> localUnsignedSlots = new();
    internal sealed record LocalUnsignedSlots(int ConstructorIndex, TypeNode BackingSlot,
        MethodDefinitionIdentity Getter, string GetterName, TypeNode GetterReturn);

    // The selected source IDs are about to transfer to metadata custody.
    // Keep the physical slots of the same continuing TypeDef and its backing
    // field, without looking for a similar declaration after that transfer.
    internal void CapturePhysicalUnsignedArrayViews(IEnumerable<BirFileDeclaration> roots)
    {
        if (localUnsignedArrayViews.Count == 0) return;
        var byBacking = localUnsignedArrayViews.Values.ToDictionary(view => view.LocalBacking);
        foreach (var owner in roots.SelectMany(root => root.Types.OrEmpty()))
        foreach (var field in owner.Fields.OrEmpty())
        {
            if (field.LocalFieldDefinition is not { } identity || !byBacking.TryGetValue(identity, out var view)) continue;
            var ordinal = ClrMemberResolution.SelectedLocalConstructorIndex(owner, view.ConstructorId, default).Value;
            var constructor = owner.Ctors.Value[ordinal];
            var getter = owner.Methods.Value.Single(method => method.DeclarationId.OrDefault() == view.GetterId);
            localUnsignedSlots.Add(view, new(ordinal, constructor.Params.Value.Single().Type.Value,
                RuntimeMethodDefinitions.IdentityOf(getter), getter.Name.Value, getter.Ret.Value));
        }
        if (localUnsignedSlots.Count != localUnsignedArrayViews.Count)
            throw new InvalidOperationException("An unsigned-array backing identity has no continuing TypeDef");
    }

    internal LocalUnsignedSlots PhysicalUnsignedSlots(UnsignedArrayView view) => localUnsignedSlots[view];

    void CaptureUnsignedArrayView(IBirTypeDeclaration owner, UnsignedArrayElementKind kind)
    {
        var storage = owner.Fields.OrEmpty().Single(field => field.LocalFieldDefinition?.ValueStorage != null);
        var backing = storage.LocalFieldDefinition.ValueStorage;
        var constructor = owner.Ctors.OrEmpty().Single(ctor => ctor.Primary.OrDefault());
        var declaredBacking = storage.Type.Value;
        if (owner.Mods.OrDefault()?.Value.OrDefault() != true || backing.GetterId == null ||
            constructor.Params.OrEmpty() is not [var parameter] || !TypeNodeDataEquality.Equal(parameter.Type.Value, declaredBacking))
            throw new InvalidOperationException($"Unsigned-array declaration '{owner.Name.Value}' lacks its selected value-class storage");
        var classifier = new TypeNode.Fqn(owner.Name.Value);
        localUnsignedArrayViews.Add(classifier.Name, new(classifier, UnsignedArrayView.PhysicalElement(kind),
            constructor.DeclarationId.Value, backing.GetterId, storage.LocalFieldDefinition));
        owner.RoundtripTypeFacts = (owner.RoundtripTypeFacts ?? new()) with { UnsignedArrayElement = kind };
    }

    internal UnsignedArrayView UnsignedView(TypeNode type)
    {
        type = SignatureValueTypes.Of(type);
        while (type is TypeNode.Nullable or TypeNode.Oblivious)
            type = type is TypeNode.Nullable n ? n.Of : ((TypeNode.Oblivious)type).Of;
        if (type is not TypeNode.Fqn { Args: null } owner || owner.ProducerRelative == true) return null;
        if (owner.DeclarationAssembly == null && localUnsignedArrayViews.TryGetValue(owner.Name, out var local))
            return local;
        // A scoped use names its existing selection. Only scope-free compiler
        // vocabulary needs to be decoded against the configured stdlib.
        if (owner.DeclarationAssembly == null)
        {
            if (!BirTypeLowering.UsesCompilerVocabulary(owner) || !BirTypeLowering.PrimArrayElem.ContainsKey(owner.Name))
                return null;
            owner = TrySelectStdlibType(owner);
        }
        if (owner is null || SelectedTypeKey(owner) is not { } key) return null;
        if (unsignedArrayViews.TryGetValue(key, out var cached)) return cached;
        if (!Catalog(key).UnsignedArrayViews.TryGetValue(key.MetadataName, out var view))
            return unsignedArrayViews[key] = null;
        var selected = new TypeNode.Fqn(key.MetadataName) { KotlinAssembly = key.Assembly };
        return unsignedArrayViews[key] = new(selected, view.Element,
            SelectedPrimaryConstructorId(selected), view.GetterId);
    }

    internal TypeNode.Fqn UnsignedCarrier(UnsignedArrayView view, bool? referenceBuild = null)
    {
        if (view.Classifier.DeclarationAssembly == null) return view.Classifier with { LocalDefinition = true };
        var definition = ResolveSelectedType(view.Classifier);
        if (!(referenceBuild ?? _snapshot.MetadataBuild)) definition = ShippedDefinition(definition);
        var physical = ClrDefinitionType(definition);
        return physical with { Assembly = LinkAssemblyName(physical.Assembly) };
    }
}
