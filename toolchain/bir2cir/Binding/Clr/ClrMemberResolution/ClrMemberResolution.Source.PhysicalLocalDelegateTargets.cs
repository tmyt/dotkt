using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using static SelectedLocalStaticCallable;

static partial class ClrMemberResolution
{
    // Revisit constructions only at the physical clock: a declared Unit return
    // is void here, but a method variable instantiated at Unit is a value. This
    // is not a replay of the earlier call/argument target-stamping pass.
    internal static void ResolvePhysicalLocalDelegateTargets(IReadOnlyList<BirFileDeclaration> roots,
        ReferenceMetadataIndex refs, IReadOnlyDictionary<string, string> localCarriers = null)
    {
        refs = refs ?? throw new ArgumentNullException(nameof(refs));
        var owners = SourceLocalDelegateOwners(roots);
        var localTypes = owners.Keys.ToHashSet(StringComparer.Ordinal);
        var selectedMethods = owners.SelectMany(owner => owner.Value.Select(method => (Owner: owner.Key, Method: method)))
            .Where(entry => entry.Method.LocalMethodDefinition != null).ToLookup(entry => entry.Method.LocalMethodDefinition);
        void Bind(BirGraphValue node)
        {
            if (node is BirNewClosure closure)
            {
                var selected = closure.LocalMethodDefinition
                    ?? throw new InvalidOperationException($"bir2cir: closure '{closure.ClosureType.OrDefault()}' has no selected invoke declaration");
                var entry = selectedMethods[selected].SingleOrDefault();
                if (entry.Method == null || closure.ClosureType.OrDefault() is not TypeNode.Fqn closureOwner
                    || !IsLocalOwner(closureOwner) || closureOwner.Name != entry.Owner)
                    throw new InvalidOperationException("bir2cir: closure application disagrees with its selected invoke declaration");
                if (closure.FuncType.OrDefault() is TypeNode.Fn { Suspend: false } target && entry.Method.Ret.HasValue)
                {
                    var ownerArguments = closure.TypeArgs.OrEmpty();
                    TypeNode Close(TypeNode type) => CloseDelegateArgumentSlot(type, ownerArguments, []);
                    Reconcile(closure, BirTypeLowering.PhysicalDelegate(Close(entry.Method.Ret.Value),
                        entry.Method.Params.Value.Select(parameter => Close(parameter.Type.Value)).ToArray()), target);
                }
                return;
            }
            if (node is not BirNewDelegate direct) return;
            if (direct.MemberRef.OrDefault() is BirMemberReference reference)
            {
                // The reference is already selected; close its exact physical
                // slots without consulting declarations on a same-named type.
                if (reference.ParameterTypes.HasValue && reference.ReturnType.HasValue
                    && direct.FuncType.OrDefault() is TypeNode.Fn { Suspend: false } requested)
                {
                    var ownerArguments = (reference.DeclaringType.OrDefault() as TypeNode.Fqn)?.Args ?? Array.Empty<TypeNode>();
                    var methodArguments = direct.TypeArgs.OrEmpty();
                    var natural = BirTypeLowering.PhysicalDelegate(
                        PhysicalReferencedDelegateSlot(reference.ReturnType.Value, ownerArguments, methodArguments),
                        reference.ParameterTypes.Value.Select(type =>
                            PhysicalReferencedDelegateSlot(type, ownerArguments, methodArguments)).ToArray());
                    Reconcile(direct, natural, requested);
                }
                return;
            }
            var owner = direct.CalleeOwner.OrDefault() as TypeNode.Fqn;
            var methodArgs = direct.TypeArgs.OrEmpty();
            var ownerArgs = owner?.Args ?? Array.Empty<TypeNode>();
            BirFunctionDeclaration declaration;
            TypeNode[] parameters;
            if (direct.LocalMethodDefinition is { } selectedLocal)
            {
                var entry = selectedMethods[selectedLocal].SingleOrDefault();
                if (entry.Method == null || owner == null || !IsLocalOwner(owner) || owner.Name != entry.Owner)
                    throw new InvalidOperationException("bir2cir: static delegate application disagrees with its selected MethodDef");
                declaration = entry.Method;
                parameters = declaration.Params.Value.Select(parameter => parameter.Type.Value).ToArray();
            }
            else
            {
                if (owner == null || !IsLocalOwner(owner) || !owners.TryGetValue(owner.Name, out var methods)
                    || direct.Method.OrDefault() is not { } name || direct.Sig.OrDefault() is not { } wanted
                    || wanted.Any(type => type == null) || methodArgs.Any(type => type == null)) return;
                var matches = SelectLocalDelegateTargets(SourceLocalDelegateCandidates(methods), name,
                    direct.DeclarationId.OrDefault(), wanted, ownerArgs, methodArgs, functionSignature: false);
                if (matches.Length != 1)
                    throw new InvalidOperationException($"bir2cir: {((BirGraphNode)node).Tag} target '{owner.Name}.{name}' resolves to {matches.Length} exact local methods");
                declaration = methods[matches[0].Index];
                parameters = matches[0].Parameters;
                direct.LocalMethodDefinition = RuntimeMethodDefinitions.LocalDefinition(declaration);
            }
            if (declaration.Params.Value.Any(parameter => parameter.FunctionSignatureType.HasValue))
                direct.CalleeParams = declaration.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray();
            direct.Sig = parameters.Select(BirGraphValue.CopyType).ToArray();
            if (direct.FuncType.OrDefault() is TypeNode.Fn { Suspend: false } wantedDelegate && declaration.Ret.HasValue)
            {
                TypeNode Close(TypeNode type) => CloseDelegateArgumentSlot(type, ownerArgs, methodArgs);
                var natural = BirTypeLowering.PhysicalDelegate(Close(declaration.Ret.Value), parameters.Select(Close).ToArray());
                Reconcile(node, natural, wantedDelegate);
            }
            // Neither maintained construction has an args field. Captures are
            // not ordinary call arguments and must not acquire that slot policy.
        }
        void Reconcile(BirGraphValue node, TypeNode.Fn natural, TypeNode.Fn target)
        {
            if (!NeedsSlotAdapter(refs, localCarriers, natural, target)) return;
            if (!node.HasDeclaredDelegateSlot) MarkDelegateSlot(node, target, refs, localTypes);
            if (node is BirNewDelegate direct) direct.FuncType = natural;
            else ((BirNewClosure)node).FuncType = natural;
        }
        void Walk(BirGraphValue node)
        {
            if (node is null or IBirExecutablePayload) return;
            node.VisitOwnChildSlots((_, role, slot) => {
                if (role != BirGenericFrameRole.FrozenSourceFact) Walk(slot.Value);
            });
            Bind(node);
        }
        foreach (var root in roots) Walk(root);
    }

    static TypeNode PhysicalReferencedDelegateSlot(TypeNode type, TypeNode[] ownerArguments, TypeNode[] methodArguments)
        => type is TypeNode.Mod modifier ? PhysicalReferencedDelegateSlot(modifier.Of, ownerArguments, methodArguments)
            : CloseDelegateArgumentSlot(type, ownerArguments, methodArguments);
}
