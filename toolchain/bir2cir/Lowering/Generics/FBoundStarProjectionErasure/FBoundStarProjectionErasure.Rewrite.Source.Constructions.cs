using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class FBoundStarProjectionErasure
{
    static BirGraphValue BindStarInnerConstructionSource(BirGraphValue node, IReadOnlySet<int> existentialTypes,
        IReadOnlySet<int> existentialMethods, SourceRewriteState state)
    {
        if (node is not BirNew construction || construction.Type.OrDefault() is not TypeNode.Fqn innerType
            || !construction.Args.HasValue || construction.Args.Value.Length == 0) return node;
        var arguments = construction.Args.Value;
        // A present empty declaration signature is authoritative; an absent or
        // null vector may use the selected argument signature instead.
        var signature = construction.MemberSignature.HasValue ? construction.MemberSignature.Value : construction.ArgTypes.OrDefault();
        if (signature is not { Length: > 0 } || signature[0] is not TypeNode.Fqn selectedOuter) return node;
        var suppliedOuter = SourceCarrierExpressionType(arguments[0] as BirGraphValue);
        var exact = arguments[0] is BirThis or BirNew || SourceExactOuter((BirGraphValue)arguments[0])
            && !state.SharedOuters.Contains(selectedOuter.Name);
        var variant = !exact && state.Projection.RequiresKotlinValueCarrier(selectedOuter);
        if (!variant && (suppliedOuter == null || !ContainsExistential(suppliedOuter, existentialTypes, existentialMethods))) return node;
        var innerDefinition = state.Definition(innerType.Name);
        var local = innerDefinition?.Mods.OrDefault()?.Inner.OrDefault() == true;
        var referenced = state.References.TryInnerSemanticOwner(innerType.Name, out var referencedOuter);
        if (!local && !referenced) return node;

        string physicalOwner;
        string physicalMethod;
        TypeNode[] parameters;
        TypeNode[] declarationParameters = null;
        TypeNode result;
        TypeNode[] typeArguments;
        SourceReferenceContract reference = null;
        MethodDefinitionIdentity localDefinition = null;
        TypeNode.Fqn referenceApplication = null;
        if (local)
        {
            var declaredOuter = innerDefinition.SemanticOwner.OrDefault();
            if (declaredOuter == null || !LocalDeclarationReachesSource(selectedOuter.Name, declaredOuter, state)
                || !state.Owners.TryGetValue(declaredOuter, out var outer)
                || !state.Owners.TryGetValue(innerType.Name, out var inner) || !outer.Needed || !inner.Needed)
                throw new InvalidOperationException($"bir2cir: local inner construction '{innerType.Name}' has no exact existential owner '{selectedOuter.Name}<*>'");
            var identity = construction.ConstructorDeclarationId.OrDefault();
            var matches = innerDefinition.Ctors.OrEmpty().Where(constructor => constructor.Params.OrEmpty().Length == arguments.Length
                && constructor.DeclarationId.OrDefault() == identity).ToArray();
            if (matches.Length != 1) throw new InvalidOperationException(
                $"bir2cir: star-projected inner construction '{inner.Name}' resolves to {matches.Length} exact local constructors");
            var original = state.Demand.Preparation.Bindings.GetCapturedSource(matches[0]);
            var factory = state.Declarations.InnerFactories(outer)[original];
            // The factory is an authored physical declaration. Its selected
            // signature stays live until this call binds; only original method
            // matching uses the independently frozen source signatures.
            declarationParameters = factory.Slot.Params.OrEmpty()
                .Select(parameter => BirGraphValue.CopyType(FunctionSignatureIdentity.SignatureType(parameter))).ToArray();
            physicalOwner = outer.ErasedName;
            physicalMethod = factory.Slot.Name.OrDefault();
            localDefinition = RuntimeMethodDefinitions.IdentityOf(factory.Slot);
            parameters = factory.Slot.Params.OrEmpty().Select(parameter => BirGraphValue.CopyType(parameter.Type.OrDefault())).ToArray();
            result = factory.Slot.Ret.OrDefault();
            typeArguments = InnerFactoryCallTypeArgumentsSource(factory, innerType.Args ?? Array.Empty<TypeNode>());
            reference = factory.ReferenceContract;
            if (reference != null)
                referenceApplication = new TypeNode.Fqn(outer.Name, innerType.Args.Take(inner.OuterCount).ToArray());
        }
        else
        {
            if (!state.References.TryExistentialInnerConstructorFactory(selectedOuter, innerType,
                construction.ConstructorDeclarationId.OrDefault(), out physicalOwner, out physicalMethod, out parameters,
                out result, out typeArguments, out var referenceOwner, out var invoke, out var capturedArity))
                throw new InvalidOperationException($"bir2cir: referenced inner construction '{innerType.Name}' through star-projected outer "
                    + $"'{referencedOuter}<*>' has no exact existential constructor factory");
            if (referenceOwner != null)
            {
                reference = new SourceReferenceContract(referenceOwner, new BirFunctionDeclaration {
                    Name = physicalMethod, Params = parameters.Select((type, index) => new BirParameter {
                        Name = "p" + index, Type = BirGraphValue.CopyType(type),
                    }).ToArray(), Ret = BirGraphValue.CopyType(result),
                }, invoke);
                referenceApplication = selectedOuter with { Args = innerType.Args.Take(capturedArity).ToArray() };
            }
        }
        var replacement = new BirCallInstance {
            OwnerType = new TypeNode.Fqn(physicalOwner), Virtual = true,
            LocalMethodDefinition = localDefinition,
            Recv = OptionalField<IBirExpression>.Of(arguments[0]), Method = physicalMethod,
            Sig = parameters.Select(BirGraphValue.CopyType).ToArray(), Ret = BirGraphValue.CopyType(result),
            Args = arguments.Skip(1).ToArray(),
        };
        if (typeArguments is { Length: > 0 })
        {
            replacement.TypeArgs = typeArguments.Select(BirGraphValue.CopyType).ToArray();
            replacement._innerFactoryArguments = true;
        }
        if (declarationParameters != null) replacement.CalleeParams = declarationParameters;
        return reference != null ? (BirGraphValue)BindReferenceContractSource(replacement, reference,
            state.ReferenceArguments(referenceApplication, arguments[0] as BirGraphValue), false, null, null) : replacement;
    }

    static bool LocalDeclarationReachesSource(string from, string target, SourceRewriteState state)
    {
        var pending = new Queue<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        pending.Enqueue(from);
        while (pending.Count > 0)
        {
            var name = pending.Dequeue();
            if (!seen.Add(name)) continue;
            if (name == target) return true;
            if (state.Definition(name) is not { } definition) continue;
            if (definition.Base.OrDefault() is TypeNode.Fqn parent) pending.Enqueue(parent.Name);
            foreach (var edge in definition.Interfaces.OrEmpty().OfType<TypeNode.Fqn>()) pending.Enqueue(edge.Name);
        }
        return false;
    }

    static TypeNode[] InnerFactoryCallTypeArgumentsSource(SourceInnerFactory factory, IReadOnlyList<TypeNode> arguments)
    {
        var inner = factory.Inner;
        if (arguments.Count != inner.Arity) throw new InvalidOperationException(
            $"inner construction '{inner.Name}' has {arguments.Count} type arguments; expected {inner.Arity}");
        var captured = inner.OuterCount;
        for (var index = 0; index < factory.TypeArgs.Length; index++)
            if (factory.TypeArgs[index] == InnerFactoryBottomTypeArgument
                && arguments[captured + index] is not TypeNode.Fqn { Args: null, Name: "kotlin.Nothing" })
                throw new InvalidOperationException($"inner construction '{inner.Name}' through a star-projected outer must use kotlin.Nothing "
                    + $"for owner-dependent type argument {index}");
        return factory.TypeArgs.Select((position, index) => (position, index)).Where(row => row.position >= 0)
            .OrderBy(row => row.position).Select(row => BirGraphValue.CopyType(arguments[captured + row.index])).ToArray();
    }

    static BirGraphValue LowerProjectedConstructionSource(BirGraphValue node, SourceRewriteState state,
        IReadOnlySet<int> existentialTypes = null, IReadOnlySet<int> existentialMethods = null)
    {
        BirGraphValue BindOuter() =>
            BindStarInnerConstructionSource(node, existentialTypes, existentialMethods, state);
        if (node is not BirNew construction || construction.Type.OrDefault() is not TypeNode.Fqn { Args: { Length: > 0 } } owner
            || !construction.MemberSignature.HasValue
            || !construction.Args.HasValue || construction.MemberSignature.Value.Length != construction.Args.Value.Length) return BindOuter();
        if (!owner.Args.Any(ContainsExistentialProjection))
        {
            // Binding clears the source ctor ID before physical method/class clones
            // exist. Keep its producer-selected factory for calls forwarding a TV.
            if (owner.Args.Any(a => a is TypeNode.Tv) && construction.ConstructorDeclarationId.OrDefault() is string ctor)
                construction.ReferencedProjectedFactory = state.References.SelectProjectedConstructor(owner, StorageFactoryId(ctor));
            return BindOuter();
        }
        var signature = construction.MemberSignature.Value;
        var id = construction.ConstructorDeclarationId.OrDefault();
        var factoryId = id == null ? null : StorageFactoryId(id);
        var factory = factoryId == null || owner.DeclarationAssembly != null ? default
            : state.Declarations.ProjectedConstructors.GetValueOrDefault(factoryId);
        var referencedFactory = factory.Plan == null ? state.References.SelectProjectedConstructor(owner, factoryId) : null;
        var plan = factory.Plan ?? state.References.ConstructorPlan(referencedFactory, nativeNames: false);
        if (id != null && state.Projection.ProjectedConstructorArguments(
            state.Projection.SelectPhysicalClassApplication(owner), plan) is { } physicalArguments)
        {
            var innerFactoryId = ProjectedInnerFactoryId(id);
            if (plan.Captured > 0 && signature[0] is TypeNode.Fqn selectedOuter &&
                (owner.DeclarationAssembly == null
                    ? state.Declarations.ProjectedInnerFactories.TryGetValue(innerFactoryId, out var innerFactory)
                    : state.References.TryPhysicalInstanceFactory(selectedOuter, innerFactoryId, out innerFactory)))
            {
                var methodArgsOnly = plan.InnerSlots()
                    .Select(i => physicalArguments[i]).ToArray();
                var virtualCall = new BirCallInstance {
                    OwnerType = BirGraphValue.CopyType(innerFactory.Owner), Method = innerFactory.Name, DeclarationId = innerFactoryId,
                    LocalMethodDefinition = innerFactory.LocalDefinition,
                    Virtual = true, Sig = innerFactory.Parameters.Select(BirGraphValue.CopyType).ToArray(),
                    Recv = OptionalField<IBirExpression>.Of(construction.Args.Value[0]), Args = construction.Args.Value[1..],
                    TypeArgs = methodArgsOnly, Ret = innerFactory.Result,
                };
                BirGraphValue innerCall = virtualCall;
                if (innerFactory.Invoke != null)
                {
                    var contract = innerFactory.LocalContract ?? new SourceReferenceContract(innerFactory.Owner, new BirFunctionDeclaration {
                        Name = innerFactory.Name, Params = innerFactory.Parameters.Select(type => new BirParameter { Type = type }).ToArray(),
                        Ret = innerFactory.Result,
                    }, innerFactory.Invoke);
                    var outer = selectedOuter with { Args = owner.Args[..plan.Captured] };
                    innerCall = (BirGraphValue)BindReferenceContractSource(virtualCall, contract,
                        state.ReferenceArguments(outer, construction.Args.Value[0] as BirGraphValue), false, null, null);
                }
                state.MethodWitnesses.Add(innerCall, methodArgsOnly.Select((type, index) => (type, index)).ToDictionary(row => row.index, row => row.type));
                return innerCall;
            }
            var methodArgs = Enumerable.Range(0, physicalArguments.Length).Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
            var call = referencedFactory != null
                ? ProjectedCallableEntries.CallReferencedFactory(construction, referencedFactory, physicalArguments, state.References)
                : new BirCallStatic {
                Owner = new TypeNode.Fqn(factory.Owner), Method = factory.Name, DeclarationId = factoryId,
                    LocalMethodDefinition = factory.Definition,
                Sig = signature.Select(type => SupertypeGraph.SubstOwnerTvs(type, methodArgs)).ToArray(),
                Args = construction.Args, TypeArgs = physicalArguments, Ret = new TypeNode.Fqn(factory.Owner),
            };
            state.MethodWitnesses.Add(call, physicalArguments.Select((type, index) => (type, index))
                .ToDictionary(row => row.index, row => row.type));
            return call;
        }
        // A split frame belongs to the inner constructor itself. Do not
        // replace that construction first with an outer factory whose method
        // parameters require the original, unprovable joint constraint.
        var throughOuter = BindOuter();
        if (!ReferenceEquals(throughOuter, node)) return throughOuter;
        if (state.Projection.InterfaceCarrierConstruction(owner) is { } closed)
        {
            construction.Type = closed;
            return construction;
        }
        if (signature.Any(type => type == null) || !ConstructionHasHiddenWitnessSource(owner, state, signature)) return node;
        var result = state.Projection.Rewrite(owner);
        if (result is TypeNode.Fqn projected && projected.Name == owner.Name) return node;
        NotSupportedException UnsupportedArgument() => new(
            $"bir2cir: projected constructor `{owner.Name}` has a ref/out or pointer parameter; "
            + "the object[] reflection ABI cannot carry it");
        if (signature.Any(ContainsManagedReference)) throw UnsupportedArgument();
        var locals = state.Demand.Preparation.Bindings.SourceDefinitions.Keys.ToHashSet(StringComparer.Ordinal);
        var definition = ProjectedConstructorDefinition(construction, owner, state, locals);
        if (definition.MemberRef.OrDefault()?.ParameterTypes.Any(ContainsManagedReference) == true)
            throw UnsupportedArgument();
        var systemType = new TypeNode.Fqn("System.Type");
        var constructorType = new TypeNode.Fqn("System.Reflection.ConstructorInfo");
        var any = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any"));
        var invocation = ForeignStarProjectionBinding.SourceCall("starProjectionConstruct",
            [constructorType, new TypeNode.Array(systemType), new TypeNode.Array(any)], any,
                definition,
                new BirNewArray { Elem = systemType, Elems = owner.Args.Select((argument, index) => (IBirExpression)new BirClassReference {
                    Type = ProjectedConstructionFallback(SharedProjectedClassWitness(owner, index, state)
                        ?? argument, state.References, locals),
                }).ToArray() },
                new BirNewArray { Elem = any, Elems = construction.Args.Value.ToArray() });
        ForeignStarProjectionBinding.RequireRuntimeFallback();
        return IsObjectish(result) ? invocation : new BirCast {
            Type = BirGraphValue.CopyType(result), E = OptionalField<IBirExpression>.Of(invocation),
        };
    }

    static BirConstructorDefinition ProjectedConstructorDefinition(BirNew construction, TypeNode.Fqn owner,
        SourceRewriteState state, IReadOnlySet<string> locals)
    {
        var refs = state.References;
        var result = new BirConstructorDefinition { FromHandleRef = ClrMemberReferences.FromMethodHandle(refs) };
        var identity = construction.ConstructorDeclarationId.OrDefault();
        var nativeKey = construction.ConstructorNativeKey.OrDefault();
        if (nativeKey == null)
        {
            if (identity == null)
                throw new InvalidOperationException($"bir2cir: projected construction of '{owner.Name}' lacks a selected constructor");
            if (owner.DeclarationAssembly == null && locals.Contains(owner.Name))
            {
                result.Owner = owner with { Args = null };
                result.ConstructorDeclarationId = identity;
                return result;
            }
        }
        var selected = nativeKey != null
            ? refs.SelectedNativeConstructor(ClrMemberResolution.ResolveOwnerType(owner, refs), nativeKey)
            : refs.SelectedReferenceConstructor(owner, identity);
        var declarer = selected.DeclaringType;
        var frame = declarer.GetGenericArguments().Select(parameter => (TypeNode)new TypeNode.Tv(
            "type", parameter.GenericParameterPosition)).ToArray();
        result.MemberRef = ClrMemberReferences.MemberRefOf(refs, locals, selected, MemberRefNode.Kinds.Ctor,
            declarer, frame, exactSignature: true);
        return result;
    }

    static bool ConstructionHasHiddenWitnessSource(TypeNode.Fqn owner, SourceRewriteState state, TypeNode[] signature = null)
    {
        var frame = state.Projection.ClassApplicationLayout(owner);
        return owner.Args.Where((argument, index) => (frame == null || frame.PhysicalSlot(index).Representation
                is NullableRepresentationFrame.Role.Ordinary or NullableRepresentationFrame.Role.Nullable)
            && ContainsExistentialProjection(argument)
            && (SharedProjectedClassWitness(owner, index, state) == null
                || signature?.Any(parameter => NeedsOperandWitness(parameter, index)) == true)
            && (state.Demand.NativeProofs.ExactTypeArgument(owner, index)
                || StripSourceNullability(argument) is not TypeNode.Fqn nominal
                || !state.Projection.TryExistentialCarrier(nominal, out var carrier)
                || StripSourceNullability(state.Projection.Rewrite(argument)) != carrier)).Any();
    }

    static bool NeedsOperandWitness(TypeNode parameter, int index)
    {
        if (StripSourceNullability(parameter) is TypeNode.Tv) return false;
        var used = false;
        BirGraphNameFields.VisitTypeNodes(parameter, node => used |= node is TypeNode.Tv { Scope: "type" } tv && tv.I == index);
        return used;
    }

    static TypeNode.Fqn SharedProjectedClassWitness(TypeNode.Fqn owner, int index, SourceRewriteState state)
        => StripSourceNullability(owner.Args[index]) is TypeNode.Fqn constructed && ContainsExistentialProjection(constructed)
            && state.Projection.TryExistentialCarrier(constructed, out _)
                ? state.Projection.ClassStorageWitness(state.Projection.SelectPhysicalClassApplication(owner).Slot(index), null, false)?.Class : null;
}
