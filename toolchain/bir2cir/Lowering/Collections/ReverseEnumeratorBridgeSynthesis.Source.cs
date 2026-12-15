using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ReverseEnumeratorBridgeSynthesis
{
    const string ErasedEnumerator = "DotKt.Runtime.CompilerServices.KotlinErasedEnumerator";

    internal static IReadOnlyList<BirClassDefinition> ApplyAll(IReadOnlyList<BirFileDeclaration> roots,
        ReferenceMetadataIndex refs,
        Action<BirFileDeclaration, IBirTypeDeclaration, IReadOnlyList<BirFunctionDeclaration>> publishMethods,
        Action<BirFileDeclaration, IReadOnlyList<IBirTypeDeclaration>> publishTypes,
        Lazy<KotlinIteratorPhysicalProtocol> iteratorProtocol,
        CurrentDeclarationBindings currentDeclarations,
        IReadOnlyDictionary<string, SlotReservation> reservations = null)
    {
        var definitions = SupertypeGraph.CollectSource(roots);
        var declarations = new Dictionary<string, IBirTypeDeclaration>(StringComparer.Ordinal);
        foreach (var type in roots.SelectMany(root => root.Types.OrEmpty()))
            if (type.Name.HasValue) declarations[type.Name.Value] = type;
        var localNames = declarations.Keys.ToHashSet(StringComparer.Ordinal);
        BirFileDeclaration adapterHost = null;
        foreach (var root in roots)
            foreach (var type in root.Types.OrEmpty())
            {
                if (type.Kind.OrDefault() is not ("class" or "interface") || string.IsNullOrEmpty(type.Name.OrDefault())
                    || !type.Methods.HasValue || !definitions.TryGetValue(type.Name.Value, out var definition)) continue;
                if (Plan(definition, definitions, refs, declarations, reservations) is not { } plan)
                {
                    if (NativeRawForwarder(type, definition, definitions, refs) is { } raw)
                    {
                        type.Methods = type.Methods.Value.Append(raw).ToArray();
                        if (type.Kind.Value == "interface") raw.ClrInterfaceSlotBridge = true;
                        publishMethods(root, type, [raw]);
                    }
                    continue;
                }
                var nameTaken = type.Methods.Value.Any(method => method.Name.OrDefault() == GetEnumeratorName
                    && !method.Static.OrDefault() && method.Params.HasValue && method.Params.Value.Length == 0
                    && method.TypeParams.OrEmpty().Length == 0);
                var (iterator, elements) = plan;
                IBirExpression Result(TypeNode element)
                {
                    var iteratorCall = new BirCallInstance {
                        OwnerType = BirGraphValue.CopyType(iterator.Owner), Virtual = true,
                        Recv = E(new BirThis()), Method = iterator.Name, Sig = Array.Empty<TypeNode>(),
                        Args = Array.Empty<IBirExpression>(),
                    };
                    if (iterator.Local is { } selected)
                    {
                        iteratorCall.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(selected);
                        iteratorCall.Ret = BirGraphValue.CopyType(iterator.LocalReturn);
                    }
                    else
                    {
                        var declaration = refs.SelectedReferenceMethod(iterator.Reference);
                        var reference = ClrMemberReferences.MethodOnPhysicalOwner(refs, localNames,
                            declaration, declaration.DeclaringType, iterator.Owner.Args ?? []);
                        iteratorCall.MemberRef = BirMemberReference.FromPhysical(reference);
                        iteratorCall.Ret = SupertypeGraph.SubstOwnerTvs(SignatureValueTypes.Of(reference.ReturnType),
                            ((TypeNode.Fqn)reference.DeclaringType).Args ?? []);
                        iteratorCall.Method = reference.Name;
                        iteratorCall.DotktDeclarationIdentityBound = true;
                    }
                    IBirExpression result;
                    if (NodeType.IsNothing(iterator.SemanticReturn))
                    {
                        // The face supplies E, but there is no iterator value to adapt.
                        iteratorCall.Sty = iterator.SemanticReturn;
                        result = MaterializedExecutable.ReturnedCall(iteratorCall);
                    }
                    else
                    {
                        result = new BirNew {
                            Type = Constructed(AdapterName, element == null ? new TypeNode.Fqn("System.Object") : BirGraphValue.CopyType(element)),
                            ArgTypes = new[] { BirGraphValue.CopyType(iteratorProtocol.Value.Carrier) },
                            Args = new IBirExpression[] { iteratorCall }, LocalCtorIndex = 0,
                        };
                        adapterHost ??= root;
                    }
                    return result;
                }
                var appended = new List<BirFunctionDeclaration>();
                foreach (var element in elements)
                {
                    var explicitSlot = nameTaken || appended.Count != 0;
                    var name = !explicitSlot ? GetEnumeratorName : appended.Count == 0 ? AliasGetEnumeratorName
                        : AliasGetEnumeratorName + "$" + appended.Count;
                    var slot = ClrMemberResolution.CompilerCoreNullaryInterfaceSlot(refs,
                        Constructed(IEnumerableT, element), GetEnumeratorName);
                    var generic = SourceMethod(name, explicitSlot ? "private" : "public", slot.Ret.Value,
                        [SourceReturn(Result(element))]);
                    if (explicitSlot) generic.Generated = true;
                    generic.ClrInterfaceImpls = new[] { slot };
                    appended.Add(generic);
                }
                appended.Add(appended.Count == 0 ? RawBridge(Result(null), refs)
                    : RawForwarder(SelfOwner(type.Name.Value, TypeParameterFrame.Count(type)), appended[0].Name.Value,
                        appended[0].Ret.Value, RuntimeMethodDefinitions.IdentityOf(appended[0]), refs));
                type.Methods = type.Methods.Value.Concat(appended).ToArray();
                publishMethods(root, type, appended);
            }
        if (adapterHost == null) return Array.Empty<BirClassDefinition>();
        var externalFunctionRuntime = !refs.OwnsStdlibRuntimeDeclaration(FunctionValueRepresentation.FunctionRuntime);
        var adapter = AdapterSource(refs, AdapterName, iteratorProtocol.Value, currentDeclarations, externalFunctionRuntime);
        adapterHost.Types = adapterHost.Types.OrEmpty().Append<IBirTypeDeclaration>(adapter).ToArray();
        publishTypes(adapterHost, new IBirTypeDeclaration[] { adapter });
        return new[] { adapter };
    }

    // Fresh authored output only: no source declaration is represented by this
    // template. Callers attach the actual returned record before publication.
    internal static BirClassDefinition AdapterSource(ReferenceMetadataIndex refs, string name,
        KotlinIteratorPhysicalProtocol protocol, CurrentDeclarationBindings currentDeclarations, bool externalFunctionRuntime)
    {
        var targetElement = Tv0;
        var wrapped = protocol.Carrier;
        TypeNode Self() => Constructed(name, Tv0);
        var boolean = new TypeNode.Fqn("System.Boolean");
        var rawElement = new TypeNode.Fqn("System.Object");
        var iteratorField = new BirFieldDeclaration {
            Name = "_it", Type = BirGraphValue.CopyType(wrapped), Vis = "private", InitOnly = true,
        };
        var currentField = new BirFieldDeclaration { Name = "_cur", Type = rawElement, Vis = "private" };
        BirFieldGet Read(BirFieldDeclaration field) => LocalFieldDefinitions.Select(
            new BirFieldGet { OwnerType = Self(), Recv = E(new BirThis()), Name = field.Name }, field);
        BirSetField Write(BirFieldDeclaration field, IBirExpression value) => LocalFieldDefinitions.Select(
            new BirSetField { OwnerType = Self(), Recv = E(new BirThis()), Name = field.Name, Value = E(value) }, field);
        IBirExpression Wrapped(string member, TypeNode result) => protocol.CallSource(Read(iteratorField), member, result);
        var moveNext = SourceMethod("MoveNext", "public", boolean, new IBirStatement[] {
            new BirIf { Branches = new[] { new BirBranch {
                Cond = E(Wrapped("hasNext", boolean)), Body = new IBirStatement[] {
                    Write(currentField, FunctionValueRepresentation.RuntimeViewCall(Wrapped("next", rawElement), arity: null,
                        bindExternal: externalFunctionRuntime)),
                    SourceReturn(new BirConstant { Type = boolean, Value = new BirLiteral.BooleanLiteral(true) }),
                },
            } } },
            SourceReturn(new BirConstant { Type = boolean, Value = new BirLiteral.BooleanLiteral(false) }),
        });
        BirMethodImpl Slot(TypeNode.Fqn owner, string member, TypeNode result) =>
            ClrMemberResolution.CompilerCoreNullaryInterfaceSlot(refs, owner, member, result);
        var genericFace = ClrMemberResolution.CompilerCoreInterfaceOwner(refs, Constructed(IEnumeratorT, targetElement));
        var rawFace = ClrMemberResolution.CompilerCoreInterfaceOwner(refs, new TypeNode.Fqn(IEnumerator));
        moveNext.ClrInterfaceImpls = new[] { Slot(rawFace, "MoveNext", boolean) };
        var current = SourceMethod("get_Current", "public", targetElement, new IBirStatement[] {
            SourceReturn(new BirCast { Type = targetElement, E = E(Read(currentField)) }) });
        current.SpecialName = true;
        current.ClrInterfaceImpls = new[] { Slot(genericFace, "get_Current", targetElement) };
        var rawCurrent = SourceMethod(NonGenericCurrentName, "private", rawElement,
            new IBirStatement[] { SourceReturn(Read(currentField)) });
        rawCurrent.SpecialName = true; rawCurrent.Generated = true;
        rawCurrent.ClrInterfaceImpls = new[] { Slot(rawFace, "get_Current", rawElement) };
        // Native Current is a publication boundary, not the Kotlin value slot:
        // its T can differ from the erased element carried by this iterator.
        var erasedCurrent = SourceMethod("dotktCurrentValue", "public", rawElement,
            new IBirStatement[] { SourceReturn(Read(currentField)) });
        var erasedSlot = refs.CompilerRuntimeInstanceSlot(ErasedEnumerator, "dotktCurrentValue", 0);
        var erasedDescriptor = SourceDescriptor(erasedSlot.Owner, "dotktCurrentValue", rawElement);
        if (erasedSlot.Reference is { } imported)
        {
            var owner = ReferenceMetadataIndex.ClrDefinitionType(imported.DeclaringType);
            erasedDescriptor.Owner = owner with { Assembly = refs.LinkAssemblyName(owner.Assembly) };
            erasedDescriptor.SelectedReferenceMethod = imported;
        }
        else erasedDescriptor.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(
            currentDeclarations.RequireLocalMethod(erasedSlot.Owner.Name, erasedSlot.Identity));
        erasedCurrent.ClrInterfaceImpls = new[] { erasedDescriptor };
        var reset = SourceMethod("Reset", "public", new TypeNode.Fqn("void"), new IBirStatement[] {
            new BirThrow { Value = E(ClrMemberResolution.CoreConstruction(refs, "System.NotSupportedException",
                Array.Empty<TypeNode>(), Array.Empty<IBirExpression>())) },
        });
        reset.ClrInterfaceImpls = new[] { Slot(rawFace, "Reset", new TypeNode.Fqn("void")) };
        // A Kotlin iterator need not own a resource. If it does, CLR foreach must be able
        // to release it through the adapter even when it stops before the last element.
        var disposeCall = ClrMemberResolution.CompilerCoreInstanceCall(refs, new TypeNode.Fqn(IDisposable),
            "Dispose", Read(iteratorField), [], []);
        var disposable = disposeCall.OwnerType.Value;
        disposeCall.Recv = E(new BirCast { Type = disposable, E = disposeCall.Recv });
        var dispose = SourceMethod("Dispose", "public", new TypeNode.Fqn("void"), new IBirStatement[] {
            new BirIf { Branches = new[] { new BirBranch {
                Cond = E(new BirIsInstance { Type = disposable, E = E(Read(iteratorField)) }),
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = E(disposeCall) } },
            } } },
        }, terminates: false);
        dispose.ClrInterfaceImpls = new[] { SelectedCallSlot(disposeCall, new TypeNode.Fqn("void")) };
        return new BirClassDefinition {
            Name = name, Kind = "class", Generated = true, Abstract = false, Final = true,
            BeforeFieldInit = true, Vis = "internal", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Base = OptionalField<TypeNode>.Null,
            Interfaces = new TypeNode[] { genericFace, rawFace, BirGraphValue.CopyType(disposable),
                BirGraphValue.CopyType(erasedDescriptor.Owner.Value) },
            Fields = new[] { iteratorField, currentField },
            Ctors = new[] { new BirConstructor {
                Params = new[] { new BirParameter { Name = "source", Type = BirGraphValue.CopyType(wrapped) } },
                BaseArgs = OptionalField<IBirExpression[]>.Null, ThisArgs = OptionalField<IBirExpression[]>.Null, Vis = "public",
                Body = new IBirStatement[] { Write(iteratorField, new BirLocal { Name = "source" }) },
            } },
            Methods = new[] { moveNext, current, rawCurrent, erasedCurrent, reset, dispose },
        };
    }

    static BirFunctionDeclaration RawForwarder(TypeNode owner, string member, TypeNode result,
        MethodDefinitionIdentity local, ReferenceMetadataIndex refs) =>
        RawBridge(new BirCallInstance {
            OwnerType = BirGraphValue.CopyType(owner), Virtual = true, Recv = E(new BirThis()),
            Method = member, Sig = Array.Empty<TypeNode>(), Ret = BirGraphValue.CopyType(result), Args = Array.Empty<IBirExpression>(),
            LocalMethodDefinition = local,
        }, refs);

    static BirFunctionDeclaration RawBridge(IBirExpression result, ReferenceMetadataIndex refs)
    {
        var slot = ClrMemberResolution.CompilerCoreNullaryInterfaceSlot(refs, new TypeNode.Fqn(IEnumerable), GetEnumeratorName);
        var raw = SourceMethod(NonGenericBridgeName, "private", BirGraphValue.CopyType(slot.Ret.Value),
            [SourceReturn(result)]);
        raw.Generated = true;
        raw.ClrInterfaceImpls = new[] { slot };
        return raw;
    }

    // A Kotlin alias can expose just the generic enumerator. Its selected CLR slot also owes
    // IEnumerable.GetEnumerator; call the generic slot rather than guessing a Kotlin body name.
    static BirFunctionDeclaration NativeRawForwarder(IBirTypeDeclaration type, SupertypeGraph.Def definition,
        IReadOnlyDictionary<string, SupertypeGraph.Def> definitions, ReferenceMetadataIndex refs)
    {
        if (refs == null) return null;
        var slots = type.Methods.Value.Where(m => !m.Abstract.OrDefault()).SelectMany(m => m.ClrInterfaceImpls.OrEmpty())
            .Where(d => d.Member.OrDefault() == GetEnumeratorName && d.Params.OrEmpty().Length == 0
                && d.Arity.OrDefault() == 0).ToArray();
        if (slots.Any(d => d.Owner.OrDefault() is TypeNode.Fqn raw && Bare(raw.Name) == IEnumerable)) return null;
        var generic = slots.Where(d => d.Owner.OrDefault() is TypeNode.Fqn { Args.Length: 1 } face
            && Bare(face.Name) == IEnumerableT && d.Ret.OrDefault() is TypeNode.Fqn { Args.Length: 1 } result
            && Bare(result.Name) == IEnumeratorT && ClrMemberResolution.SameInterfaceSlotType(face.Args[0], result.Args[0]))
            .DistinctBy(d => d.Owner.Value).ToArray();
        if (generic.Length != 1) return null;
        string PhysicalName(TypeNode.Fqn spec) => Bare(refs.PhysicalOwnerNode(spec).Name);
        if (definition.Base != null && SupertypeGraph.Reachable(new SupertypeGraph.Def { Base = definition.Base }, definitions, refs)
            .Any(e => e.isInterface && PhysicalName(e.spec) is IEnumerable or IEnumerableT)) return null;
        if (type.Methods.Value.Any(m => m.Name.OrDefault() == GetEnumeratorName && !m.Static.OrDefault()
            && (m.Virtual.OrDefault() || m.Override.OrDefault())
            && m.Vis.OrDefault() == "public" && m.Params.OrEmpty().Length == 0 && m.TypeParams.OrEmpty().Length == 0
            && m.Ret.OrDefault() is TypeNode.Fqn ret && PhysicalName(ret) == IEnumerator)) return null;
        var descriptor = generic[0];
        var selected = descriptor.SelectedReferenceMethod
            ?? (descriptor.MemberRef.HasValue ? refs.ResolveSelectedMethod(descriptor.MemberRef.Value) : null);
        if (selected == null || selected.DeclaringType != refs.CoreType(IEnumerableT + "`1")) return null;
        return RawBridge(ClrMemberResolution.SelectedPhysicalInstanceCall(refs, (TypeNode.Fqn)descriptor.Owner.Value,
            selected, new BirThis(), []), refs);
    }

    static OptionalField<IBirExpression> E(IBirExpression expression) => OptionalField<IBirExpression>.Of(expression);
    static BirReturn SourceReturn(IBirExpression expression) => new() { Value = E(expression) };
    static BirMethodImpl SourceDescriptor(TypeNode owner, string member, TypeNode result) => new() {
        Owner = BirGraphValue.CopyType(owner), Member = member, Arity = 0, Params = Array.Empty<TypeNode>(), Ret = BirGraphValue.CopyType(result),
    };
    static BirMethodImpl SelectedCallSlot(BirCallInstance call, TypeNode result) =>
        SourceDescriptor(call.OwnerType.Value, call.Method.Value, result) with {
            MemberRef = (BirMemberReference)call.MemberRef.Value.DeepClone(),
        };
    static BirFunctionDeclaration SourceMethod(string name, string visibility, TypeNode result, IBirStatement[] body, bool terminates = true)
    {
        var method = new BirFunctionDeclaration { Name = name, Static = false, Override = false, Virtual = true,
            Abstract = false, Vis = visibility, Params = Array.Empty<BirParameter>(),
            Ret = BirGraphValue.CopyType(result), Body = body };
        if (terminates) method.BodyTerminates = true;
        return method;
    }
}
