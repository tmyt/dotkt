using System.Globalization;
using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using A = DotKt.Cir.AttributeArgument;

static partial class RoundtripMetadata
{
    internal static void PreferClrDefaultConstants(IReadOnlyList<BirFileDeclaration> files,
        ReferenceMetadataIndex references, ValueTypeOracle isValueType)
    {
        var types = files.SelectMany(file => file.Types.OrEmpty()).Where(type => type.Name.HasValue)
            .ToLookup(type => type.Name.Value, StringComparer.Ordinal);
        foreach (var file in files)
        {
            foreach (var method in file.Methods.OrEmpty()) Elide(method.Params.OrEmpty());
            foreach (var type in file.Types.OrEmpty())
            {
                foreach (var method in type.Methods.OrEmpty()) Elide(method.Params.OrEmpty());
                foreach (var constructor in type.Ctors.OrEmpty()) Elide(constructor.Params.OrEmpty());
            }
        }

        void Elide(BirParameter[] parameters)
        {
            // KotlinDefault identifies a semantic argument position; the
            // Constant row identifies the actual physical Param position.
            // Do not substitute the latter when lowering moved a slot.
            var claimed = parameters.SelectMany(parameter => parameter.Attrs.OrEmpty())
                .Where(IsCarrier).ToLookup(CarrierIndex);
            for (var i = 0; i < parameters.Length; i++)
            {
                var parameter = parameters[i];
                if (parameter.Default.OrDefault() is not { } constant ||
                    claimed[i].Take(2).ToArray() is not [var carrier] ||
                    !parameter.Attrs.OrEmpty().Any(attribute => ReferenceEquals(attribute, carrier)) ||
                    parameter.Attrs.OrEmpty().Any(ChangesClrConstant)) continue;
                if (Equivalent(parameter.Type.OrDefault(), constant, DefaultBirCarrier.Decode(carrier)))
                    parameter.Attrs = parameter.Attrs.Value.Where(attribute => !ReferenceEquals(attribute, carrier)).ToArray();
            }
        }

        bool Equivalent(TypeNode type, IBirAttributeValue constant, IBirExpression source)
        {
            var slot = DefaultSlot(type);
            if (constant is BirConstant { Value.Value: BirLiteral.NullLiteral } &&
                source is BirConstant { Value.Value: BirLiteral.NullLiteral })
                return HasClrNull(slot);
            if (constant is BirConstant { Value.HasValue: true } emitted &&
                source is BirConstant { Value.HasValue: true } literal &&
                TypeNodeDataEquality.Equal(slot, DefaultSlot(emitted.Type.OrDefault(), expression: true)) &&
                TypeNodeDataEquality.Equal(slot, DefaultSlot(literal.Type.OrDefault(), expression: true)))
            {
                var physical = TypedCirProjection.ProjectAttributeArgument(emitted);
                var recovered = AttributeProjection.Literal(literal.Value.Value, slot);
                // The reader refuses a primitive value whose metadata kind
                // does not match its CLR slot. Match that same rule here.
                return Equals(physical, recovered) &&
                    NativeAnnotationValues.Scalar(NativeAnnotationValues.PhysicalSlot(slot, static _ => null).Element,
                        ScalarAttributeValue(physical)) != null;
            }
            if (slot is not TypeNode.Fqn { Args: null or { Length: 0 } } nominal ||
                constant is not BirEnumValue physicalEnum || source is not BirEnumValue sourceEnum ||
                !SameNominal(nominal, physicalEnum.Type.OrDefault()) || !SameNominal(nominal, sourceEnum.Type.OrDefault()))
                return false;
            var local = Local(nominal);
            var definition = local as BirEnumDefinition;
            var reflected = local == null ? Referenced(nominal) : null;
            var storage = definition?.Underlying.OrDefault() is TypeNode.Fqn underlying
                ? ((TypeNode.Fqn)DefaultSlot(underlying)).Name
                : definition != null ? "System.Int32" : reflected is { IsEnum: true } ? reflected.GetEnumUnderlyingType().FullName : null;
            if (storage == null) return false;
            var physicalBits = EncodedEnum(physicalEnum, storage);
            if (physicalBits == null) return false;
            var sourceBits = sourceEnum.PhysicalValue.HasValue ? EncodedEnum(sourceEnum, storage)
                : DeclaredEnumValue(sourceEnum, definition, reflected, storage);
            return physicalBits == sourceBits;
        }

        IBirTypeDeclaration Local(TypeNode.Fqn nominal) => nominal.Assembly == null &&
            types[nominal.Name].Take(2).ToArray() is [var type] ? type : null;

        Type Referenced(TypeNode.Fqn nominal) => nominal.Assembly != null
            ? references?.ResolveRefTypeIn(nominal.Name, nominal.Assembly)
            : references?.DefinitionOf(nominal);

        bool HasClrNull(TypeNode type) => type switch
        {
            TypeNode.Array or TypeNode.Fn => true,
            // ReferenceMetadataReader reconstructs CLR null on a Nullable
            // struct as default(Nullable<T>), the same absent value.
            TypeNode.Nullable nullable => HasClrNull(DefaultSlot(nullable.Of)) ||
                nullable.Of is TypeNode.Fqn value && isValueType?.Invoke(value) == true,
            TypeNode.Fqn nominal when nominal.Name is "System.Object" or "System.String" => true,
            TypeNode.Fqn nominal when Local(nominal) is { } local => local is not BirEnumDefinition &&
                local.Base.OrDefault() is not TypeNode.Fqn { Name: "System.ValueType" or "System.Enum" } &&
                isValueType?.Invoke(nominal) != true,
            TypeNode.Fqn nominal => Referenced(nominal) is { IsValueType: false },
            _ => false,
        };

        bool ChangesClrConstant(BirAttribute attribute)
        {
            if (attribute.Attr.OrDefault() is not TypeNode.Fqn type) return false;
            if (type.Name is "System.Runtime.InteropServices.DefaultParameterValueAttribute" or
                "System.Runtime.CompilerServices.DecimalConstantAttribute" or
                "System.Runtime.CompilerServices.DateTimeConstantAttribute") return true;
            for (var owner = references?.BoundAttributeConstructor(attribute)?.DeclaringType; owner != null; owner = owner.BaseType)
                if (owner.FullName == "System.Runtime.CompilerServices.CustomConstantAttribute") return true;
            return false;
        }
    }

    static bool IsCarrier(BirAttribute attribute) =>
        attribute.Attr.OrDefault() is TypeNode.Fqn { Name: DefaultBirCarrier.AttributeName };

    static long CarrierIndex(BirAttribute attribute) => attribute.Args.OrEmpty().FirstOrDefault() is
        BirConstant { Value.Value: BirLiteral.IntegerLiteral index } ? index.Value : -1;

    static TypeNode DefaultSlot(TypeNode type, bool expression = false)
    {
        if (type is TypeNode.Mod modifier) return DefaultSlot(modifier.Of, expression);
        if (type is TypeNode.Oblivious oblivious) return DefaultSlot(oblivious.Of, expression);
        if (type is not TypeNode.Fqn nominal) return type;
        // A Kotlin primitive spelling is valid in an expression, but an actual
        // kotlin.Int TypeDef (as in the metadata stdlib) is not System.Int32.
        var canonical = expression ? BirTypeLowering.CanonicalExpressionResult(type)
            : BirTypeLowering.CanonicalPhysicalSlotType(type);
        if (canonical is not TypeNode.Fqn selected) return canonical;
        return selected with {
            Assembly = NativeAnnotationValues.IsPrimitiveAssembly(nominal.Assembly) &&
                NativeAnnotationValues.PhysicalSlot(selected, static _ => null).Supported ? null : nominal.Assembly,
        };
    }

    static bool SameNominal(TypeNode.Fqn owner, TypeNode type) => type is TypeNode.Fqn nominal &&
        nominal.Args is null or { Length: 0 } && owner.Name == nominal.Name &&
        (nominal.Assembly == null || owner.Assembly == nominal.Assembly);

    static string EncodedEnum(BirEnumValue value, string storage)
    {
        if (value.PhysicalValue.HasValue && value.Underlying.HasValue)
            return value.Underlying.Value == storage ? value.PhysicalValue.Value : null;
        return storage == "System.Int32" && value.Ordinal.HasValue
            ? value.Ordinal.Value.ToString(CultureInfo.InvariantCulture) : null;
    }

    static string DeclaredEnumValue(BirEnumValue source, BirEnumDefinition local, Type external, string storage)
    {
        if (local != null)
        {
            var matches = local.Entries.OrEmpty().Where(entry => source.Entry.HasValue
                ? entry.Name.OrDefault() == source.Entry.Value
                : source.Ordinal.HasValue && entry.Ordinal.HasValue && entry.Ordinal.Value == source.Ordinal.Value).Take(2).ToArray();
            if (matches is not [var literal]) return null;
            if (literal.PhysicalValue.HasValue && literal.Underlying.HasValue)
                return literal.Underlying.Value == storage ? literal.PhysicalValue.Value : null;
            return storage == "System.Int32" && literal.Ordinal.HasValue
                ? literal.Ordinal.Value.ToString(CultureInfo.InvariantCulture) : null;
        }
        return source.Entry.HasValue && external?.GetField(source.Entry.Value, BindingFlags.Public | BindingFlags.Static) is
            { IsLiteral: true } field && field.GetRawConstantValue() is IFormattable value
            ? value.ToString(null, CultureInfo.InvariantCulture) : null;
    }

    static object ScalarAttributeValue(A value) => value switch
    {
        A.BooleanValue item => item.Value,
        A.CharValue item => (char)item.Value,
        A.Int8Value item => item.Value,
        A.UInt8Value item => item.Value,
        A.Int16Value item => item.Value,
        A.UInt16Value item => item.Value,
        A.Int32Value item => item.Value,
        A.UInt32Value item => item.Value,
        A.Int64Value item => item.Value,
        A.UInt64Value item => item.Value,
        A.Float32Value item => BitConverter.Int32BitsToSingle(item.Bits),
        A.Float64Value item => BitConverter.Int64BitsToDouble(item.Bits),
        A.TextValue item => item.Value,
        _ => null,
    };
}
