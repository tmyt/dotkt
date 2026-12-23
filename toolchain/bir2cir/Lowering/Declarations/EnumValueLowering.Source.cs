using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class EnumValueLowering
{
    internal static bool Apply(BirFileDeclaration file, ReferenceMetadataIndex refs,
        IReadOnlyDictionary<string, (BirFieldDeclaration Name, BirFieldDeclaration Ordinal)> localRichFields, ISet<string> localBasicEnums,
        IReadOnlyDictionary<string, BasicEnumMetadata> localExplicitEnums, IReadOnlyDictionary<string, BasicEnumMetadata> localParseEnums,
        Func<string, string, string, int, bool, bool> selectsStdlib)
    {
        var runtimeLookup = false;
        Walk(file);
        return runtimeLookup;

        BirGraphValue Walk(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return node;
            node = Rewrite(node);
            node.VisitChildSlots(slot => slot.Replace(Walk(slot.Value)));
            return node;
        }
        BirGraphValue Rewrite(BirGraphValue node)
        {
            // The selected kotlin.Enum getter decides the role; a property merely spelled `name`/`ordinal` is not it.
            if (node is BirCallInstance call && call.Prop.OrDefault() == "get"
                && SelectedEnumProperty(call, selectsStdlib) is { } member
                && call.Args.HasValue && call.Args.Value.Length == 0 && call.Recv.HasValue && call.OwnerType.HasValue)
            {
                var declaration = DeclaringEnumForProperty(call, member);
                var owner = declaration ?? call.OwnerType.Value;
                if (member == "name" && declaration != null)
                    node = new BirEnumName { E = OptionalField<IBirExpression>.Of(Copy(call.Recv.Value)), Type = BirGraphValue.CopyType(declaration) };
                else if (owner is TypeNode.Fqn propertyEnum
                    && RichField(call.Recv.Value, propertyEnum, member == "name", refs, localRichFields) is { } field)
                    return field;
            }
            if (node is BirEnumValue { Entry.HasValue: true, PhysicalValue.IsPresent: false } value
                && value.Type.OrDefault() is TypeNode.Fqn entryOwner)
            {
                var entry = value.Entry.Value;
                if (entryOwner.DeclarationAssembly == null)
                {
                    if (localExplicitEnums.TryGetValue(entryOwner.Name, out var local)) Stamp(value, local);
                    // Basic and rich local enums are emitted with their declarations, not through a reference.
                    if (value.PhysicalValue.HasValue || localRichFields.ContainsKey(entryOwner.Name)
                        || localBasicEnums.Contains(entryOwner.Name)) return value;
                }
                if (refs.KotlinRichEnumEntryField(entryOwner, entry) is { } field)
                    return new BirStaticFieldGet { OwnerType = BirGraphValue.CopyType(entryOwner), Name = field.Name,
                        Ret = BirGraphValue.CopyType(entryOwner),
                        FieldRef = BirMemberReference.FromPhysical(refs.RichEnumFieldReference(field)) };
                if (refs.TryKotlinBasicEnum(entryOwner, out var metadata)) Stamp(value, metadata);
                else
                {
                    var physical = refs.ResolveNetEnumConstant(entryOwner, entry) ?? throw new InvalidOperationException(
                        $"bir2cir: enum entry '{entryOwner.Name}.{entry}' has no declaration in this module or its references");
                    value.Underlying = physical.Underlying; value.PhysicalValue = physical.Value;
                }
            }
            if (node is BirEnumParse { Type.HasValue: true, Arg.HasValue: true } parse)
            {
                if (parse.Type.Value is TypeNode.Fqn parseOwner
                    && ((parseOwner.DeclarationAssembly == null && localParseEnums.TryGetValue(parseOwner.Name, out var metadata))
                        || refs.TryKotlinBasicEnum(parseOwner, out metadata) || refs.TryNativeEnumEntries(parseOwner, out metadata)))
                    return ExplicitParse(refs, parseOwner, parse.Arg.Value, metadata);
                if (parse.Type.Value is TypeNode.Tv variable)
                {
                    runtimeLookup = true;
                    return RuntimeCall(variable, "kotlinEnumValueOf", parse.Arg.Value);
                }
            }
            var instance = node switch {
                BirEnumName name when name.E.HasValue && name.Type.HasValue => (name.E.Value, name.Type.Value, true),
                BirEnumOrdinal ordinal when ordinal.E.HasValue && ordinal.Type.HasValue => (ordinal.E.Value, ordinal.Type.Value, false),
                _ => ((IBirExpression)null, (TypeNode)null, false),
            };
            if (instance.Item2 is TypeNode.Fqn enumOwner)
            {
                var (receiver, _, nameOperation) = instance;
                if (RichField(receiver, enumOwner, nameOperation, refs, localRichFields) is { } field)
                    return field;
                if (nameOperation) return new BirObjectMethod { Method = "ToString", Recv = OptionalField<IBirExpression>.Of(Copy(receiver)) };
                var ordinalNode = (BirEnumOrdinal)node;
                ordinalNode.E = OrdinalOperand(receiver, enumOwner);
                if ((enumOwner.DeclarationAssembly == null && localExplicitEnums.TryGetValue(enumOwner.Name, out var metadata))
                    || refs.TryKotlinBasicEnum(enumOwner, out metadata))
                    ordinalNode.Values = ValuesValue(metadata);
                else if (enumOwner.DeclarationAssembly == null && localBasicEnums.Contains(enumOwner.Name)) ordinalNode.Type = default;
                else if (refs.TryNativeEnumEntries(enumOwner, out metadata)) ordinalNode.Values = ValuesValue(metadata);
            }
            if (node is BirEnumValues { Type.HasValue: true } values)
            {
                if (values.Type.Value is TypeNode.Fqn valuesOwner
                    && ((valuesOwner.DeclarationAssembly == null && localExplicitEnums.TryGetValue(valuesOwner.Name, out var metadata))
                        || refs.TryKotlinBasicEnum(valuesOwner, out metadata) || refs.TryNativeEnumEntries(valuesOwner, out metadata)))
                    values.Values = ValuesValue(metadata);
                if (values.Type.Value is TypeNode.Tv variable)
                {
                    runtimeLookup = true;
                    return RuntimeCall(variable, "kotlinEnumValues", null);
                }
            }
            return node;
        }
    }

    static IBirExpression Copy(IBirExpression value) => (IBirExpression)((BirGraphValue)value).DeepClone();

    internal static string SelectedEnumProperty(BirCallInstance call, Func<string, string, string, int, bool, bool> selectsStdlib)
        => call.DeclarationId.OrDefault() is not { } id ? null
            : selectsStdlib(id, "kotlin.Enum", "name", 0, false) ? "name"
            : selectsStdlib(id, "kotlin.Enum", "ordinal", 0, false) ? "ordinal" : null;

    static TypeNode DeclaringEnumForProperty(BirCallInstance call, string member)
    {
        if (!call.DeclarationId.HasValue || !call.Overrides.HasValue) return null;
        var declaration = call.Overrides.Value
            .Where(edge => edge.DeclarationId.OrDefault() == call.DeclarationId.Value
                && edge.Member.OrDefault() == member && edge.Kind.OrDefault() == "getter")
            .Select(edge => edge.Owner.OrDefault()).OfType<TypeNode.Fqn>()
            .SingleOrDefault(owner => owner is { Name: "kotlin.Enum", Args: [TypeNode.Fqn] });
        return declaration?.Args[0];
    }

    static BirFieldGet RichField(IBirExpression receiver, TypeNode.Fqn owner, bool name, ReferenceMetadataIndex refs,
        IReadOnlyDictionary<string, (BirFieldDeclaration Name, BirFieldDeclaration Ordinal)> localRichFields)
    {
        var result = new TypeNode.Fqn(name ? "kotlin.String" : "kotlin.Int");
        if (owner.DeclarationAssembly == null)
        {
            if (!localRichFields.TryGetValue(owner.Name, out var fields)) return null;
            var storage = name ? fields.Name : fields.Ordinal;
            return LocalFieldDefinitions.Select(new BirFieldGet {
                OwnerType = BirGraphValue.CopyType(owner), Recv = OptionalField<IBirExpression>.Of(Copy(receiver)),
                Name = storage.Name, Ret = result,
            }, storage);
        }
        return refs.KotlinRichEnumInstanceField(owner, name) is { } field
            ? new() { OwnerType = BirGraphValue.CopyType(owner), Recv = OptionalField<IBirExpression>.Of(Copy(receiver)),
                Name = field.Name, Ret = result, MemberRef = BirMemberReference.FromPhysical(refs.RichEnumFieldReference(field)) }
            : null;
    }

    static void Stamp(BirEnumValue value, BasicEnumMetadata metadata)
    {
        var physical = metadata.Entries.SingleOrDefault(entry => entry.Name == value.Entry.Value)
            ?? throw new InvalidOperationException($"bir2cir: enum '{((TypeNode.Fqn)value.Type.Value).Name}' has no trusted entry '{value.Entry.Value}'");
        value.Underlying = metadata.Underlying;
        value.PhysicalValue = physical.PhysicalValue;
    }

    static BirPhysicalEnumValue[] ValuesValue(BasicEnumMetadata metadata) => metadata.Entries.Select(entry => new BirPhysicalEnumValue {
        Ordinal = entry.Ordinal, Underlying = metadata.Underlying, PhysicalValue = entry.PhysicalValue,
    }).ToArray();

    static BirCast RuntimeCall(TypeNode.Tv variable, string method, IBirExpression argument)
    {
        var token = new BirClassReference { Type = BirGraphValue.CopyType(variable) };
        var any = new TypeNode.Fqn("kotlin.Any");
        var obj = new TypeNode.Fqn("System.Object");
        var semantic = new TypeNode.Fn(false, any, argument == null ? [any] : [any, new TypeNode.Fqn("kotlin.String")]);
        return new BirCast { Type = argument == null ? new TypeNode.Array(BirGraphValue.CopyType(variable)) : BirGraphValue.CopyType(variable),
            E = LocalRuntimeStaticCalls.KotlinCall("DotKt.Runtime.CompilerServices.EnumRuntimeKt", method,
                semantic, obj, argument == null ? [obj] : [obj, new TypeNode.Fqn("System.String")],
                argument == null ? [token] : [token, Copy(argument)]) };
    }

    static BirValueBlock ExplicitParse(ReferenceMetadataIndex refs, TypeNode.Fqn owner, IBirExpression argument, BasicEnumMetadata metadata)
    {
        // Kotlin valueOf admits an exact declared name, not Enum.Parse's numeric strings or flag combinations.
        // Bind the argument once and retain declaration order, including aliased physical constants.
        var name = "__enumParse$" + System.Threading.Interlocked.Increment(ref _parseTemp);
        var text = new TypeNode.Fqn("kotlin.String");
        IBirExpression result = new BirThrowExpression { Value = ClrMemberResolution.RuntimeConstruction(refs,
            "kotlin.IllegalArgumentException", new TypeNode[] { new TypeNode.Nullable(text) },
            new IBirExpression[] { new BirConstant { Type = text, Value = new BirLiteral.TextLiteral($"No enum constant {owner.Name}") } }) };
        foreach (var entry in metadata.Entries.Reverse())
            result = new BirConditional { Type = BirGraphValue.CopyType(owner),
                Cond = new BirObjectEquals { Lhs = new BirLocal { Name = name },
                    Rhs = new BirConstant { Type = text, Value = new BirLiteral.TextLiteral(entry.Name) } },
                Then = new BirEnumValue { Type = BirGraphValue.CopyType(owner), Entry = entry.Name, Ordinal = entry.Ordinal,
                    Underlying = metadata.Underlying, PhysicalValue = entry.PhysicalValue },
                Else = OptionalField<IBirExpression>.Of(result) };
        return new BirValueBlock { Type = BirGraphValue.CopyType(owner),
            Stmts = new IBirStatement[] { new BirVariable { Name = name, Type = text, Init = OptionalField<IBirExpression>.Of(Copy(argument)) } },
            Result = OptionalField<IBirExpression>.Of(result) };
    }
}
