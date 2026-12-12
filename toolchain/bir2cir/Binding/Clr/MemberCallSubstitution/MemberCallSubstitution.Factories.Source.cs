using System.IO;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class MemberCallSubstitution
{
    static IBirExpression FactoryClone(IBirExpression expression)
        => expression == null ? null : (IBirExpression)((BirGraphValue)expression).DeepClone();
    static TypeNode FactoryType(TypeNode type) => BirGraphValue.CopyType(type);
    static OptionalField<IBirExpression> FactoryExpression(IBirExpression expression)
        => expression == null ? OptionalField<IBirExpression>.Null : OptionalField<IBirExpression>.Of(expression);

    internal static IBirExpression TransformStorageField(BirFieldGet node)
    {
        if (node.Name.OrDefault() != "storage" || node.OwnerType.OrDefault() is not TypeNode.Fqn owner
            || !UnsignedArraySignedElem.TryGetValue(owner.Name, out var signedElement)) return null;
        return new BirCast { Type = new TypeNode.Array(new TypeNode.Fqn(signedElement)),
            E = FactoryExpression(FactoryClone(node.Recv.OrDefault())) };
    }

    internal static IBirExpression TransformStaticField(BirStaticFieldGet node, ReferenceMetadataIndex refs)
    {
        if (!node.ObjectValue.OrDefault() || node.OwnerType.OrDefault() is not TypeNode.Fqn owner
            || string.IsNullOrEmpty(owner.Name) || !refs.TryResolveClrOwner(owner, out _, out _)) return null;
        return new BirConstant { Type = new TypeNode.Fqn("object"), Value = new BirLiteral.NullLiteral() };
    }

    internal static IBirExpression TransformNew(BirNew node, ReferenceMetadataIndex refs)
    {
        if (node.Type.OrDefault() is not TypeNode.Fqn owner) return null;
        var arguments = node.Args.OrEmpty();
        // The sized form has already been consumed by ArrayConstructionLowering.
        // A surviving unsigned-array one-argument construction is its storage wrap.
        if (UnsignedArraySignedElem.ContainsKey(owner.Name)
            && BirTypeLowering.PrimArrayElem.TryGetValue(owner.Name, out var unsignedElement) && arguments.Length == 1)
            return new BirCast { Type = new TypeNode.Array(new TypeNode.Fqn(unsignedElement)),
                E = FactoryExpression(FactoryClone(arguments[0])) };
        var viaAlias = refs.TryResolveClrOwner(owner, out _, out var kind);
        if (!viaAlias)
        {
            if (refs.ResolveNetType(owner) == null) return null;
            kind = "class";
        }
        // Inline construction is identity, not a signed conversion: preserve bits.
        if (refs.IsInlineValueClass(owner.Name) && arguments.Length == 1) return FactoryClone(arguments[0]);
        if (kind is "struct" or "enum") return null;
        var target = viaAlias ? (TypeNode.Fqn)ClrOwnerType(refs, owner) : owner;
        BirCallBinding[] plan = null;
        var declared = node.ArgTypes.OrDefault();
        if (viaAlias && MapsAwayLoadFactor(declared, arguments.Length))
        {
            plan = MapAwayArguments(arguments, declared, 1, out arguments);
            declared = new[] { declared[0] };
        }
        var signature = CtorArgTypes(declared, arguments.Length);
        var actual = arguments.Select(FactoryClone).ToArray();
        if (viaAlias) CoerceCharSequenceCtorArgs(actual, signature);
        var lowered = new BirNewClr { Type = FactoryType(target), ArgTypes = signature, Args = actual,
            KotlinCollectionCopy = node.KotlinCollectionCopy,
            ConstructorNativeKey = node.ConstructorNativeKey,
            SourceClrBoundary = !viaAlias && refs.ResolveForeignProjectionType(owner) != null };
        if (viaAlias)
        {
            if (refs.IsKotlinHashStorageOwner(owner.Name)) KotlinHashStorageLowering.RequestComparer(lowered);
            // A terminal alias construction carries the CLR constructor its
            // expansion selected; any other alias construction selects it here.
            if (!node.ConstructorNativeKey.HasValue) lowered.ConstructorNativeKey = AliasConstructionKey(refs, node)
                ?? throw new InvalidOperationException($"bir2cir: alias construction of '{owner.Name}' selects no CLR constructor");
        }
        else if (!node.ConstructorNativeKey.HasValue) throw new InvalidOperationException(
            $"bir2cir: CLR construction of '{owner.Name}' carries no selected native constructor");
        // Only a projected CLR declaration keeps the authored native signature.
        if (!viaAlias && node.MemberSignature.HasValue)
            lowered.MemberSignature = node.MemberSignature.Value.Select(FactoryType).ToArray();
        return plan == null ? lowered : MaterialiseMappedArguments(plan, lowered, target);
    }

    // A Kotlin hash collection's (capacity, loadFactor) maps to the CLR
    // capacity constructor; the load factor is evaluated and dropped.
    static bool MapsAwayLoadFactor(TypeNode[] declared, int argumentCount) =>
        argumentCount == 2 && declared?.Length == 2
        && declared[1] is TypeNode.Fqn { Args: null, Name: "kotlin.Float" or "float" };

    // The CLR constructor an alias construction becomes, selected where the
    // alias is replaced: the alias's declared parameter vector (less a mapped-
    // away load factor) plus the comparer a Kotlin hash storage owner completes
    // it with. An identical vector wins; otherwise exactly one may accept it.
    // Null when the construction becomes no CLR constructor call, or when its
    // owner is neither an alias nor a CLR class the reference universe declares.
    internal static string AliasConstructionKey(ReferenceMetadataIndex refs, BirNew construction)
    {
        if (construction.Type.OrDefault() is not TypeNode.Fqn owner || AliasValueConstruction(refs, construction)
            || !refs.TryResolveClrOwner(owner, out _, out _) && !refs.TryReferenceTypeShape(owner, out _, out _, out _, out _)) return null;
        var target = ClrMemberResolution.AliasPhysicalOwner(refs, owner);
        var declared = construction.ArgTypes.OrDefault();
        var count = construction.Args.OrEmpty().Length;
        if (MapsAwayLoadFactor(declared, count)) { declared = new[] { declared[0] }; count = 1; }
        var signature = CharSequenceSnapshotSignature(CtorArgTypes(declared, count))
            .Select(type => ClrMemberResolution.AliasFrameApplication(refs, type)).ToArray();
        var trailing = refs.IsKotlinHashStorageOwner(owner.Name)
            ? new TypeNode[] { KotlinHashStorageLowering.ComparerSlot(target) } : [];
        return ClrMemberResolution.AliasConstructorKey(refs, target, signature.Concat(trailing).ToArray());
    }

    // An alias construction that becomes no CLR constructor call: an unsigned
    // array storage wrap, an inline value, or a struct or enum representation.
    internal static bool AliasValueConstruction(ReferenceMetadataIndex refs, BirNew construction)
    {
        if (construction.Type.OrDefault() is not TypeNode.Fqn owner) return false;
        var arity = construction.Args.OrEmpty().Length;
        return UnsignedArraySignedElem.ContainsKey(owner.Name) && BirTypeLowering.PrimArrayElem.ContainsKey(owner.Name) && arity == 1
            || refs.TryResolveClrOwner(owner, out _, out var kind)
                && (refs.IsInlineValueClass(owner.Name) && arity == 1 || kind is "struct" or "enum");
    }

    static TypeNode[] CtorArgTypes(TypeNode[] declared, int argumentCount)
    {
        if (declared == null)
            throw new InvalidDataException("bir2cir: malformed current `new` node: required `argTypes` is absent or is not an array");
        if (declared.Length != argumentCount)
            throw new InvalidDataException($"bir2cir: malformed current `new` node: `argTypes` count {declared.Length} does not match `args` count {argumentCount}");
        for (var index = 0; index < declared.Length; index++)
            if (declared[index] == null)
                throw new InvalidDataException($"bir2cir: malformed current `new` node: `argTypes[{index}]` is not a structured Type node");
        return declared.Select(FactoryType).ToArray();
    }

    static BirCallBinding[] MapAwayArguments(IBirExpression[] arguments, TypeNode[] types, int keep, out IBirExpression[] slots)
    {
        var bindings = new BirCallBinding[arguments.Length];
        slots = new IBirExpression[keep];
        for (var index = 0; index < arguments.Length; index++)
        {
            var expression = arguments[index];
            var id = CallEvalLowering.FreshBindingId();
            bindings[index] = new BirCallBinding { Id = id, Expr = FactoryExpression(FactoryClone(expression)),
                Stable = ValueStability.IsReReadable((expression as BirGraphNode)?.Tag,
                    expression is BirEnumValue { PhysicalValue.HasValue: true, Underlying.HasValue: true }) };
            if (index < types.Length && types[index] != null) bindings[index].Type = FactoryType(types[index]);
            if (index < keep) slots[index] = new BirBindingReference { Id = id };
        }
        return bindings;
    }

    static IBirExpression MaterialiseMappedArguments(BirCallBinding[] plan, BirGraphValue lowered, TypeNode type)
    {
        var (statements, replacements) = TypedCallEvalLowering.Materialise(plan, new[] { lowered }, "a mapped constructor", isValue: _isValue);
        var result = TypedCallEvalLowering.Substitute(lowered, replacements);
        AssertNoPlanVocabulary(result);
        return statements.Length == 0 ? (IBirExpression)result : new BirValueBlock {
            Type = FactoryType(type), Stmts = statements, Result = FactoryExpression((IBirExpression)result),
        };
    }

    internal static void AssertNoPlanVocabulary(BirGraphValue node)
    {
        node.Visit(value => {
            if (value is BirBindingReference)
                throw new InvalidOperationException("bir2cir: a locally-authored call plan binding was not resolved into its slot — the "
                    + "read is not on the emitted node's eager operand spine, so CallEvalLowering.Materialise "
                    + "could not inline it. Whatever now wraps the kept arguments needs an arm in "
                    + "CallEvalLowering.EagerKinds.");
        });
    }

    static void CoerceCharSequenceCtorArgs(IBirExpression[] arguments, TypeNode[] signature)
    {
        for (var index = 0; index < signature.Length && index < arguments.Length; index++)
            if (IsCharSequenceSlot(signature[index]))
            {
                arguments[index] = CharSeqStringLowering.Snapshot(arguments[index]);
                signature[index] = new TypeNode.Fqn("kotlin.String");
            }
    }

    // An alias constructor's CharSequence slot receives a String snapshot.
    static TypeNode[] CharSequenceSnapshotSignature(TypeNode[] signature) =>
        signature.Select(type => IsCharSequenceSlot(type) ? new TypeNode.Fqn("kotlin.String") : type).ToArray();

    static bool IsCharSequenceSlot(TypeNode type)
    {
        while (type is TypeNode.Nullable nullable) type = nullable.Of;
        return type is TypeNode.Fqn { Name: SharedSyntheticSynthesis.CharSeq or "kotlin.CharSequence" };
    }

    internal static IBirExpression TryFactorySubst(BirCallStatic node, ReferenceMetadataIndex refs,
        CollectionHelperBinding.CollectionSourceContext context)
    {
        var arguments = node.Args.OrEmpty();
        var typeArguments = node.TypeArgs.OrDefault();
        var declarationId = node.DeclarationId.OrDefault();
        _localFactories.TryGetValue(declarationId ?? "", out var local);
        string arrayKind, elementHint;
        if (local != null)
            (arrayKind, elementHint) = (local.ArrayKind, local.ArrayElementHint);
        else if (node.DeclarationReferencedFactory.OrDefault())
        {
            if (declarationId == null || !refs.TryDeclarationArrayFactory(declarationId, out arrayKind, out elementHint))
                throw new InvalidOperationException($"bir2cir: selected referenced declaration identity '{declarationId}' lost its factory binding");
        }
        else return null;
        if (arrayKind == null) return null;
        var arrayFrame = local != null ? local.Frame : refs.NullableMethodFrame(declarationId);
        TypeNode componentWitness = null;
        if (arrayFrame != null && typeArguments != null && arrayFrame.SourceArity == 1)
        {
            var role = arrayFrame.NullableElementIndices.Contains(0) ? NullableRepresentationFrame.Role.NullableElement
                : arrayFrame.ElementIndices.Contains(0) ? NullableRepresentationFrame.Role.Element : (NullableRepresentationFrame.Role?)null;
            if (role.HasValue) componentWitness = typeArguments[arrayFrame.Variable(new TypeNode.Tv("method", 0), role.Value).I];
            // An element slot describes how Kotlin can read/write a value. A
            // constructed reference component also has an ordinary CLR witness
            // for the allocation itself. Carry both to carrier projection.
            var ordinary = UnwrapNullableOblivious(typeArguments[arrayFrame.SourcePosition(0)]);
            TypeNode Allocation(TypeNode element) => element switch {
                TypeNode.Nullable n => new TypeNode.Nullable(Allocation(n.Of)),
                TypeNode.Oblivious o => new TypeNode.Oblivious(Allocation(o.Of)),
                TypeNode.Fqn { Args.Length: > 0 } view when ordinary is TypeNode.Fqn { Args.Length: > 0 } actual
                    && view.Name == actual.Name && view.Args.Any(arg => arg is TypeNode.Star) => actual,
                _ => element,
            };
            componentWitness = Allocation(componentWitness);
        }
        if (arrayKind == "sized")
        {
            var element = componentWitness ?? ArrayConstructionLowering.ArrayElementOf(node.Ret.OrDefault());
            return element == null || arguments.Length < 1 ? null : new BirNewArraySized {
                Elem = CanonicalArrayElem(element), Size = FactoryExpression(FactoryClone(arguments[0])),
            };
        }
        var wrapper = arguments.Length == 1 ? arguments[0] as BirNewArray : null;
        var resultElement = ArrayConstructionLowering.ArrayElementOf(node.Sty.OrDefault());
        var arrayElement = componentWitness ?? resultElement ?? (typeArguments is { Length: > 0 } ? typeArguments[0] : null)
            ?? wrapper?.Elem.OrDefault() ?? (elementHint == null ? null : new TypeNode.Fqn(elementHint));
        if (arrayElement == null) return null;
        var canonical = CanonicalArrayElem(arrayElement);
        if (wrapper == null && arguments.Length == 1)
        {
            var spread = arguments[0] is BirSpreadConcat existing ? (BirSpreadConcat)existing.DeepClone()
                : new BirSpreadConcat { Parts = new[] { new BirSpreadPart { Spread = true,
                    E = FactoryExpression(FactoryClone(arguments[0])) } } };
            spread.Elem = FactoryType(canonical);
            return spread;
        }
        return new BirNewArray { Elem = FactoryType(canonical), Elems = (wrapper?.Elems.OrEmpty() ?? Array.Empty<IBirExpression>()).Select(FactoryClone).ToArray() };
    }

    internal static BirSpreadConcat TransformSpread(BirSpreadConcat spread)
    {
        var element = CanonicalArrayElem(spread.Elem.OrDefault());
        spread.Elem = element == null ? OptionalField<TypeNode>.Null : OptionalField<TypeNode>.Of(element);
        return spread;
    }

    // A spread enumerates into the selected destination vector. Establish its
    // adapters only after carrier projection; the operand keeps its own ABI.
    internal static void BindSpreadOperands(BirGraphValue root, CollectionHelperBinding.CollectionSourceContext context,
        ValueTypeOracle isValue, ReferenceMetadataIndex refs)
    {
        if (root is IBirExecutablePayload) return;
        var nested = context.Extend(root);
        root.VisitChildren(child => BindSpreadOperands(child, nested, isValue, refs));
        if (root is BirSpreadConcat spread)
        {
            var element = spread.Elem.OrDefault();
            if (element is TypeNode.Fqn f && (isValue(f) || f.Name is "System.String" or "kotlin.String" or "string"))
                NormalizeSpreadParts(spread, element, nested, isValue, refs);
            else spread.LogicalSpreadOperands = true;
        }
    }

    static void NormalizeSpreadParts(BirSpreadConcat spread, TypeNode target, CollectionHelperBinding.CollectionSourceContext context,
        ValueTypeOracle isValue, ReferenceMetadataIndex refs)
    {
        foreach (var part in spread.Parts.OrEmpty())
        {
            if (!part.E.HasValue) continue;
            var operand = part.E.Value;
            var source = BirGraphStaticType.Surface(operand, context.Variables);
            if (part.Spread.OrDefault())
            {
                if (source is TypeNode.Fqn { Name: "System.Collections.Generic.IEnumerable", Args.Length: 1 } enumerable
                    && enumerable.Args[0].Equals(target)) continue;
                part.E = ValueElementIterableCoercion.CastElements(operand, target, ValueElementIterableCoercion.BindEnumerableCast(refs));
            }
            else
            {
                var physicalSource = source == null ? null : NullableGenericErasure.EraseNullableTv(source, isValue);
                if (physicalSource != null && physicalSource.Equals(target)) continue;
                part.E = new BirCast { Type = FactoryType(target), E = FactoryExpression(FactoryClone(operand)) };
            }
        }
    }

    internal static IBirExpression CompilerMetadataIntrinsicValue(string intrinsic, ReferenceMetadataIndex refs)
    {
        var definitions = intrinsic switch {
            "dotkt.collectionMapStorageTypes" => refs.KotlinMapStorageDefinitions(),
            "dotkt.equalityStorage.List" => refs.KotlinEqualityStorageDefinitions("List"),
            "dotkt.equalityStorage.Set" => refs.KotlinEqualityStorageDefinitions("Set"),
            "dotkt.equalityStorage.Map" => refs.KotlinEqualityStorageDefinitions("Map"),
            _ => null,
        };
        return definitions == null ? null : new BirNewArray { Elem = new TypeNode.Fqn("System.Type"),
            Elems = definitions.Select(name => (IBirExpression)new BirClassReference { Type = new TypeNode.Fqn(name) }).ToArray() };
    }
}
