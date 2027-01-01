using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CompanionExtensionBinding
{
    static BirTypeParameter[] ReceiverTypeParameters(string receiver,
        IReadOnlyDictionary<string, IBirTypeDeclaration> localTypes, ReferenceMetadataIndex refs)
    {
        var local = localTypes.GetValueOrDefault(receiver);
        var source = local == null ? refs.CompanionClassifierTypeParameters(receiver)?.ToArray()
            : local.CapturedTypeParams.OrEmpty().Concat(local.TypeParams.OrEmpty()).ToArray();
        var expected = local == null ? refs.OwnerArity(receiver)
            : local.CapturedTypeParams.OrEmpty().Length + local.TypeParams.OrEmpty().Length;
        if (expected == 0) return Array.Empty<BirTypeParameter>();
        if (source == null || source.Length != expected)
            throw new InvalidOperationException($"generic companion-extension receiver '{receiver}' has no exact type-parameter declarations");
        return source.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray();
    }

    static BirTypeParameter[] PhysicalReceiverTypeParameters(BirTypeParameter[] source) => source.Select((parameter, index) => {
        var copy = (BirTypeParameter)parameter.DeepClone(); copy.Name = "dotkt$receiver$" + index; copy.Variance = default; return copy;
    }).ToArray();

    static BirTypeParameter[] WrapperBlockTypeParameters(BirTypeParameter[] source, BirTypeParameter[] own)
    {
        var names = own.Select(parameter => parameter.Name.Value).ToHashSet(StringComparer.Ordinal);
        return source.Select((parameter, index) => {
            var copy = (BirTypeParameter)parameter.DeepClone();
            var name = "dotkt$receiver$" + index;
            while (!names.Add(name)) name += "$";
            copy.Name = name; copy.Variance = default;
            if (copy.Constraints.HasValue) copy.Constraints = copy.Constraints.Value.Select(constraint => RemapWrapperType(constraint, 0)).ToArray();
            return copy;
        }).ToArray();
    }

    static BirFunctionDeclaration WrapperImplementation(BirFunctionDeclaration core, string name, string coreName,
        string containerName, BirTypeParameter[] blockParameters, NullableRepresentationFrame receiverFrame)
    {
        var blockArity = blockParameters.Length;
        var wrapper = ExecutableLocalBindings.Instantiate(core);
        wrapper.Name = name;
        wrapper.LocalMethodDefinition = null;
        SetPhysicalOnlyIdentity(wrapper, core, "wrapper");
        wrapper.ExtensionWrapper = true;
        RemovePropertyIdentity(wrapper);
        wrapper.Generated = true; wrapper.Mods = new BirModifiers(); wrapper.InlineBir = default; wrapper.SuspendBridge = default;
        wrapper.LateinitQuery = default;
        wrapper.Lateinit = default;
        var own = core.TypeParams.OrEmpty();
        var block = WrapperBlockTypeParameters(blockParameters, own);
        wrapper.TypeParams = block.Concat(own.Select(parameter => {
            var copy = (BirTypeParameter)parameter.DeepClone();
            if (copy.Constraints.HasValue) copy.Constraints = copy.Constraints.Value.Select(constraint => RemapWrapperType(constraint, blockArity)).ToArray();
            return copy;
        })).ToArray();
        var ownFrame = core.NullableRepresentationFrame.OrDefault() ?? new NullableRepresentationFrame(own.Length, Array.Empty<int>());
        if (receiverFrame.PhysicalArity != blockArity || ownFrame.PhysicalArity != own.Length)
            throw new InvalidOperationException("Companion-extension declaration frame disagrees with its physical parameters");
        var frame = receiverFrame.Concat(ownFrame);
        wrapper.NullableRepresentationFrame = frame.RequiresMetadata ? OptionalField<NullableRepresentationFrame>.Of(frame) : default;
        foreach (var parameter in wrapper.Params.OrEmpty())
            if (parameter.Type.HasValue) parameter.Type = RemapWrapperType(parameter.Type.Value, blockArity);
        wrapper.Ret = RemapWrapperType(wrapper.Ret.Value, blockArity);
        var call = new BirCallStatic {
            Target = BirStaticTarget.Lowered(new TypeNode.Fqn(containerName), ownerType: new TypeNode.Fqn(containerName)),
            Method = coreName,
            Sig = wrapper.Params.OrEmpty().Select(parameter => parameter.Type.OrDefault()).ToArray(),
            Args = wrapper.Params.OrEmpty().Select(parameter => (IBirExpression)new BirLocal { Binding = parameter.Binding }).ToArray(),
            Ret = BirGraphValue.CopyType(wrapper.Ret.Value),
        };
        if (core.DeclarationId.HasValue) call.Target = call.Target.WithDeclarationId(core.DeclarationId);
        if (own.Length != 0) call.TypeArgs = Enumerable.Range(0, own.Length).Select(index => (TypeNode)new TypeNode.Tv("method", blockArity + index)).ToArray();
        wrapper.Body = SignatureValueTypes.IsUnitOrVoid(wrapper.Ret.Value)
            ? new IBirStatement[] { new BirExpressionStatement { Expr = call }, new BirReturn() }
            : new IBirStatement[] { new BirReturn { Value = call } };
        return wrapper;
    }

    // Storage stays in its original facade and initializer order. Direct field
    // operations already select it by SourceFieldId; only a field-only property
    // needs the new accessor bindings installed by MaterializeFieldBackedProperty.
    static string PrepareStorage(BirFieldDeclaration field, string receiver)
    {
        var stem = PhysicalRoot(receiver, field.CompanionSourceName.Value);
        var backing = stem + "$" + field.PropertyAssociation.Value + "$storage";
        field.Name = backing; field.Vis = "private"; field.Static = true;
        if (field.CompanionStorageReadOnly.Value && !field.Const.OrDefault()) field.InitOnly = true;
        field.CompanionStorageReadOnly = default;
        field.PropertyAssociation = default;
        RemoveCompanionFacts(field);
        return backing;
    }

    static void MaterializeFieldBackedProperty(PropertyParts parts, string owner, string receiver)
    {
        var field = parts.Field;
        var name = parts.SourceName;
        var type = BirGraphValue.CopyType(field.Type.Value);
        var visibility = field.Vis.OrDefault() ?? "public";
        if (!field.CompanionPropertyMutable.HasValue) throw new InvalidOperationException($"companion-extension storage '{owner}.{name}' has no val/var fact");
        var mutable = field.CompanionPropertyMutable.Value;
        var setterVisibility = mutable ? field.CompanionSetterVisibility.OrDefault()
            ?? throw new InvalidOperationException($"companion-extension var '{owner}.{name}' has no setter visibility") : null;
        var isConst = field.Const.OrDefault();
        var backing = PrepareStorage(field, receiver);
        field.CompanionPropertyMutable = default; field.CompanionSetterVisibility = default;
        IBirExpression read = isConst ? field.Init.HasValue ? (IBirExpression)((BirGraphValue)field.Init.Value).DeepClone()
                : throw new InvalidOperationException($"const companion-extension property '{name}' has no value")
            : field.Lateinit.OrDefault() ? LocalFieldDefinitions.Select(new BirLateinitGet {
                Sty = type, OwnerType = new TypeNode.Fqn(owner), Static = true, Name = backing, LateinitSourceName = name,
            }, field) : LocalFieldDefinitions.Select(new BirStaticFieldGet {
                Sty = type, OwnerType = new TypeNode.Fqn(owner), Name = backing,
            }, field);
        parts.Getter = Accessor(name, "get", visibility, new IBirStatement[] {
            new BirReturn { Value = OptionalField<IBirExpression>.Of(read) },
        }, Array.Empty<BirParameter>(), BirGraphValue.CopyType(type));
        // The property type now projects from the accessor, not the private storage.
        var contextCount = field.CtxFnType;
        field.CtxFnType = default;
        if (contextCount.HasValue)
        {
            parts.Getter.RetCtxFnType = contextCount;
            parts.Getter.RetKotlinType = field.KotlinType;
        }
        CallableVisibilityLowering.Copy(field, parts.Getter);
        if (field.CompanionGetterExplicitClrName.HasValue) parts.Getter.ExplicitClrName = field.CompanionGetterExplicitClrName;
        if (field.CompanionGetterDeclarationId.HasValue)
        {
            SelectAccessor(parts.Getter, field.CompanionGetterDeclarationId.Value);
            field.AnnotationBackingGetter = field.CompanionGetterDeclarationId;
            field.AnnotationBackingRole = "field";
        }
        if (mutable)
        {
            var value = new BirParameter { Name = "value", Type = BirGraphValue.CopyType(type) };
            parts.Setter = Accessor(name, "set", setterVisibility, new IBirStatement[] {
                new BirExpressionStatement { Expr = LocalFieldDefinitions.Select(new BirStaticFieldSet {
                    OwnerType = new TypeNode.Fqn(owner), Name = backing, Value = new BirLocal { Binding = value.Binding },
                }, field) },
            }, new[] { value }, new TypeNode.Fqn("kotlin.Unit"));
        }
        if (parts.Setter != null) {
            if (contextCount.HasValue)
            {
                parts.Setter.Params.Value[0].CtxFnType = contextCount;
                parts.Setter.Params.Value[0].KotlinType = field.KotlinType;
            }
            if (field.CompanionSetterExplicitClrName.HasValue) parts.Setter.ExplicitClrName = field.CompanionSetterExplicitClrName;
            if (field.CompanionSetterDeclarationId.HasValue) SelectAccessor(parts.Setter, field.CompanionSetterDeclarationId.Value);
            CallableVisibilityLowering.Copy(field, parts.Setter, setterVisibility);
        }
        field.CompanionGetterExplicitClrName = default; field.CompanionSetterExplicitClrName = default;
        field.CompanionGetterDeclarationId = default; field.CompanionSetterDeclarationId = default;

        // These accessors are born after source slot capture. The field
        // explicitly selects their declarations. Static storage introduces
        // no binders; a later wrapper must supply its own correspondence.
        void SelectAccessor(BirFunctionDeclaration accessor, string id)
        {
            accessor.DeclarationId = id;
            accessor.DeclarationSourceName = name;
            var origin = new SlotDeclarationOrigin(id, [], []);
            accessor.SlotSourceOrigin = new(origin, SlotSourceOccurrence.Return);
            var parameters = accessor.Params.OrEmpty();
            for (int i = 0; i < parameters.Length; ++i)
                parameters[i].SlotSourceOrigin = new(origin, new(i));
        }
    }

    static BirFunctionDeclaration Accessor(string name, string kind, string visibility, IBirStatement[] body,
        BirParameter[] parameters, TypeNode result) => new() {
        Name = name, PropertyName = name, PropertyAccessor = kind, Static = true, Override = false, Virtual = false,
        Abstract = false, SpecialName = false, Vis = visibility, Params = parameters, Ret = result, Body = body,
        Attrs = Array.Empty<BirAttribute>(),
    };

    static void PrepareImplementationAccessor(BirFunctionDeclaration accessor, string name, List<BirFunctionDeclaration> implementations)
    {
        accessor.Name = name; accessor.Static = true; accessor.Override = false; accessor.Virtual = false;
        accessor.Abstract = false; accessor.SpecialName = false;
        RemoveCompanionFacts(accessor);
        implementations.Add(accessor);
    }

    static BirFunctionDeclaration Signature(ReferenceMetadataIndex refs, BirFunctionDeclaration source, string name, BirAttribute marker, bool specialName)
    {
        var signature = (BirFunctionDeclaration)source.DeepClone();
        signature.LocalMethodDefinition = null;
        signature.Name = name; SetPhysicalOnlyIdentity(signature, source, "signature");
        signature.Static = true; signature.Override = false; signature.Virtual = false; signature.Abstract = false;
        signature.SpecialName = specialName; signature.BodyTerminates = true; signature.Mods = new BirModifiers();
        signature.Attrs = new[] { marker }; signature.Body = ThrowStubBody(refs);
        signature.RoundtripCallableVisibility = default;
        signature.RoundtripMemberOrigin = default;
        signature.LateinitQuery = default;
        signature.Lateinit = default;
        signature.Generated = default; signature.InlineBir = default; RemoveCompanionFacts(signature);
        return signature;
    }

    static void RemovePropertyIdentity(BirFunctionDeclaration value)
    {
        value.PropertyName = default; value.PropertyAccessor = default; value.PropertyAssociation = default;
    }
    static void RemoveCompanionFacts(BirFunctionDeclaration value)
    {
        value.CompanionReceiver = default; value.CompanionSourceName = default; value.CompanionMemberKind = default;
    }
    static void RemoveCompanionFacts(BirFieldDeclaration value)
    {
        value.CompanionReceiver = default; value.CompanionSourceName = default; value.CompanionMemberKind = default;
    }
    static void SetPhysicalOnlyIdentity(BirFunctionDeclaration target, BirFunctionDeclaration source, string role)
    {
        if (source.DeclarationId.HasValue) target.DeclarationId = DeclarationIdentityBinding.PhysicalOnlyId(source.DeclarationId.Value, role);
    }
    static IBirStatement[] ThrowStubBody(ReferenceMetadataIndex refs) => new IBirStatement[] { new BirThrow {
        Value = ClrMemberResolution.Authored(refs, new BirNewClr { Type = ClrMemberResolution.CoreOwner(refs, "System.NotSupportedException"),
            ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>() }),
    } };
    static BirAttribute ExtensionAttribute() => Attribute("System.Runtime.CompilerServices.ExtensionAttribute");
    // Local CIR names do not carry generic arity. The CLR marker must coexist
    // with an unrelated generic classifier that has the same unadorned name.
    internal const string LocalExtensionMarker = "<>dotkt$ExtensionMarker";
    sealed record ExtensionMarker(MemberRefNode Constructor)
    {
        internal BirAttribute Apply(string name)
        {
            var text = new TypeNode.Fqn("System.String");
            var attribute = new BirAttribute {
                Attr = new TypeNode.Fqn(Constructor == null ? LocalExtensionMarker : TargetRuntimeCapabilities.ExtensionMarkerName),
                ArgTypes = new TypeNode[] { text },
                Args = new IBirAttributeValue[] { new BirAttributeLiteral { Value = new BirLiteral.TextLiteral(name), Type = text } },
            };
            if (Constructor == null) attribute.LocalCtorIndex = 0;
            else
            {
                attribute.AttrExternal = true;
                attribute.AttrAssembly = Constructor.Assembly;
                attribute.MemberRef = BirMemberReference.FromPhysical(Constructor);
            }
            return attribute;
        }
    }
    static BirAttribute Attribute(string name, params BirAttributeLiteral[] arguments) => new() {
        Attr = new TypeNode.Fqn(name), ArgTypes = arguments.Select(argument => BirGraphValue.CopyType(argument.Type.Value)).ToArray(),
        Args = arguments.Cast<IBirAttributeValue>().ToArray(), AttrExternal = true, AttrAssembly = "System.Runtime",
    };
}
