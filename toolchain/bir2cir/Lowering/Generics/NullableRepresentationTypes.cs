using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using DotKt.Bir;
using DotKt.Bir.Lowering;

// The type operation used when materializing a declaration's explicit nullable frame. This does not choose
// declaration identities or discover frame demand; both are inputs. Original Kotlin types remain immutable.
sealed class NullableRepresentationTypes
{
    internal const string MethodFrameKey = "nullableRepresentationFrame";
    readonly NullableRepresentationFrame _owner;
    readonly NullableRepresentationFrame _method;
    readonly IReadOnlyDictionary<string, NullableRepresentationFrame> _types;
    readonly Func<TypeNode.Fqn, bool, NullableRepresentationFrame, TypeNode> _argumentHead;
    readonly GenericRepresentationPolicy _policy;
    readonly bool _retainPhysicalOrder;
    internal NullableRepresentationFrame OwnerFrame => _owner;
    internal NullableRepresentationFrame DispatchOwnerFrame { get; }
    internal NullableRepresentationFrame ApplicationOwnerFrame { get; }
    internal NullableRepresentationFrame MethodFrame => _method;
    internal bool NativeOwnerSlots { get; }
    internal NullableWitnessDemand Witnesses { get; }
    internal IReadOnlyDictionary<int, int> CapturedNullableOwners { get; init; }

    // A constructed target whose ordinary argument is constrained against
    // its nullable companion needs the two proofs from the same binder.
    TypeNode CapturedArgument(TypeNode argument) =>
        argument is TypeNode.Tv { Scope: "type" } variable
            && CapturedNullableOwners?.TryGetValue(variable.I, out var index) == true
            ? variable with { Scope = "method", I = index } : argument;

    TypeNode TargetArgument(NullableRepresentationFrame frame, NullableRepresentationFrame.Slot slot, TypeNode argument) =>
        slot.Representation == NullableRepresentationFrame.Role.Ordinary && frame.NullableIndices.Contains(slot.SourceIndex)
            ? CapturedArgument(argument) : argument;

    internal static bool IsDeclarationReturn(string kind, TypeNode result, TypeNode stamp) =>
        kind is "callStatic" or "callInstance" && !(stamp != null && stamp.Equals(result));

    public NullableRepresentationTypes(NullableRepresentationFrame owner, NullableRepresentationFrame method,
        IReadOnlyDictionary<string, NullableRepresentationFrame> types,
        Func<TypeNode.Fqn, bool, NullableRepresentationFrame, TypeNode> argumentHead = null,
        GenericRepresentationPolicy policy = null, NullableRepresentationFrame dispatchOwnerFrame = null,
        NullableRepresentationFrame applicationOwnerFrame = null, bool nativeOwnerSlots = false,
        bool retainPhysicalOrder = false, NullableWitnessDemand witnesses = null)
    {
        _owner = owner;
        DispatchOwnerFrame = dispatchOwnerFrame ?? owner;
        ApplicationOwnerFrame = applicationOwnerFrame ?? owner;
        _method = method;
        _types = types;
        _argumentHead = argumentHead;
        _policy = policy;
        _retainPhysicalOrder = retainPhysicalOrder;
        NativeOwnerSlots = nativeOwnerSlots;
        Witnesses = witnesses;
    }

    public TypeNode[] CloseMethod(NullableRepresentationFrame declaration, IReadOnlyList<TypeNode> arguments,
        IReadOnlySet<int> qualifiedReified = null) => declaration.Close(arguments, (slot, argument) =>
            slot.Representation == NullableRepresentationFrame.Role.Ordinary && qualifiedReified?.Contains(slot.SourceIndex) == true
                ? NonNullArgument(argument)
                : ArgumentForRole(TargetArgument(declaration, slot, argument), slot.Representation));

    // Reification sees the selected non-null type, not the CLR slot that held
    // the caller's original T. This type witness is independent of array storage.
    internal TypeNode NonNullArgument(TypeNode type) => TypedExecutableFrames.DefinitelyNotNullApplication(type) switch {
        TypeNode.Tv v => (v.Scope == "type" ? _owner : _method).Variable(v, NullableRepresentationFrame.Role.NonNull),
        var concrete => Argument(concrete),
    };

    public TypeNode Slot(TypeNode type) => Rewrite(type, NullableGenericErasure.Pos.Slot);

    internal static NullableRepresentationFrame DeclarationMethodFrame(JsonObject declaration) =>
        declaration[MethodFrameKey] is JsonValue value && value.TryGetValue<string>(out var encoded)
            ? NullableRepresentationFrame.Read(JsonNode.Parse(encoded)) : null;
    public TypeNode Argument(TypeNode type) => Rewrite(type, NullableGenericErasure.Pos.Argument);
    public TypeNode StorageArgument(TypeNode type) => Rewrite(type, NullableGenericErasure.Pos.Argument, storage: true);
    internal TypeNode StorageConstraint(TypeNode.Fqn bound) =>
        _policy?.StorageConstraint(bound) is { } constraint ? Argument(constraint) : null;
    public bool IsNativeField(BirGraphValue node) => _policy?.IsNativeField(node) == true;
    public TypeNode ArgumentForRole(TypeNode type, NullableRepresentationFrame.Role role) => role switch {
        NullableRepresentationFrame.Role.Ordinary => Argument(type),
        NullableRepresentationFrame.Role.Nullable => NullableArgument(type),
        NullableRepresentationFrame.Role.Storage => StorageArgument(type),
        NullableRepresentationFrame.Role.NullableStorage => NullableStorageArgument(type),
        NullableRepresentationFrame.Role.Element => ElementArgument(type),
        NullableRepresentationFrame.Role.NullableElement => NullableElementArgument(type),
        NullableRepresentationFrame.Role.NonNullElement => NonNullElementArgument(type),
        NullableRepresentationFrame.Role.NonNull => NonNullArgument(type),
        _ => throw new InvalidOperationException("Unknown representation argument role"),
    };

    // Keep native array/function witnesses intact. Only a Kotlin-owned constructed
    // classifier uses its existential face in Kotlin element storage.
    internal TypeNode ElementArgument(TypeNode type) => type switch {
        TypeNode.Tv { DefinitelyNotNull: true } v => NonNullElementArgument(v),
        TypeNode.Tv v => (v.Scope == "type" ? _owner : _method).Variable(v, NullableRepresentationFrame.Role.Element),
        TypeNode.Nullable n => NullableElementArgument(n.Of),
        TypeNode.Oblivious o => new TypeNode.Oblivious(ElementArgument(o.Of)),
        TypeNode.Projection p => p with { Of = ElementArgument(p.Of) },
        TypeNode.Array a => Argument(FinalizeElementStorage(a, ArrayStorage)),
        TypeNode.Fqn f => Named(f, NullableGenericErasure.Pos.Argument, storage: true),
        _ => Argument(type),
    };

    TypeNode NonNullElementArgument(TypeNode type) => TypedExecutableFrames.DefinitelyNotNullApplication(type) switch {
        TypeNode.Tv v => (v.Scope == "type" ? _owner : _method).Variable(v, NullableRepresentationFrame.Role.NonNullElement),
        TypeNode.Projection p => p with { Of = NonNullElementArgument(p.Of) },
        var concrete => ElementArgument(concrete),
    };

    // An inline substitution can expose an open array after the declaration's
    // element companion was selected. Finish that same role before fresh native
    // storage is bound; an already concrete/native element remains unchanged.
    TypeNode.Fqn ArrayStorage() => _policy?.ArrayStorageType
        ?? throw new InvalidOperationException("Array storage requires the configured CLR platform");

    internal static TypeNode FinalizeElementStorage(TypeNode type, Func<TypeNode.Fqn> arrayStorage) => type switch {
        TypeNode.Nullable n => n with { Of = FinalizeElementStorage(n.Of, arrayStorage) },
        TypeNode.Oblivious o => o with { Of = FinalizeElementStorage(o.Of, arrayStorage) },
        TypeNode.Projection p => p with { Of = FinalizeElementStorage(p.Of, arrayStorage) },
        TypeNode.Array a when GenericArrayStorageLowering.NeedsStorage(a, hasVariableWitness: true) => arrayStorage(),
        _ => type,
    };
    TypeNode NullableElementArgument(TypeNode type) => type switch {
        TypeNode.Nullable n => NullableElementArgument(n.Of), TypeNode.Oblivious o => NullableElementArgument(o.Of),
        TypeNode.Projection p => p with { Of = NullableElementArgument(p.Of) },
        TypeNode.Tv v => (v.Scope == "type" ? _owner : _method).Variable(v, NullableRepresentationFrame.Role.NullableElement),
        _ => new TypeNode.Nullable(ElementArgument(type)),
    };

    public TypeNode NullableArgument(TypeNode type) => NullableArgument(type, storage: false);
    public TypeNode NullableStorageArgument(TypeNode type) => NullableArgument(type, storage: true);

    static TypeNode NonNullableCore(TypeNode type)
    {
        while (type is TypeNode.Nullable or TypeNode.Oblivious)
            type = type is TypeNode.Nullable nullable ? nullable.Of : ((TypeNode.Oblivious)type).Of;
        return type;
    }

    TypeNode NullableArgument(TypeNode type, bool storage) =>
        Rewrite(new TypeNode.Nullable(NonNullableCore(type)), NullableGenericErasure.Pos.Argument, storage);

    public TypeNode Rewrite(TypeNode type, NullableGenericErasure.Pos position) => Rewrite(type, position, storage: false);

    TypeNode Rewrite(TypeNode type, NullableGenericErasure.Pos position, bool storage)
    {
        // Another CLR declaration owns this complete signature; its variables are not this lexical frame.
        // Preserve it until exact member binding has captured the foreign declaration (including NRT T?).
        // NullableGenericErasure owns the later physical projection; doing it here destroys member identity.
        if (position == NullableGenericErasure.Pos.Bound)
            return type;
        if (type is TypeNode.Fqn { Name: BirTypeLowering.PointerIntrinsicFqn or FunctionPointerVocabulary.Pointer }) return type;
        if (type is TypeNode.Nullable { Of: TypeNode.Tv variable })
        {
            if (position == NullableGenericErasure.Pos.Slot) return new TypeNode.Fqn("object");
            if (!storage) variable = (TypeNode.Tv)CapturedArgument(variable);
            var frame = variable.Scope switch {
                "type" => _owner,
                "method" => _method,
                _ => throw new InvalidOperationException("Unknown nullable representation scope"),
            };
            return (frame ?? throw new InvalidOperationException("Missing nullable representation frame"))
                .Variable(variable, storage ? NullableRepresentationFrame.Role.NullableStorage : NullableRepresentationFrame.Role.Nullable);
        }
        // An alias's owner variable denotes the native CLR argument even when its
        // Kotlin helper body needs a separate storage representation. That demand
        // must not retarget the native scalar slot; method-owned variables remain
        // independent, and explicit storage applications still close their role.
        if (type is TypeNode.Tv storageVariable && (storage
            || position == NullableGenericErasure.Pos.Slot
                && !(storageVariable.Scope == "type" && NativeOwnerSlots)
                && (storageVariable.Scope == "type" ? _owner : _method)?.StorageIndices.Contains(storageVariable.I) == true))
        {
            var frame = storageVariable.Scope == "type" ? _owner : storageVariable.Scope == "method" ? _method
                : throw new InvalidOperationException("Unknown storage representation scope");
            return (frame ?? throw new InvalidOperationException("Missing storage representation frame"))
                .Variable(storageVariable, NullableRepresentationFrame.Role.Storage);
        }
        // This pass allocates open nullable frames, not concrete value boxing. Keep concrete V? intact until
        // NullableGenericErasure runs after reified nullability witnesses have consumed the source argument.
        return type switch {
            TypeNode.Tv { Scope: "type" } ownerVariable when _owner != null =>
                ownerVariable with { I = _owner.SourcePosition(ownerVariable.I) },
            TypeNode.Tv { Scope: "method" } methodVariable when _method != null =>
                methodVariable with { I = _method.SourcePosition(methodVariable.I) },
            TypeNode.Nullable nullable => new TypeNode.Nullable(Rewrite(nullable.Of, position, storage)),
            TypeNode.Oblivious oblivious => new TypeNode.Oblivious(Rewrite(oblivious.Of, position, storage)),
            TypeNode.Projection projection => new TypeNode.Projection(projection.Variance, Rewrite(projection.Of, position, storage)),
            TypeNode.Fqn named => Named(named, position, storage),
            // The storage companion names an array value, not its allocation's
            // exact component witness. Close it consistently for open and closed
            // arguments; otherwise G<Array<T>> and G<Array<Int>> disagree after
            // the former's value slot becomes System.Array.
            TypeNode.Array { SzArray: true, Rank: 1 } when storage => ArrayStorage(),
            TypeNode.Array array => new TypeNode.Array(Argument(array.Elem), array.Rank, array.SzArray),
            // A managed reference denotes an exact CLR location. Its element
            // follows the ordinary/native argument frame, not a value slot's
            // independently demanded storage companion.
            TypeNode.ByRef byRef => new TypeNode.ByRef(NativeReferent(byRef.Of)),
            TypeNode.Fn function => function with {
                Ret = Argument(function.Ret), Params = function.Params.Select(Slot).ToArray(),
                Recv = function.Recv == null ? null : Slot(function.Recv), Ctx = function.Ctx?.Select(Slot).ToArray(),
            },
            _ => type,
        };
    }

    TypeNode NativeReferent(TypeNode source) => source switch {
        TypeNode.Tv => Argument(source),
        TypeNode.Oblivious { Of: TypeNode.Tv } platform => new TypeNode.Oblivious(Argument(platform.Of)),
        // Preserve the existing scalar nullable and constructed referent rules;
        // ordinary T is the only new value/storage distinction at this boundary.
        _ => Slot(source),
    };

    TypeNode Named(TypeNode.Fqn source, NullableGenericErasure.Pos position, bool storage)
    {
        var arguments = source.Args;
        var frame = source.DeclarationAssembly == null
            ? _types.GetValueOrDefault(source.Name) : _policy?.ScopedApplicationFrame(source, _retainPhysicalOrder);
        TypeNode MapArgument(TypeNode type, NullableRepresentationFrame.Role role) =>
            ArgumentForRole(type, _policy?.ApplicationRole(source, role) ?? role);
        var mapped = source with {
            Args = arguments == null ? null
                : frame != null
                    ? frame.Close(arguments, (slot, type) => MapArgument(
                        TargetArgument(frame, slot, type), slot.Representation))
                    : arguments.Select(type => MapArgument(type, NullableRepresentationFrame.Role.Ordinary)).ToArray(),
        };
        if (position != NullableGenericErasure.Pos.Argument) return mapped;
        // The declaring binding supplies its concrete head projection. A frame can map open variables on its
        // own, but cannot derive storage heads from the spelling/layout of an already-lowered ordinary type.
        if (_argumentHead != null) return _argumentHead(mapped, storage, frame);
        if (_policy != null) return _policy.ProjectArgumentHead(mapped, storage);
        if (storage) throw new InvalidOperationException("Concrete storage argument has no declaration-owned projection");
        return mapped;
    }

    public static void SelfTest()
    {
        static void Equal(TypeNode actual, TypeNode expected, string name)
        {
            if (actual != expected) throw new InvalidOperationException("Nullable representation type self-test: " + name);
        }
        var owner = new NullableRepresentationFrame(1, new[] { 0 });
        var method = new NullableRepresentationFrame(2, new[] { 1 });
        var types = new Dictionary<string, NullableRepresentationFrame> {
            ["Exchange"] = owner, ["Box"] = new NullableRepresentationFrame(1, Array.Empty<int>()),
        };
        var mapping = new NullableRepresentationTypes(owner, method, types);
        var tv = new TypeNode.Tv("type", 0);
        var mv = new TypeNode.Tv("method", 1);
        var tn = new TypeNode.Tv("type", 1);
        var mn = new TypeNode.Tv("method", 2);
        var text = new TypeNode.Fqn("kotlin.String");
        var integer = new TypeNode.Fqn("kotlin.Int");
        var obj = new TypeNode.Fqn("object");
        TypeNode Box(TypeNode type) => new TypeNode.Fqn("Box", new[] { type });
        var classifier = new TypeNode.SourceClassifier("sample", new[] { "Owner" }, "Box");
        var named = new TypeNode.Fqn("sample.Owner.Box", new[] { text }) { Classifier = classifier };
        if (((TypeNode.Fqn)mapping.Argument(named)).Classifier != classifier)
            throw new InvalidOperationException("Nullable representation type self-test: source classifier");
        Equal(mapping.Slot(Box(new TypeNode.Nullable(tv))), Box(tn), "owner nullable argument");
        Equal(mapping.Slot(Box(new TypeNode.Nullable(mv))), Box(mn), "method nullable argument");
        Equal(mapping.Slot(Box(new TypeNode.Nullable(text))), Box(new TypeNode.Nullable(text)), "native reference argument");
        Equal(mapping.Slot(Box(new TypeNode.Nullable(integer))), Box(new TypeNode.Nullable(integer)), "deferred concrete nullable argument");
        Equal(mapping.Slot(new TypeNode.Nullable(integer)), new TypeNode.Nullable(integer), "native nullable scalar");
        Equal(mapping.Slot(new TypeNode.ByRef(new TypeNode.Nullable(tv))), new TypeNode.ByRef(obj), "direct ref scalar");
        Equal(mapping.Slot(new TypeNode.ByRef(Box(tv))), new TypeNode.ByRef(Box(tv)), "exact invariant ref referent");
        Equal(mapping.Slot(new TypeNode.Array(new TypeNode.Nullable(tv))), new TypeNode.Array(tn), "array element frame");
        Equal(mapping.NullableArgument(new TypeNode.Nullable(tv)), tn, "nullable idempotence");
        Equal(mapping.NullableArgument(new TypeNode.Oblivious(tv)), tn, "nullable platform type argument");
        Equal(mapping.Slot(new TypeNode.Fqn("Exchange", new TypeNode[] { tv })),
            new TypeNode.Fqn("Exchange", new TypeNode[] { tv, tn }), "transitive owner frame");
        Equal(mapping.Slot(new TypeNode.Fqn("Exchange", new TypeNode[] { new TypeNode.Nullable(tv) })),
            new TypeNode.Fqn("Exchange", new TypeNode[] { tn, tn }), "already nullable construction");
        var closed = mapping.CloseMethod(owner, new TypeNode[] { integer });
        Equal(closed[0], integer, "method ordinary argument");
        Equal(closed[1], new TypeNode.Nullable(integer), "method nullable argument before concrete erasure");
        var foreign = new TypeNode.Fqn("Foreign", new TypeNode[] { new TypeNode.Nullable(integer) });
        Equal(mapping.Rewrite(foreign, NullableGenericErasure.Pos.Bound), foreign, "foreign fixed nullable construction");
        Equal(mapping.Rewrite(new TypeNode.Nullable(tv), NullableGenericErasure.Pos.Bound),
            new TypeNode.Nullable(tv), "foreign nullable variable declaration before exact binding");
        var function = new TypeNode.Fn(false, Box(new TypeNode.Nullable(mv)), new[] { new TypeNode.Nullable(integer) },
            text, "delegate.family", new[] { text });
        Equal(mapping.Slot(function), new TypeNode.Fn(false, Box(mn), function.Params, text, "delegate.family", function.Ctx),
            "delegate parameter and family ownership");
        var roleFrame = new NullableRepresentationFrame(1, new[] { 0 }, storageIndices: new[] { 0 },
            nullableStorageIndices: new[] { 0 });
        var roleTypes = new Dictionary<string, NullableRepresentationFrame> {
            ["RoleStore"] = roleFrame,
            ["kotlin.collections.Collection"] = new NullableRepresentationFrame(1, new[] { 0 }),
        };
        static TypeNode ProjectArgumentHead(TypeNode.Fqn source, bool storage, NullableRepresentationFrame declaration) =>
            source.Name == "kotlin.collections.Collection"
                ? new TypeNode.Fqn(storage ? "System.Collections.Generic.ICollection"
                    : "System.Collections.Generic.IReadOnlyCollection", declaration.OrdinaryArguments(source.Args))
                : source;
        using var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location]);
        var roles = new NullableRepresentationTypes(roleFrame, roleFrame, roleTypes, ProjectArgumentHead,
            new GenericRepresentationPolicy(refs.Vocabulary.Aliases, refs));
        var ownerSource = new TypeNode.Tv("type", 0);
        var methodSource = new TypeNode.Tv("method", 0);
        Equal(roles.StorageArgument(ownerSource), new TypeNode.Tv("type", 2), "scoped owner storage argument");
        Equal(roles.StorageArgument(methodSource), new TypeNode.Tv("method", 2), "scoped method storage argument");
        var arrayStorage = refs.ArrayStorageType;
        Equal(roles.StorageArgument(new TypeNode.Array(ownerSource)), arrayStorage,
            "open array storage is independent of its component witness");
        Equal(roles.StorageArgument(new TypeNode.Array(text)), arrayStorage,
            "closed array storage agrees with open generic closure");
        Equal(roles.NullableStorageArgument(new TypeNode.Array(text)), new TypeNode.Nullable(arrayStorage),
            "nullable array storage keeps only the array's nullability");
        Equal(roles.Argument(new TypeNode.Array(text)), new TypeNode.Array(text),
            "ordinary array witness is still exact");
        var arrayFrame = new NullableRepresentationFrame(1, [], elementIndices: [0],
            nullableElementIndices: [0], nonNullElementIndices: [0], nonNullIndices: [0]);
        var arrayRoles = new NullableRepresentationTypes(arrayFrame, arrayFrame, roleTypes, ProjectArgumentHead,
            new GenericRepresentationPolicy(refs.Vocabulary.Aliases, refs));
        var nonNull = methodSource with { DefinitelyNotNull = true };
        var nullable = new TypeNode.Nullable(integer);
        var closedArrayRoles = arrayRoles.CloseMethod(arrayFrame, [nullable]);
        if (!closedArrayRoles.SequenceEqual(new TypeNode[] { nullable, nullable, nullable, integer, integer }))
            throw new InvalidOperationException("Non-null element closure did not preserve ordinary and nullable component roles");
        Equal(arrayRoles.Argument(new TypeNode.Array(methodSource)), new TypeNode.Array(methodSource),
            "ordinary array classification keeps the ordinary component");
        Equal(arrayRoles.ElementArgument(new TypeNode.Nullable(nonNull)), new TypeNode.Tv("method", 2),
            "nullable element witness overrides qualification");
        Equal(arrayRoles.ElementArgument(nonNull), new TypeNode.Tv("method", 3) { DefinitelyNotNull = true },
            "non-null element witness");
        Equal(arrayRoles.NonNullArgument(nonNull), new TypeNode.Tv("method", 4) { DefinitelyNotNull = true },
            "reified qualification does not substitute an element-storage witness");
        Equal(roles.Slot(new TypeNode.ByRef(methodSource)), new TypeNode.ByRef(methodSource),
            "native ref scalar retains its logical CLR frame");
        Equal(roles.Slot(new TypeNode.ByRef(new TypeNode.Nullable(methodSource))), new TypeNode.ByRef(obj),
            "native ref nullable scalar retains its existing representation");
        Equal(roles.NullableStorageArgument(methodSource), new TypeNode.Tv("method", 3), "method nullable-storage argument");
        Equal(roles.StorageArgument(new TypeNode.Nullable(ownerSource)), new TypeNode.Tv("type", 3),
            "storage of nullable source chooses nullable-storage");
        var roleClosure = roles.CloseMethod(roleFrame, new TypeNode[] { new TypeNode.Nullable(ownerSource) });
        if (!roleClosure.SequenceEqual(new TypeNode[] {
            new TypeNode.Tv("type", 1), new TypeNode.Tv("type", 1),
            new TypeNode.Tv("type", 3), new TypeNode.Tv("type", 3),
        })) throw new InvalidOperationException("Nullable role closure interpreted physical companions as source variables");
        Equal(roles.Slot(new TypeNode.Array(ownerSource)), new TypeNode.Array(ownerSource),
            "native array uses the ordinary source variable");
        Equal(roles.Slot(new TypeNode.Fqn("RoleStore", new TypeNode[] { methodSource })),
            new TypeNode.Fqn("RoleStore", Enumerable.Range(0, 4).Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray()),
            "constructed type closes every declared representation role");
        var semanticCollection = new TypeNode.Fqn("kotlin.collections.Collection", new TypeNode[] { text });
        var rootCollection = new TypeNode.Fqn("System.Collections.Generic.IReadOnlyCollection", new TypeNode[] { text });
        var storageCollection = new TypeNode.Fqn("System.Collections.Generic.ICollection", new TypeNode[] { text });
        var concreteClosure = roles.CloseMethod(roleFrame, new TypeNode[] { semanticCollection });
        if (!concreteClosure.SequenceEqual(new TypeNode[] {
            rootCollection, new TypeNode.Nullable(rootCollection), storageCollection, new TypeNode.Nullable(storageCollection),
        })) throw new InvalidOperationException("Closed representation roles lost their declaration-owned head projection");
        Equal(roles.Slot(new TypeNode.Array(semanticCollection)), new TypeNode.Array(rootCollection),
            "array element consumes ordinary head projection");
        Equal(roles.Rewrite(new TypeNode.Fqn("Foreign", new TypeNode[] { semanticCollection }), NullableGenericErasure.Pos.Bound),
            new TypeNode.Fqn("Foreign", new TypeNode[] { semanticCollection }), "foreign descriptor bypasses head projections");
        Console.WriteLine("[nullable representation types] self-test OK (exact constructions, scoped frames, native positions)");
    }
}
