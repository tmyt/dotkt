using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinOverrideSlotBridge
{
    const string InsertContract = "DotKt.Runtime.CompilerServices.KotlinListInsertSource";
    const string TryInsertMember = "dotktTrySourceInsert";
    static readonly TypeNode InsertIndex = new TypeNode.Fqn("System.Int32"),
        InsertElement = new TypeNode.Fqn("System.Object"),
        InsertResult = new TypeNode.Fqn("System.Boolean");
    static readonly TypeNode[] PhysicalInsertSignature = [InsertElement, InsertIndex, InsertElement];

    sealed record SourceInsertBinding(BirFunctionDeclaration Native, BirMethodImpl Slot, BirFunctionDeclaration Source);

    static bool IsSourceInsertCandidate(SelectedSlot slot) => slot.IsInterface && slot.Implementation.Arity == 0
        && slot.DescriptorMember == "Insert" && slot.Parameters.Length == 2 && IsVoid(slot.Return)
        // A referenced interface can reach IList through its physical graph.
        // The selected override, not the reached face, owns the Kotlin operation.
        && (slot.Referenced
            ? slot.SelectedReferenceOverride is { Owner: TypeNode.Fqn { Name: "kotlin.collections.MutableList" },
                Member: "add", Kind: "method", DeclarationId: not null }
            : slot.SemanticSpec.Name == "kotlin.collections.MutableList" && slot.IdentityName == "add");

    static bool IsIndexedSourceInsert(BirFunctionDeclaration source) => !source.Static.OrDefault()
        && !source.FakeOverride.OrDefault() && !source.PhysicalSlotBridge.OrDefault()
        && source.Params.OrEmpty().Length == 2 && source.TypeParams.OrEmpty().Length == 0
        && source.Overrides.OrEmpty().Any(edge => edge.DeclarationId.HasValue
            && edge.Owner.OrDefault() is TypeNode.Fqn { Name: "kotlin.collections.MutableList" }
            && edge.Member.OrDefault() == "add" && edge.Kind.OrDefault() == "method");

    // Keep the published interface mapping in both declaration views. Only a
    // runtime slot selected on this owner can supply the guarded write body.
    static Action PublishSourceInserts(FinalSourceContext context)
    {
        var providers = new Dictionary<IBirTypeDeclaration, BirFunctionDeclaration>(ReferenceEqualityComparer.Instance);
        var pending = new List<(IBirTypeDeclaration Owner, SourceInsertBinding Binding, BirBranch Branch)>();
        var localContract = context.Index.Declarations.GetValueOrDefault(InsertContract)?.Methods.OrEmpty()
            .Single(method => method.Name.OrDefault() == TryInsertMember);
        var (signature, result) = localContract == null
            ? context.References.CollectionSlotSignature(InsertContract, TryInsertMember)
            : (localContract.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(), localContract.Ret.Value);
        foreach (var owner in context.Index.Declarations.Values)
        {
            if (owner.Kind.OrDefault() != "class" ||
                !context.SourceInserts.ContainsKey(owner) && !owner.Methods.OrEmpty().Any(IsIndexedSourceInsert)) continue;
            var name = "dotkt$trySourceInsert";
            for (var suffix = 0; owner.Methods.OrEmpty().Any(method => method.Name.OrDefault() == name); suffix++)
                name = "dotkt$trySourceInsert$" + suffix;
            if (signature is not { Length: 3 } || result == null)
                throw new InvalidOperationException("Kotlin indexed insertion contract has no declaration signature");
            // Own the source call before the normal type and declaration-ID
            // passes. Only the check of final CLR targets is completed later.
            var body = new List<IBirStatement>();
            foreach (var binding in context.SourceInserts.GetValueOrDefault(owner) ?? [])
            {
                RebindForwardedArguments(binding.Source);
                var branch = new BirBranch { Cond = OptionalField<IBirExpression>.Of(Flag(false)),
                    Body = binding.Source.Body.Value.Append(Result(Flag(true))).ToArray() };
                pending.Add((owner, binding, branch));
                body.Add(new BirIf { Branches = new[] { branch } });
            }
            body.Add(Result(Flag(false)));
            var method = MaterializedExecutable.NormalizeSource(new BirFunctionDeclaration {
                Name = name, Vis = "protected", Generated = true, Virtual = true, PhysicalSlotBridge = true,
                Static = false, Override = false, Abstract = false, ObjectOverride = false,
                Params = new[] { Param("face", signature[0]), Param("index", signature[1]), Param("element", signature[2]) },
                Ret = result, Body = body.ToArray(),
                Attrs = Array.Empty<BirAttribute>(), ClrInterfaceImpls = Array.Empty<BirMethodImpl>(),
            });
            RoundtripMetadata.PublishPhysicalDeclaration(method,
                DeclarationIdentityBinding.PhysicalOnlyId(owner.Name.Value, "list-source-insert"));
            owner.Interfaces = owner.Interfaces.OrEmpty().Append(new TypeNode.Fqn(InsertContract)).ToArray();
            context.Append(owner, method);
            context.Attach(owner, method, SourceImplDescriptor(new TypeNode.Fqn(InsertContract), TryInsertMember,
                0, signature, result, null, false, null), true);
            providers.Add(owner, method);
        }
        return () => {
            if (context.ReferenceBuild) return;
            foreach (var (owner, binding, branch) in pending)
            {
                var args = Enumerable.Range(0, TypeParameterFrame.Count(owner)).Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray();
                var self = new TypeNode.Fqn(owner.Name.Value, args.Length == 0 ? null : args);
                branch.Cond = OptionalField<IBirExpression>.Of(RenderGuard(self, binding, context));
            }
            foreach (var (owner, method) in providers)
                if (Parent(owner, context, providers) is { } parent)
                    ((BirReturn)method.Body.Value[^1]).Value = OptionalField<IBirExpression>.Of(parent);
        };
    }

    static IBirExpression Parent(IBirTypeDeclaration owner, FinalSourceContext context,
        Dictionary<IBirTypeDeclaration, BirFunctionDeclaration> providers)
    {
        for (var application = owner.Base.OrDefault() as TypeNode.Fqn; application != null;)
        {
            if (context.Index.Declarations.TryGetValue(application.Name, out var parent))
            {
                if (providers.TryGetValue(parent, out var method))
                    return Invoke(application, method.Name.Value) with {
                        LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(method),
                    };
                application = parent.Base.OrDefault() is TypeNode.Fqn next
                    ? (TypeNode.Fqn)SupertypeGraph.SubstOwnerTvs(next, application.Args ?? []) : null;
                continue;
            }
            if (context.References.CompilerInterfaceBaseTarget(application, InsertContract, TryInsertMember) is not { } target)
                return null;
            var call = Invoke(target.Owner, target.Method.Name);
            call.MemberRef = BirMemberReference.FromPhysical(ClrMemberReferences.MemberRefOf(context.References,
                context.LocalNames, target.Method, MemberRefNode.Kinds.Method, target.Method.DeclaringType, target.Owner.Args));
            return call;
        }
        return null;

        static BirCallInstance Invoke(TypeNode.Fqn type, string member) => new() {
            OwnerType = type, Method = member, Recv = new BirThis(), Virtual = false, Super = true,
            Sig = PhysicalInsertSignature, Ret = InsertResult, Args = new IBirExpression[] { Local("face"), Local("index"), Local("element") },
        };
    }

    static BirConditional RenderGuard(TypeNode.Fqn self, SourceInsertBinding binding, FinalSourceContext context)
    {
        var face = (TypeNode.Fqn)binding.Slot.Owner.Value;
        var parms = binding.Slot.Params.Value;
        var nativeType = BirTypeLowering.SelectedDelegateCarrier(
            MemberRefNode.Void, parms.Select(SignatureValueTypes.Of).ToArray(), context.References);
        var ctor = BirMemberReference.FromPhysical(ClrMemberResolution.DelegateConstructorReference(
            context.LocalNames, context.References, nativeType));
        BirNewBoundDelegate Capture(bool actual) => new() {
            OwnerType = actual ? face : self, CalleeOwner = actual ? face : self,
            Recv = new BirThis(), Method = actual ? binding.Slot.Member.Value : binding.Native.Name.Value,
            Sig = actual ? parms : binding.Native.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(),
            FuncType = nativeType, DelegateCtorRef = (BirMemberReference)ctor.DeepClone(), Virtual = actual,
            LocalMethodDefinition = actual ? null : RuntimeMethodDefinitions.IdentityOf(binding.Native),
            MemberRef = actual ? RuntimeMethodDefinitions.SelectedInterfaceDelegateTarget(binding.Slot, context.LocalNames, context.References) : default,
            SourceClrBoundary = true,
        };
        var sameTarget = new BirCallInstance { OwnerType = new TypeNode.Fqn("System.Delegate"), Method = "Equals",
            Recv = Capture(false), Virtual = true, Sig = new[] { InsertElement }, Ret = InsertResult,
            Args = new IBirExpression[] { Capture(true) },
        };
        return new() {
            Type = InsertResult,
            Cond = OptionalField<IBirExpression>.Of(new BirBinaryOperation { Op = "==", Lhs = Local("face"),
                Rhs = new BirClassReference { Type = face } }),
            Then = OptionalField<IBirExpression>.Of(sameTarget), Else = OptionalField<IBirExpression>.Of(Flag(false)),
        };
    }

    static void RebindForwardedArguments(BirFunctionDeclaration source)
    {
        var parameterNames = source.Params.Value.Select(parameter => parameter.Name.Value).ToArray();
        void Rebind(BirGraphValue node)
        {
            if (node is BirLocal local && local.Name.OrDefault() is { } name)
            {
                if (name == parameterNames[0]) local.Name = "index";
                else if (name == parameterNames[1]) local.Name = "element";
            }
            node.VisitChildren(Rebind);
        }
        foreach (var statement in source.Body.Value) Rebind((BirGraphValue)statement);
    }

    static BirParameter Param(string name, TypeNode type) => new() { Name = name, Type = type };
    static BirLocal Local(string name) => new() { Name = name };
    static BirReturn Result(IBirExpression value) => new() { Value = OptionalField<IBirExpression>.Of(value) };
    static BirConstant Flag(bool value) => new() { Type = InsertResult, Value = new BirLiteral.BooleanLiteral(value) };
}
