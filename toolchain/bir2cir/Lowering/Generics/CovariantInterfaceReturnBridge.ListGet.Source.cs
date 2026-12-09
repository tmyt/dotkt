using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CovariantInterfaceReturnBridge
{
    const string ListGetContract = "DotKt.Runtime.CompilerServices.KotlinListGetSource";
    const string ListGetMatches = "dotktListUsesSourceGet", ListGetValue = "dotktListGetValue";
    static readonly TypeNode ListGetObject = new TypeNode.Fqn("System.Object"),
        ListGetInt = new TypeNode.Fqn("System.Int32"), ListGetBool = new TypeNode.Fqn("System.Boolean");
    sealed record SourceListGetter(BirFunctionDeclaration Target);
    sealed record SourceListProvider(TypeNode.Fqn Owner, BirFunctionDeclaration Matches);

    internal sealed class PendingListGetters(Action complete)
    {
        Action pending = complete;
        internal void CompletePhysical()
        {
            var action = pending ?? throw new InvalidOperationException("List getter bindings already completed");
            pending = null;
            action();
        }
    }

    static bool SourceListGet(BirFunctionDeclaration method) => !method.Static.OrDefault()
        && !method.PhysicalSlotBridge.OrDefault() && method.Params.OrEmpty().Length == 1
        && method.TypeParams.OrEmpty().Length == 0 && method.Overrides.OrEmpty().Any(SourceListGet);
    static bool SourceListGet(BirOverride edge) => SourceListGet(edge.DeclarationId.OrDefault(),
        (edge.Owner.OrDefault() as TypeNode.Fqn)?.Name, edge.Member.OrDefault(), edge.Kind.OrDefault());
    static bool SourceListGet(string identity, string owner, string member, string kind) => identity != null
        && kind == "method" && member == "get" && owner is "kotlin.collections.List" or "kotlin.collections.MutableList";

    static void RecordSourceListGetter(SourceDefinition owner, BirFunctionDeclaration implementation,
        BirFunctionDeclaration target, bool selectedListGet, bool metadataBuild)
    {
        if (metadataBuild || owner.Kind != "class" || !selectedListGet || !SourceListGet(implementation)) return;
        if (!target.PhysicalSlotBridge.OrDefault())
            throw new InvalidOperationException("A selected list forwarder has no native bridge ownership");
        if (!owner.ListGetters.Any(old => ReferenceEquals(old.Target, target)))
            owner.ListGetters.Add(new(target));
    }

    static PendingListGetters PublishSourceListGetters(IReadOnlyDictionary<string, SourceDefinition> definitions,
        ReferenceMetadataIndex refs, Action<BirFileDeclaration, IBirTypeDeclaration, BirFunctionDeclaration> publish,
        bool metadataBuild)
    {
        var providers = new Dictionary<string, SourceListProvider>(StringComparer.Ordinal);
        var completed = new HashSet<string>(StringComparer.Ordinal);
        var completions = new List<Action>();
        var localTypes = definitions.Keys.ToHashSet(StringComparer.Ordinal);
        BirFunctionDeclaration Contract(string member) => definitions.TryGetValue(ListGetContract, out var contract)
            ? contract.Methods.Single(method => method.Name.OrDefault() == member) : null;
        foreach (var owner in definitions.Values) Ensure(owner);
        return new(() => { foreach (var completion in completions) completion(); });

        SourceListProvider Parent(TypeNode.Fqn application, out TypeNode.Fqn referencedBase)
        {
            referencedBase = null;
            if (application == null) return null;
            if (!definitions.TryGetValue(application.Name, out var parent))
            {
                referencedBase = application;
                return null;
            }
            Ensure(parent);
            if (providers.TryGetValue(parent.Name, out var provider)) return provider with { Owner = application };
            return parent.Declaration.Base.OrDefault() is TypeNode.Fqn next
                ? Parent((TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(next, application.Args ?? []), out referencedBase) : null;
        }

        void Ensure(SourceDefinition owner)
        {
            if (!completed.Add(owner.Name) || owner.Kind != "class") return;
            var implementations = owner.Methods.Where(SourceListGet).ToArray();
            if (implementations.Length == 0) return;
            if (implementations.Length != 1)
                throw new InvalidOperationException("A Kotlin List declaration has multiple selected get implementations");
            var matchesSignature = Contract(ListGetMatches) is { } matchContract
                ? (Parameters: SourceParameterTypes(matchContract), Return: matchContract.Ret.OrDefault())
                : refs.CollectionSlotSignature(ListGetContract, ListGetMatches);
            var getSignature = Contract(ListGetValue) is { } getContract
                ? (Parameters: SourceParameterTypes(getContract), Return: getContract.Ret.OrDefault())
                : refs.CollectionSlotSignature(ListGetContract, ListGetValue);
            var matchesInput = matchesSignature.Parameters?.Single();
            var matchesResult = matchesSignature.Return;
            var getInput = getSignature.Parameters?.Single();
            var getResult = getSignature.Return;
            if (matchesInput == null || getInput == null || matchesResult == null || getResult == null)
                throw new InvalidOperationException("Kotlin List source-get contract has no declaration signature");
            var implementation = implementations[0];
            var sourceSelf = new TypeNode.Fqn(owner.Name, owner.OwnArguments.Length == 0 ? null : owner.OwnArguments);
            var baseType = owner.Declaration.Base.OrDefault() as TypeNode.Fqn;
            var parent = Parent(baseType, out var referencedBase);
            var inherited = parent == null && referencedBase != null && refs != null
                ? refs.CompilerInterfaceBaseTarget(referencedBase, ListGetContract, ListGetMatches) : null;
            IBirExpression baseCall = parent != null ? new BirCallInstance {
                OwnerType = parent.Owner, Method = parent.Matches.Name, DeclarationId = parent.Matches.DeclarationId,
                LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(parent.Matches),
                Recv = new BirThis(), Virtual = false, Super = true,
                Sig = new TypeNode[] { matchesInput }, Ret = matchesResult,
                Args = new IBirExpression[] { new BirLocal { Name = "face" } },
            } : inherited is { } baseTarget ? new BirCallInstance {
                OwnerType = baseTarget.Owner, Method = baseTarget.Method.Name, Recv = new BirThis(), Virtual = false, Super = true,
                Sig = new TypeNode[] { matchesInput }, Ret = matchesResult,
                MemberRef = BirMemberReference.FromPhysical(ClrMemberReferences.MemberRefOf(refs, localTypes,
                    baseTarget.Method, MemberRefNode.Kinds.Method, baseTarget.Method.DeclaringType, baseTarget.Owner.Args)),
                Args = new IBirExpression[] { new BirLocal { Name = "face" } },
            } : new BirConstant { Type = matchesResult, Value = new BirLiteral.BooleanLiteral(false) };
            var matches = Method(Fresh("dotkt$listUsesSourceGet", owner.Methods.Select(m => m.Name.OrDefault())),
                "face", matchesInput, matchesResult, new IBirStatement[] { new BirReturn { Value = E(baseCall) } });
            if (!metadataBuild)
                completions.Add(() => {
                var self = new TypeNode.Fqn(owner.Name, owner.OwnArguments.Length == 0 ? null : owner.OwnArguments);
                var physicalLocalTypes = definitions.Values.Select(definition => definition.Name).ToHashSet(StringComparer.Ordinal);
                var body = new List<IBirStatement>();
                foreach (var selected in owner.ListGetters)
                foreach (var descriptor in selected.Target.ClrInterfaceImpls.OrEmpty())
                {
                    if (descriptor.Owner.OrDefault() is not TypeNode.Fqn { Args.Length: 1 } face
                        || descriptor.Member.OrDefault() != "get_Item" || descriptor.Arity.OrDefault() != 0
                        || descriptor.Params.OrEmpty().Length != 1 || !descriptor.Ret.HasValue
                        || ReferenceMetadataReader.StripGenericArity(face.Name) is not
                            ("System.Collections.Generic.IReadOnlyList" or "System.Collections.Generic.IList")) continue;
                    var field = Fresh("dotkt$listGetMatch", owner.Declaration.Fields.OrEmpty().Select(f => f.Name.OrDefault()));
                    var cache = new BirFieldDeclaration {
                        Name = field, Type = ListGetInt, Vis = "private", Static = false,
                    };
                    owner.Declaration.Fields = owner.Declaration.Fields.OrEmpty().Append(cache).ToArray();
                    BirFieldGet State() => LocalFieldDefinitions.Select(new BirFieldGet { OwnerType = self, Recv = new BirThis(), Name = field }, cache);
                    var function = new TypeNode.Fqn("System.Func`2", new[] { descriptor.Params.Value[0], descriptor.Ret.Value });
                    var constructor = BirMemberReference.FromPhysical(ClrMemberResolution.DelegateConstructorReference(physicalLocalTypes, refs, function));
                    BirNewBoundDelegate Capture(bool actual) => new() {
                        OwnerType = actual ? face : self, CalleeOwner = actual ? face : self,
                        Recv = new BirThis(), Method = actual ? descriptor.Member.Value : selected.Target.Name.Value,
                        Sig = actual ? descriptor.Params.Value : SourceParameterTypes(selected.Target),
                        FuncType = function, DelegateCtorRef = (BirMemberReference)constructor.DeepClone(), Virtual = actual,
                        LocalMethodDefinition = actual ? null : RuntimeMethodDefinitions.IdentityOf(selected.Target),
                        MemberRef = actual ? RuntimeMethodDefinitions.SelectedInterfaceDelegateTarget(descriptor, physicalLocalTypes, refs) : default,
                        // Both sides name native-ABI getters, not Kotlin function values.
                        // A callback return adapter would change the target being compared.
                        SourceClrBoundary = true,
                    };
                    var same = new BirCallInstance { OwnerType = new TypeNode.Fqn("System.Delegate"), Method = "Equals",
                        Recv = Capture(false), Virtual = true, Sig = new TypeNode[] { ListGetObject }, Ret = ListGetBool,
                        Args = new IBirExpression[] { Capture(true) } };
                    body.Add(new BirIf { Branches = new[] { new BirBranch {
                        // This body is born after source equality/type projection;
                        // compare the exact native type tokens with physical ceq.
                        Cond = new BirBinaryOperation { Op = "==", Lhs = new BirLocal { Name = "face" },
                            Rhs = new BirClassReference { Type = face } },
                        Body = new IBirStatement[] {
                            new BirIf { Branches = new[] { new BirBranch {
                                Cond = new BirBinaryOperation { Op = "==", Lhs = State(), Rhs = Number(0) },
                                Body = new IBirStatement[] { LocalFieldDefinitions.Select(new BirSetField { OwnerType = self, Recv = new BirThis(), Name = field,
                                    Value = new BirConditional { Type = ListGetInt, Cond = same, Then = Number(1), Else = Number(2) } }, cache) },
                            } } },
                            new BirIf { Branches = new[] { new BirBranch {
                                Cond = new BirBinaryOperation { Op = "==", Lhs = State(), Rhs = Number(1) },
                                Body = new IBirStatement[] { new BirReturn { Value = new BirConstant {
                                    Type = ListGetBool, Value = new BirLiteral.BooleanLiteral(true) } } },
                            } } },
                        },
                    } } });
                }
                body.AddRange(matches.Body.Value);
                matches.Body = body.ToArray();
                });
            var value = metadataBuild ? (IBirExpression)new BirConstant {
                Type = getResult, Value = new BirLiteral.NullLiteral(),
            } : new BirCallInstance {
                OwnerType = sourceSelf, Method = implementation.Name, DeclarationId = implementation.DeclarationId,
                LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(implementation),
                Recv = new BirThis(), Virtual = true, ClrOwnerResolved = true, _exactExistentialBridgeOwnerCall = true,
                Sig = implementation.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(),
                Ret = implementation.Ret, DynRet = implementation.Ret,
                Args = new IBirExpression[] { new BirLocal { Name = "index" } },
            };
            var get = Method(Fresh("dotkt$listGetValue", owner.Methods.Select(m => m.Name.OrDefault())),
                "index", getInput, getResult, new IBirStatement[] { new BirReturn { Value = E(value) } });
            owner.Declaration.Interfaces = owner.Declaration.Interfaces.OrEmpty().Append(new TypeNode.Fqn(ListGetContract)).ToArray();
            Publish(matches, ListGetMatches, matchesInput, matchesResult);
            Publish(get, ListGetValue, getInput, getResult);
            providers.Add(owner.Name, new(sourceSelf, matches));

            void Publish(BirFunctionDeclaration method, string member, TypeNode parameter, TypeNode result)
            {
                RoundtripMetadata.PublishPhysicalDeclaration(method,
                    DeclarationIdentityBinding.PhysicalOnlyId(owner.Name, "list-source-get:" + member));
                PublishSourceBridge(owner, method, publish);
                KotlinOverrideSlotBridge.AddSourceImpl(method, SourceDescriptor(new TypeNode.Fqn(ListGetContract), member,
                    0, new[] { parameter }, result, null, false), true);
            }
        }
    }

    static OptionalField<IBirExpression> E(IBirExpression expression) => OptionalField<IBirExpression>.Of(expression);
    static BirConstant Number(int value) => new() { Type = ListGetInt, Value = new BirLiteral.IntegerLiteral(value) };
    static string Fresh(string prefix, IEnumerable<string> names)
    {
        var used = names.ToHashSet(StringComparer.Ordinal);
        var name = prefix;
        for (var index = 0; used.Contains(name); index++) name = prefix + "$" + index;
        return name;
    }
    static BirFunctionDeclaration Method(string name, string parameter, TypeNode input, TypeNode result, IBirStatement[] body)
        => MaterializedExecutable.NormalizeSource(new BirFunctionDeclaration {
        Name = name, Static = false, Override = false, Virtual = true, Abstract = false, ObjectOverride = false,
        Vis = "protected", Generated = true, PhysicalSlotBridge = true, Attrs = Array.Empty<BirAttribute>(),
        Params = new[] { new BirParameter { Name = parameter, Type = input } }, Ret = result, Body = body,
        ClrInterfaceImpls = Array.Empty<BirMethodImpl>(),
    });
}
