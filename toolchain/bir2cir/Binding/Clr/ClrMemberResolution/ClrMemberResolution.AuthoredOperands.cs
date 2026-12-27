using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A compiler-authored CLR operand makes its one initial selection where it is
// created: on the owner it names (a configured core type, the configured
// stdlib, or an owner an earlier selection fixed), by its exact declared
// parameter vector. The operand then carries that declaration's native key.
// The native resolvers only decode keys; they never search a keyless operand.
static partial class ClrMemberResolution
{
    internal static Type ConfiguredCoreType(ReferenceMetadataIndex refs, string metadataName) =>
        refs.CoreType(metadataName)
            ?? throw new InvalidOperationException($"bir2cir: the configured core library declares no '{metadataName}'");

    // The scoped owner token of a configured core type, spelled as an alias
    // target is: the TypeDef is fixed here, not re-resolved by name later.
    internal static TypeNode.Fqn CoreOwner(ReferenceMetadataIndex refs, string metadataName, TypeNode[] arguments = null)
    {
        var definition = ConfiguredCoreType(refs, metadataName);
        return ReferenceMetadataIndex.ClrDefinitionType(definition) with {
            Assembly = refs.LinkAssemblyName(definition.Assembly.GetName().Name), Args = arguments };
    }

    // Record the producer's selection on a freshly authored native operand.
    internal static T Authored<T>(ReferenceMetadataIndex refs, T node) where T : IBirExpression
    {
        if (refs == null) throw new InvalidOperationException($"bir2cir: authored {node.GetType().Name} has no reference universe");
        switch (node)
        {
            // A mapped Kotlin property or a compiler recipe specifies the
            // owner and storage role. Resolve that recipe here, where the
            // property node is authored, not in its downstream consumer.
            case BirPropertyGet read:
                SelectAuthoredStorage(refs, read);
                break;
            case BirPropertySet write:
                SelectAuthoredStorage(refs, write);
                break;
            case BirNativeStatic call:
                call.NativeMethodKey = AuthoredMethodKey(refs, call.Type.OrDefault(), call.Method.Value, false,
                    call.TypeArgs.OrEmpty().Length, call.ResolvedMemberParams.OrDefault() ?? call.ArgTypes.OrDefault());
                break;
            case BirNativeInstance call:
                call.NativeMethodKey = AuthoredMethodKey(refs, call.Type.OrDefault(), call.Method.Value, true,
                    call.TypeArgs.OrEmpty().Length, call.ResolvedMemberParams.OrDefault() ?? call.ArgTypes.OrDefault());
                break;
            case BirGenericStatic call:
                call.NativeMethodKey = AuthoredMethodKey(refs, call.Type.OrDefault(), call.Method.Value, false,
                    call.TypeArgs.OrEmpty().Length, call.ResolvedMemberParams.OrDefault());
                break;
            case BirGenericInstance call:
                call.NativeMethodKey = AuthoredMethodKey(refs, call.Type.OrDefault(), call.Method.Value, true,
                    call.TypeArgs.OrEmpty().Length, call.ResolvedMemberParams.OrDefault());
                break;
            case BirConstrainedCall call:
                call.Target = call.Target.AuthorNative(
                    AuthoredMethodKey(refs, call.Iface.OrDefault(), call.Method.Value, true,
                        call.TypeArgs.OrEmpty().Length, call.ResolvedMemberParams.OrDefault() ?? call.Sig.OrDefault()));
                break;
            case BirClrStaticDelegate construction:
                construction.NativeMethodKey = AuthoredMethodKey(refs, construction.ClrType.OrDefault(), construction.Method.Value, false,
                    construction.TypeArgs.OrEmpty().Length, construction.ArgTypes.OrDefault());
                break;
            case BirNewClr construction:
                construction.ConstructorNativeKey = AuthoredConstructorKey(refs, construction.Type.OrDefault(),
                    construction.MemberSignature.OrDefault() ?? construction.ArgTypes.OrDefault());
                break;
            case BirNew construction:
                construction.ConstructorNativeKey = AuthoredConstructorKey(refs, construction.Type.OrDefault(),
                    construction.MemberSignature.OrDefault() ?? construction.ArgTypes.OrDefault());
                break;
            default:
                throw new InvalidOperationException($"bir2cir: {node.GetType().Name} is not a native operand");
        }
        return node;
    }

    static TypeNode AuthoredStorageOwner(ReferenceMetadataIndex refs, TypeNode owner) =>
        owner is TypeNode.Fqn named && refs.IsAliasedOwner(named) ? PhysicalBindingSignature(refs, [owner])[0] : owner;

    static void SelectAuthoredStorage(ReferenceMetadataIndex refs, BirPropertyGet read, TypeNode.Fqn superQualifier = null) =>
        WriteNativeStorage(read, SelectNativePropertyStorage(null, refs, AuthoredStorageOwner(refs, read.Type.OrDefault()), read.Name.Value,
            false, read.Static.OrDefault(), read.Super.OrDefault(), superQualifier));

    static void SelectAuthoredStorage(ReferenceMetadataIndex refs, BirPropertySet write, TypeNode.Fqn superQualifier = null) =>
        WriteNativeStorage(write, SelectNativePropertyStorage(null, refs, AuthoredStorageOwner(refs, write.Type.OrDefault()), write.Name.Value,
            true, write.Static.OrDefault(), write.Super.OrDefault(), superQualifier));

    static TypeNode ProjectedStorageSourceApplication(ReferenceMetadataIndex refs, TypeNode owner)
    {
        // Scoped Kotlin layouts are handled by physical signature lowering.
        // A local alias has only its current declaration's materialized frame,
        // not the one in the reference twin or in the vocabulary reader.
        if (owner is TypeNode.Fqn { Args: { } args } view
            && refs.TryGetLocalTypeAlias(view, out var target, out _) && target != null
            && refs.AliasOwnerFrame(view) is { } frame && args.Length == frame.PhysicalArity)
            return view with { Args = frame.OrdinaryArguments(args) };
        return owner;
    }

    // A Kotlin property mapping selects the CLR storage declaration; the
    // mapped receiver need not implement the pictured CLR construction.
    // Keep an existential source receiver view separate from that selected
    // row. Ordinary receivers can take the selected physical dispatch view.
    internal static void SelectProjectedStorage(ReferenceMetadataIndex refs, BirGraphValue node, TypeNode.Fqn superQualifier = null)
    {
        switch (node)
        {
            case BirPropertyGet read:
                var readOwner = read.Type;
                read.Type = ProjectedStorageSourceApplication(refs, readOwner.OrDefault());
                SelectAuthoredStorage(refs, read, superQualifier);
                read.SelectedStorage = read.MemberRef;
                read.MemberRef = default;
                if (ForeignStarProjectionBinding.IsForeignStarType(readOwner.OrDefault(), refs)) read.Type = readOwner;
                break;
            case BirPropertySet write:
                var writeOwner = write.Type;
                write.Type = ProjectedStorageSourceApplication(refs, writeOwner.OrDefault());
                SelectAuthoredStorage(refs, write, superQualifier);
                write.SelectedStorage = write.MemberRef;
                write.MemberRef = default;
                if (ForeignStarProjectionBinding.IsForeignStarType(writeOwner.OrDefault(), refs)) write.Type = writeOwner;
                break;
            default:
                throw new InvalidOperationException($"bir2cir: {node.GetType().Name} is not a mapped property");
        }
    }

    // A compiler-authored construction of a core CLR type, selected exactly
    // where it is written (a guard's `throw new NotSupportedException()`).
    internal static BirNew CoreConstruction(ReferenceMetadataIndex refs, string metadataName, TypeNode[] parameters,
        IBirExpression[] arguments) =>
        Authored(refs, new BirNew { Type = CoreOwner(refs, metadataName), ArgTypes = parameters, Args = arguments });

    // A compiler-authored construction of a configured-stdlib exception
    // (`kotlin.NullPointerException()`). A local stdlib class names its
    // constructor row; an alias or an imported class is the CLR construction
    // it becomes, selected here like any alias constructor.
    internal static BirNew RuntimeConstruction(ReferenceMetadataIndex refs, string kotlinName, TypeNode[] parameters,
        IBirExpression[] arguments)
    {
        var (owner, identity) = refs.CompilerRuntimeConstructor(kotlinName, parameters);
        var construction = new BirNew { Type = owner, ArgTypes = parameters, Args = arguments };
        // An alias's Kotlin constructor row has no CLR declaration of its own,
        // except where a metadata build keeps the local alias as its own type.
        var aliased = refs.IsAliasedOwner(owner);
        var ownRow = !aliased || refs.EmitsReferenceStdlib && refs.TryGetLocalTypeAlias(owner, out _, out _);
        if (identity != null && ownRow) construction.ConstructorDeclarationId = identity;
        else if (!aliased)
        {
            var declaration = SelectAuthoredConstructor(refs, owner, parameters);
            construction.ConstructorDeclarationId = ReferenceMetadataReader.ReadKotlinConstructorId(declaration, primary: true)
                ?? ReferenceMetadataReader.ReadKotlinConstructorId(declaration, primary: false)
                ?? throw new InvalidOperationException($"bir2cir: runtime construction of '{owner.Name}' has no selected Kotlin constructor identity");
        }
        else construction.ConstructorNativeKey = AliasConstructorKey(refs, owner, parameters);
        return construction;
    }

    // A construction that may be born after constructor resolution is linked
    // here: its member reference is the exact selection it carries. Before the
    // foreign nullable crossing it also carries the declared return that pass
    // consumes; a construction born after that pass carries the reference alone.
    internal static BirNewClr AuthoredLinked(ReferenceMetadataIndex refs, BirNewClr construction, bool declaredReturn = true)
    {
        var owner = (TypeNode.Fqn)construction.Type.Value;
        var selected = SelectAuthoredConstructor(refs, owner, construction.ArgTypes.Value);
        construction.MemberRef = BirMemberReference.FromPhysical(MemberRefOf(null, refs, selected, MemberRefNode.Kinds.Ctor,
            selected.DeclaringType, owner.Args));
        if (declaredReturn) construction.ResolvedMemberReturn = new TypeNode.Fqn("void");
        return construction;
    }

    static Type AuthoredProvider(ReferenceMetadataIndex refs, TypeNode owner, string operation) => owner switch {
        TypeNode.Array => ClrDeclarationMatching.SystemArrayMlc(refs),
        TypeNode.Fqn named => ResolveOwnerType(named, refs),
        _ => null,
    } ?? throw new InvalidOperationException($"bir2cir: authored {operation} names no resolvable owner ({DescArgs(new List<TypeNode> { owner })})");

    static TypeNode[] AuthoredOwnerArguments(TypeNode owner) =>
        (owner as TypeNode.Fqn)?.Args?.Select(BirTypeLowering.CanonicalPhysicalSlotType).ToArray();

    // The operand names its parameter vector exactly. An inherited declaration
    // is selected where it is declared; applicability never widens the choice.
    internal static MethodInfo SelectAuthoredMethod(ReferenceMetadataIndex refs, TypeNode owner, string name, bool instance,
        int methodArity, IReadOnlyList<TypeNode> parameters)
    {
        if (parameters == null || parameters.Any(type => type == null))
            throw new InvalidOperationException($"bir2cir: authored operation '{name}' carries no exact parameter vector");
        owner = PhysicalBindingSignature(refs, new[] { owner })[0];
        var provider = AuthoredProvider(refs, owner, $"operation '{name}'");
        var signature = PhysicalBindingSignature(refs, parameters);
        var ownerArguments = AuthoredOwnerArguments(owner);
        var flags = BindingFlags.Public | BindingFlags.NonPublic | (instance ? BindingFlags.Instance : BindingFlags.Static);
        var exact = ClrDeclarationMatching.MostDerived(Candidates(refs, provider, name, signature, ownerArguments, flags)
            .Where(method => IsPublicOrProtected(method) && method.GetGenericArguments().Length == methodArity
                && ClrDeclarationMatching.Match(refs, method.GetParameters(), signature, ownerArguments, selectedDeclaration: methodArity != 0)
                    == ClrDeclarationMatching.MatchKind.Exact)
            .ToList());
        return exact.Count == 1 ? exact[0] : throw new InvalidOperationException(
            $"bir2cir: authored operation '{provider.FullName}.{name}`{methodArity}({DescArgs(signature)})' "
            + $"selects {exact.Count} declarations, expected exactly one");
    }

    // A Kotlin declaration bound to a named CLR member (@ClrIntrinsic) states
    // the member by name and its own Kotlin parameter vector, which is a view of
    // the CLR one: an identical vector wins, otherwise exactly one declaration
    // may accept it. The selection is made once, where the binding is applied,
    // and travels as the operand's native key.
    internal static T Bound<T>(ReferenceMetadataIndex refs, T node) where T : IBirExpression
    {
        if (refs == null) throw new InvalidOperationException($"bir2cir: bound {node.GetType().Name} has no reference universe");
        switch (node)
        {
            case BirNativeStatic call:
            {
                var selected = SelectBoundMethod(refs, call.Type.OrDefault(), call.Method.Value, false,
                    call.TypeArgs.OrEmpty().Length, call.ArgTypes.OrDefault());
                call.NativeMethodKey = refs.NativeMethodKeyOf(selected);
                if (!selected.IsGenericMethodDefinition) call.TypeArgs = default;
                break;
            }
            case BirNativeInstance call:
            {
                var selected = SelectBoundMethod(refs, call.Type.OrDefault(), call.Method.Value, true,
                    call.TypeArgs.OrEmpty().Length, call.ArgTypes.OrDefault());
                call.NativeMethodKey = refs.NativeMethodKeyOf(selected);
                if (!selected.IsGenericMethodDefinition) call.TypeArgs = default;
                break;
            }
            default:
                throw new InvalidOperationException($"bir2cir: {node.GetType().Name} is not a bound native call");
        }
        return node;
    }

    static MethodInfo SelectBoundMethod(ReferenceMetadataIndex refs, TypeNode owner, string name, bool instance,
        int methodArity, IReadOnlyList<TypeNode> parameters)
    {
        if (parameters == null || parameters.Any(type => type == null))
            throw new InvalidOperationException($"bir2cir: bound operation '{name}' carries no parameter vector");
        // Intrinsic substitution runs after the Kotlin representation frames
        // have been applied. The selected alias TypeDef consumes only the
        // ordinary positions of those applications.
        owner = PhysicalBindingSignature(refs, new[] { owner }, currentFrames: true)[0];
        var provider = AuthoredProvider(refs, owner, $"bound operation '{name}'");
        var signature = PhysicalBindingSignature(refs, parameters, currentFrames: true);
        var ownerArguments = AuthoredOwnerArguments(owner);
        var flags = BindingFlags.Public | BindingFlags.NonPublic | (instance ? BindingFlags.Instance : BindingFlags.Static);
        var matches = Candidates(refs, provider, name, signature, ownerArguments, flags)
            // The Kotlin declaration's own type arguments may close a generic CLR
            // member of the same arity, or belong to a nongeneric one.
            .Where(method => IsPublicOrProtected(method) && method.GetGenericArguments().Length is var arity
                && (arity == methodArity || arity == 0))
            .Select(method => (Method: method, Kind: ClrDeclarationMatching.Match(refs, method.GetParameters(), signature,
                ownerArguments, selectedDeclaration: method.IsGenericMethodDefinition)))
            .Where(match => match.Kind != ClrDeclarationMatching.MatchKind.No).ToList();
        var exact = ClrDeclarationMatching.MostDerived(matches.Where(match => match.Kind == ClrDeclarationMatching.MatchKind.Exact)
            .Select(match => match.Method).ToList());
        var selected = exact.Count > 0 ? exact : ClrDeclarationMatching.MostDerived(matches.Select(match => match.Method).ToList());
        return selected.Count == 1 ? selected[0] : throw new InvalidOperationException(
            $"bir2cir: bound operation '{provider.FullName}.{name}`{methodArity}({DescArgs(signature)})' "
            + $"accepts {selected.Count} declarations, expected exactly one");
    }

    // An operand may be authored before type lowering; compare the CLR types
    // its Kotlin parameter types become, as the member will receive them. A
    // use-site projection (`Array<out Any?>`) has no CLR representation: the
    // member receives its bound, so the shell is removed before lowering.
    static List<TypeNode> PhysicalBindingSignature(ReferenceMetadataIndex refs, IReadOnlyList<TypeNode> parameters,
        bool currentFrames = false) =>
        PhysicalBindingSignature(new BirTypeLowering.PhysicalTypeContext(refs, includeFrames: currentFrames), parameters);

    static List<TypeNode> PhysicalBindingSignature(BirTypeLowering.PhysicalTypeContext physical,
        IReadOnlyList<TypeNode> parameters) =>
        parameters.Select(type => BirTypeLowering.CanonicalPhysicalSlotType(
            BirTypeLowering.LowerPhysicalType(WithoutProjectionShells(type), physical, typeArg: false))).ToList();

    static TypeNode WithoutProjectionShells(TypeNode type) => type switch
    {
        TypeNode.Star => new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")),
        TypeNode.Projection projection => WithoutProjectionShells(projection.Of),
        TypeNode.Nullable nullable => new TypeNode.Nullable(WithoutProjectionShells(nullable.Of)),
        TypeNode.Oblivious oblivious => new TypeNode.Oblivious(WithoutProjectionShells(oblivious.Of)),
        TypeNode.Array array => array with { Elem = WithoutProjectionShells(array.Elem) },
        TypeNode.ByRef byRef => byRef with { Of = WithoutProjectionShells(byRef.Of) },
        TypeNode.Fqn { Args: { } args } named => named with { Args = args.Select(WithoutProjectionShells).ToArray() },
        _ => type,
    };

    internal static string AuthoredMethodKey(ReferenceMetadataIndex refs, TypeNode owner, string name, bool instance,
        int methodArity, IReadOnlyList<TypeNode> parameters) =>
        refs.NativeMethodKeyOf(SelectAuthoredMethod(refs, owner, name, instance, methodArity, parameters));

    internal static ConstructorInfo SelectAuthoredConstructor(ReferenceMetadataIndex refs, TypeNode owner, IReadOnlyList<TypeNode> parameters)
    {
        if (parameters == null || parameters.Any(type => type == null))
            throw new InvalidOperationException("bir2cir: authored construction carries no exact parameter vector");
        owner = PhysicalBindingSignature(refs, new[] { owner })[0];
        var provider = AuthoredProvider(refs, owner, "construction");
        var signature = PhysicalBindingSignature(refs, parameters);
        var ownerArguments = AuthoredOwnerArguments(owner);
        var exact = provider.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
            .Where(constructor => IsPublicOrProtected(constructor) && constructor.GetParameters().Length == signature.Count
                && ClrDeclarationMatching.Match(refs, constructor.GetParameters(), signature, ownerArguments)
                    == ClrDeclarationMatching.MatchKind.Exact)
            .ToList();
        return exact.Count == 1 ? exact[0] : throw new InvalidOperationException(
            $"bir2cir: authored construction of '{provider.FullName}' ({DescArgs(signature)}) "
            + $"selects {exact.Count} constructors, expected exactly one");
    }

    internal static string AuthoredConstructorKey(ReferenceMetadataIndex refs, TypeNode owner, IReadOnlyList<TypeNode> parameters) =>
        refs.NativeConstructorKeyOf(SelectAuthoredConstructor(refs, owner, parameters));

    // A @ClrTypeAlias class's Kotlin constructor is bound to the CLR type's
    // own constructor at the point the alias is replaced. Its Kotlin parameter
    // vector is a view of that constructor's (`Collection<E>` for
    // `IEnumerable<T>`), so an identical vector wins and otherwise exactly
    // one constructor may accept it. The selected key travels with the node.
    internal static string AliasConstructorKey(ReferenceMetadataIndex refs, TypeNode aliasOwner, TypeNode[] parameters,
        bool currentFrames = false)
    {
        if (parameters == null || parameters.Any(type => type == null))
            throw new InvalidOperationException("bir2cir: alias construction carries no exact parameter vector");
        // The terminal constructor walk knows whether companion insertion has
        // happened. Apply that same phase to the entire owner and parameter trees.
        var physical = currentFrames ? new BirTypeLowering.PhysicalTypeContext(refs)
            : BirTypeLowering.PhysicalTypeContext.ForSourceApplications(refs);
        var owner = PhysicalBindingSignature(physical, [aliasOwner])[0];
        var provider = AuthoredProvider(refs, owner, "alias construction");
        var signature = PhysicalBindingSignature(physical, parameters);
        var ownerArguments = AuthoredOwnerArguments(owner);
        var matches = provider.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
            .Where(constructor => constructor.GetParameters().Length == signature.Count)
            .Select(constructor => (Constructor: constructor,
                Kind: ClrDeclarationMatching.Match(refs, constructor.GetParameters(), signature, ownerArguments)))
            .Where(match => match.Kind != ClrDeclarationMatching.MatchKind.No)
            .ToList();
        var exact = matches.Where(match => match.Kind == ClrDeclarationMatching.MatchKind.Exact).ToList();
        var selected = exact.Count > 0 ? exact : matches;
        if (selected.Count != 1)
            throw new InvalidOperationException($"bir2cir: alias construction of '{provider.FullName}' ({DescArgs(signature)}) "
                + $"accepts {selected.Count} constructors, expected exactly one");
        return refs.NativeConstructorKeyOf(selected[0].Constructor);
    }
}
