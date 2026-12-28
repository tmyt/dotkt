using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using System.Globalization;
using System.Runtime.InteropServices;
using A = DotKt.Cir.AttributeArgument;

// The physical projection consumes an owning lowering graph. No JSON objects or
// text participate here; exact binding facts and opaque carrier bytes pass through.
sealed partial class TypedCirProjection(IReadOnlySet<string> emitted, BirTypeLowering.PhysicalTypeContext physicalTypes,
    bool release = false, HostedDefinitionOrigins origins = null)
{
    CallableFrame callableFrame;

    sealed class CallableFrame(TypedCirProjection projection, CallableFrame enclosing) : IDisposable
    {
        internal readonly Dictionary<BirLocalBinding, (CirStorageOperand Operand, bool Declared)> Slots =
            new(ReferenceEqualityComparer.Instance);
        internal HashSet<HostedDefinitionOrigins.Splice> InlineSplices;
        int nextLocal;

        internal (CirStorageOperand Operand, bool Declared) Reserve(BirLocalBinding binding)
        {
            if (Slots.TryGetValue(binding, out var slot)) return slot;
            slot = (new CirStorageOperand { Kind = CirStorageKind.Local, Index = nextLocal++ }, false);
            Slots.Add(binding, slot);
            return slot;
        }

        public void Dispose() => projection.callableFrame = enclosing;
    }

    CallableFrame EnterCallable(IReadOnlyList<BirParameter> parameters)
    {
        var scope = new CallableFrame(this, callableFrame);
        for (var index = 0; index < parameters.Count; index++)
            scope.Slots.Add(Require(parameters[index].Binding),
                (new CirStorageOperand { Kind = CirStorageKind.Argument, Index = index }, true));
        callableFrame = scope;
        return scope;
    }

    void ProjectInlineSplices(BirValueBlock value)
    {
        if (origins != null && value.HostedInlineSplices is { } splices && callableFrame is { } frame)
            (frame.InlineSplices ??= []).UnionWith(splices);
    }

    CallableFrame CurrentFrame => callableFrame
        ?? throw new InvalidOperationException("CIR local storage is outside an executable frame");

    // Projection order need not be emission order (e.g. constructor prologues).
    // A use can reserve a slot without declaring it; only the binder defines it.
    CirStorageOperand ProjectOperand(BirLocalBinding binding) => CurrentFrame.Reserve(binding).Operand;

    int ProjectLocalSlot(BirLocalBinding binding)
    {
        var frame = CurrentFrame;
        var (operand, declared) = frame.Reserve(binding);
        if (declared)
            throw new InvalidOperationException("CIR local binding is declared more than once in one executable frame");
        frame.Slots[binding] = (operand, true);
        return operand.Index;
    }

    internal static string TypeName(IBirTypeDeclaration type) => type switch {
        BirClassDefinition value => value.Name.OrDefault(),
        BirInterfaceDefinition value => value.Name.OrDefault(),
        BirEnumDefinition value => value.Name.OrDefault(),
        _ => throw new FormatException(),
    };

    static T Require<T>(OptionalField<T> value) => value.HasValue ? value.Value : throw new FormatException();

    static OptionalField<TResult> ProjectOptional<T, TResult>(OptionalField<T> value,
        Func<T, TResult> project, bool allowNull)
        => !value.IsPresent ? default : value.IsNull
            ? allowNull ? OptionalField<TResult>.Null : throw new FormatException()
            : OptionalField<TResult>.Of(project(value.Value));

    static void CheckSourceStamp(OptionalField<TypeNode> stamp, OptionalField<TypeNode> result)
    {
        if (stamp.HasValue && result.HasValue && !IrSanity.StampAgrees(stamp.Value, result.Value))
            throw new InvalidOperationException("Unconsumed stale physical result stamp");
    }

    IScalarValue ProjectExecutableLiteral(BirLiteral literal, TypeNode slot)
    {
        var scalarType = BirTypeLowering.LowerSlot(slot, physicalTypes, BirTypeLowering.PhysicalSlotRole.Value, force: true);
        return (IScalarValue)AttributeProjection.Literal(literal, scalarType);
    }

    internal static MemberRefNode ProjectMemberReference(BirMemberReference value)
    {
        if (value.LocalDelegateSlot.HasValue)
            throw new InvalidOperationException("A local delegate member must be projected through its definition slot");
        var member = new MemberRefNode(Require(value.Kind), Require(value.Assembly), Require(value.DeclaringType),
            Require(value.Name), Require(value.GenericArity), Require(value.ReturnType),
            value.CallingConvention.OrDefault(), value.ParameterTypes.OrDefault());
        member.Validate();
        return member;
    }

    static OptionalField<int> ProjectDelegateSlot(OptionalField<BirMemberReference> value, OptionalField<TypeNode> application)
    {
        if (value.OrDefault()?.LocalDelegateSlot is not int slot) return default;
        if (application.OrDefault() is not TypeNode.Fqn owner || owner != value.Value.DeclaringType.OrDefault())
            throw new InvalidOperationException("A local delegate operand disagrees with the selected declaring application");
        return slot;
    }

    static OptionalField<MemberRefNode> ProjectExternalDelegateMember(OptionalField<BirMemberReference> value) =>
        value.OrDefault()?.LocalDelegateSlot == null ? ProjectOptional(value, ProjectMemberReference, allowNull: false) : default;

    bool AdmitAttribute(BirAttribute attribute) => attribute.AttrExternal.OrDefault()
        || attribute.Attr.OrDefault() is TypeNode.Fqn { DeclarationAssembly: null } owner && emitted.Contains(owner.Name);

    AttributeApplication ProjectAttribute(BirAttribute attribute) => RoundtripMetadata.SelectCarrierTransport(new(
        Require(attribute.Attr), Require(attribute.ArgTypes), Require(attribute.Args).Select(ProjectAttributeArgument).ToArray(),
        attribute.AttrExternal.HasValue ? attribute.AttrExternal.Value : null, attribute.AttrAssembly.OrDefault(),
        attribute.MemberRef.HasValue ? ProjectMemberReference(attribute.MemberRef.Value) : null,
        attribute.NamedArgs.HasValue ? ProjectNamedAttributeArguments(attribute) : null,
        attribute.LocalCtorIndex.HasValue ? attribute.LocalCtorIndex.Value : null), release);

    static NamedAttributeArgument[] ProjectNamedAttributeArguments(BirAttribute attribute)
    {
        var arguments = attribute.NamedArgs.Value;
        // CLR has one custom-marshaler type string. The explicit string takes precedence over
        // MarshalTypeRef independently of the argument order. Leave the logical applications intact.
        var explicitMarshalerName = attribute.MemberRef.OrDefault() is { } constructor &&
            constructor.DeclaringType.OrDefault() is TypeNode.Fqn { Name: "System.Runtime.InteropServices.MarshalAsAttribute" } &&
            NativePseudoAnnotation.IsFrameworkAssembly(constructor.Assembly.OrDefault()) &&
            attribute.Args.OrEmpty() is [BirEnumValue { PhysicalValue.HasValue: true } code] &&
            code.PhysicalValue.Value == ((int)UnmanagedType.CustomMarshaler).ToString(CultureInfo.InvariantCulture) &&
            arguments.Any(argument => argument.Kind.OrDefault() == "field" && argument.Name.OrDefault() == "MarshalType");
        return arguments.Where(argument => !(explicitMarshalerName && argument.Kind.OrDefault() == "field" &&
                argument.Name.OrDefault() == "MarshalTypeRef"))
            .Select(argument => new NamedAttributeArgument(Require(argument.Kind), Require(argument.Name), Require(argument.Type),
                ProjectAttributeArgument(Require(argument.Value)))).ToArray();
    }

    internal static A ProjectAttributeArgument(IBirAttributeValue value) => value switch
    {
        BirOpaqueBytes bytes => new A.BytesValue(Require(bytes.Bytes), bytes.TokenOffsets.OrDefault(), bytes.TokenKeys.OrDefault()),
        // A declaration token names its final physical definition, not one constructed
        // storage use of it. Keep any ownership/nesting renames, omit use-site arguments.
        BirClassReference reference when reference.DefinitionToken.OrDefault() && reference.Type.OrDefault() is TypeNode.Fqn physical
            => new A.TypeValue(physical with { Args = null, Classifier = null }),
        BirClassReference reference => new A.TypeValue(Require(reference.Type)),
        BirNewArray array => new A.ArrayValue(Require(array.Elems).Select(ProjectAttributeArgument).ToArray(), array.Elem.OrDefault()),
        BirEnumValue constant => new A.EnumValue(constant.Underlying.OrDefault(), constant.PhysicalValue.OrDefault(),
            constant.Ordinal.HasValue ? constant.Ordinal.Value : null, constant.Type.OrDefault()),
        BirConstant constant => MetadataLiteral(constant.Value, constant.Type.OrDefault()),
        BirAttributeLiteral constant => MetadataLiteral(constant.Value, constant.Type.OrDefault()),
        _ => new A.UnencodableValue(),
    };

    static A MetadataLiteral(OptionalField<BirLiteral> literal, TypeNode type) => !literal.IsPresent
        ? new A.UnencodableValue() : literal.IsNull ? new A.NullValue() : AttributeProjection.Literal(literal.Value, type);
}
