using System.Text;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using DeclarationBinding = CurrentDeclarationBindings.DeclarationBinding;

static partial class FBoundStarProjectionErasure
{
    static SourceReferenceContract CreateReferenceContractSource(Owner owner, BirParameter[] originals,
        OptionalField<string> declaration, BirFunctionDeclaration slot, CarrierRealizationContext context,
        TypeNode.ByRef referenceResult = null)
    {
        var dependencies = SourceReferenceOwnerSlots(originals);
        if (referenceResult != null) VisitSourceReferenceVariables(referenceResult.Of, dependencies);
        if (dependencies.Count == 0) return null;
        var ownerParameters = TypeParameterFrame.Declarations(context.Definition(owner)).ToArray();
        var indices = dependencies.OrderBy(index => index).ToArray();
        if (indices.Any(index => index < 0 || index >= ownerParameters.Length))
            throw new InvalidOperationException("Managed-reference contract has no exact owner parameter frame");
        var mapping = indices.Select((index, position) => (index, position)).ToDictionary(pair => pair.index, pair => pair.position);
        var parameters = indices.Select(index => {
            var parameter = (BirTypeParameter)ownerParameters[index].DeepClone();
            if (parameter.Constraints.HasValue)
                parameter.Constraints = ReferenceBoundsSource(index, ownerParameters, dependencies,
                    context.Preparation.SourceSupertypes, context.References)
                    .Select(row => row.Bound).Distinct().Select(BirGraphValue.CopyType).ToArray();
            parameter.RewriteOwnTypeFieldsInPlace((_, _, type) => ReindexSourceReferenceVariables(type, mapping));
            parameter.Variance = default;
            return parameter;
        }).ToArray();
        RestoreReferenceParametersSource(originals, slot.Params.Value);
        foreach (var parameter in slot.Params.Value)
        {
            if (parameter.Type.HasValue) parameter.Type = ReindexSourceReferenceVariables(parameter.Type.Value, mapping);
            if (parameter.FunctionSignatureType.HasValue)
                parameter.FunctionSignatureType = ReindexSourceReferenceVariables(parameter.FunctionSignatureType.Value, mapping);
        }
        foreach (var parameter in slot.TypeParams.OrEmpty())
            parameter.RewriteOwnTypeFieldsInPlace((_, _, type) => ReindexSourceReferenceVariables(type, mapping));
        if (referenceResult != null) slot.Ret = ReindexSourceReferenceVariables(referenceResult, mapping);
        var name = owner.ErasedName + "$ref$" + Convert.ToHexString(Encoding.UTF8.GetBytes(slot.Name.OrDefault()));
        var allocated = context.Demand.AllocateTypeName(name);
        var invoker = ReferenceInvokerSource(allocated, indices.Length, slot);
        if (referenceResult != null) invoker.Vis = "internal";
        var slotId = slot.DeclarationId.OrDefault() ?? slot.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault()
            ?? DeclarationIdentityBinding.PhysicalOnlyId(allocated, "reference-slot");
        if (!slot.DeclarationId.HasValue && !slot.RoundtripDeclarationIdentity.HasValue)
            RoundtripMetadata.PublishPhysicalMethodDefinition(slot, slotId);
        var invokerId = DeclarationIdentityBinding.PhysicalOnlyId(allocated, "reference-invoker");
        RoundtripMetadata.PublishPhysicalMethodDefinition(invoker, invokerId);
        var definition = new BirInterfaceDefinition {
            Name = allocated, Kind = "interface", Generated = true, TypeParams = parameters,
            ManagedReferenceContract = new BirManagedReferenceContract {
                Owner = owner.Name, Declaration = declaration.IsPresent ? declaration : OptionalField<string>.Null,
                SlotId = slotId, InvokerId = invokerId, Slots = indices.ToArray(),
            },
            Interfaces = Array.Empty<TypeNode>(), Fields = Array.Empty<BirFieldDeclaration>(), Ctors = Array.Empty<BirConstructor>(),
            Methods = new[] { slot, invoker },
            Properties = Array.Empty<BirPropertyDeclaration>(), Attrs = Array.Empty<BirAttribute>(),
        };
        var source = context.Definition(owner);
        var root = context.Root(owner);
        var (scope, visibility) = context.ExistentialPlacement(root, source);
        if (scope != null) definition.NestedIn = scope;
        if (referenceResult != null) definition.Vis = "internal";
        else if (visibility != null) definition.Vis = visibility;
        context.AttachType(root, definition);
        context.Bindings.GetSource(slot);
        var implemented = new TypeNode.Fqn(allocated, indices.Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray());
        source.Interfaces = source.Interfaces.OrEmpty().Append(BirGraphValue.CopyType(implemented)).ToArray();
        return new(implemented, slot, invoker, context.Bindings.GetCapturedSource(slot));
    }

    // A constraint on the contract's B may be proved by A in the constructing
    // owner (B : A). Retain the row that proves it, in its original owner frame.
    static IEnumerable<(int OwnerSlot, TypeNode Bound)> ReferenceBoundsSource(int index, BirTypeParameter[] parameters,
        IReadOnlySet<int> retained, IReadOnlyDictionary<string, SupertypeGraph.Def> supertypes,
        ReferenceMetadataIndex references)
    {
        var visited = new HashSet<int>();
        bool Fits(TypeNode type)
        {
            var variables = new HashSet<int>();
            VisitSourceReferenceVariables(type, variables);
            return variables.IsSubsetOf(retained);
        }
        IEnumerable<(int OwnerSlot, TypeNode Bound)> Visit(int origin, TypeNode current)
        {
            if (StripSourceNullability(current) is TypeNode.Tv { Scope: "type" } variable && !retained.Contains(variable.I))
            {
                if (!visited.Add(variable.I)) yield break;
                foreach (var next in parameters[variable.I].Constraints.OrEmpty())
                    foreach (var result in Visit(variable.I, next)) yield return result;
            }
            else if (current != null)
            {
                if (Fits(current)) yield return (origin, current);
                else if (StripSourceNullability(current) is TypeNode.Fqn nominal)
                    foreach (var (ancestor, _) in SupertypeGraph.Reachable(new SupertypeGraph.Def { Base = nominal },
                        supertypes, references))
                        if (Fits(ancestor)) yield return (origin, ancestor);
            }
        }
        return parameters[index].Constraints.OrEmpty().SelectMany(bound => Visit(index, bound));
    }

    static IReadOnlyDictionary<DeclarationBinding, (int Index, TypeNode.Fqn Bound)[]> ReferenceStorageBounds(
        IReadOnlyDictionary<string, Owner> owners, IReadOnlyDictionary<string, SupertypeGraph.Def> supertypes,
        ReferenceMetadataIndex references)
    {
        var rows = new Dictionary<DeclarationBinding, HashSet<(int, TypeNode.Fqn)>>();
        foreach (var owner in owners.Values.Where(owner => owner.Needed))
        {
            var definition = (IBirTypeDeclaration)owner.DefinitionBinding.Source;
            foreach (var method in definition.Methods.OrEmpty())
                if (!method.Static.OrDefault()) Record(owner, method.Params.OrEmpty());
            if (owner.Inner && owner.SemanticOwner != null && owners.TryGetValue(owner.SemanticOwner, out var outer)
                && outer.Needed && definition is BirClassDefinition inner && !inner.Abstract.OrDefault())
                foreach (var constructor in inner.Ctors.OrEmpty())
                {
                    // The factory's ref contract belongs to the outer. Its own
                    // method formals cannot be part of the owner's parameters.
                    // The selected inner constructor uses the identical
                    // captured pointee constraints on the corresponding prefix.
                    var parameters = constructor.Params.OrEmpty().Skip(1);
                    Record(outer, parameters, owner.OuterCount);
                    Record(owner, parameters, owner.OuterCount);
                }
        }
        return rows.ToDictionary(row => row.Key, row => row.Value.ToArray());

        void Record(Owner owner, IEnumerable<BirParameter> parameters, int captured = int.MaxValue)
        {
            var slots = SourceReferenceOwnerSlots(parameters);
            slots.RemoveWhere(i => i >= captured);
            if (slots.Count == 0) return;
            var binding = owner.DefinitionBinding;
            var formals = TypeParameterFrame.Declarations((IBirTypeDeclaration)binding.Source).ToArray();
            foreach (var index in slots)
                foreach (var (origin, type) in ReferenceBoundsSource(index, formals, slots, supertypes, references))
                    if (type is TypeNode.Fqn bound)
                    {
                        if (!rows.TryGetValue(binding, out var required)) rows.Add(binding, required = new());
                        required.Add((origin, bound));
                    }
        }
    }

    static BirFunctionDeclaration ReferenceInvokerSource(string name, int arity, BirFunctionDeclaration slot)
    {
        var owner = new TypeNode.Fqn(name, Enumerable.Range(0, arity).Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray());
        var parameters = new List<BirParameter> { new() { Name = "$receiver", Type = new TypeNode.Fqn("System.Object") } };
        var arguments = new List<IBirExpression>();
        foreach (var parameter in slot.Params.Value)
        {
            var supplied = new BirParameter { Name = "p" + arguments.Count, Type = BirGraphValue.CopyType(parameter.Type.Value) };
            parameters.Add(supplied);
            arguments.Add(new BirLocal { Binding = supplied.Binding });
        }
        var receiver = new BirCast {
            Type = BirGraphValue.CopyType(owner), _exactBridgeCast = true,
            E = OptionalField<IBirExpression>.Of(new BirLocal { Binding = parameters[0].Binding }),
        };
        var call = ClrMemberResolution.SelectedPhysicalInstanceCall(owner, slot, receiver, arguments.ToArray(),
            slot.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(), BirGraphValue.CopyType(slot.Ret.Value)) with {
            _exactExistentialBridgeOwnerCall = true, ClrOwnerResolved = true,
        };
        if (slot.TypeParams.OrEmpty().Length > 0)
            call.TypeArgs = Enumerable.Range(0, slot.TypeParams.Value.Length).Select(index => (TypeNode)new TypeNode.Tv("method", index)).ToArray();
        return new BirFunctionDeclaration {
            Name = "$ref$invoke", Static = true, Vis = "public", Generated = true,
            Override = false, Virtual = false, Abstract = false,
            Params = parameters.ToArray(), Ret = BirGraphValue.CopyType(slot.Ret.Value),
            TypeParams = slot.TypeParams.OrEmpty().Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray(),
            Body = new IBirStatement[] { IsVoidResult(slot.Ret.Value)
                ? new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(call) }
                : new BirReturn { Value = OptionalField<IBirExpression>.Of(call) } },
        };
    }

    static void RestoreReferenceParametersSource(BirParameter[] original, BirParameter[] projected)
    {
        for (var index = 0; index < original.Length; index++)
            if (SignatureValueTypes.Of(original[index].Type.OrDefault()) is TypeNode.ByRef)
            {
                projected[index].Type = BirGraphValue.CopyType(original[index].Type.Value);
                if (original[index].FunctionSignatureType.HasValue)
                    projected[index].FunctionSignatureType = BirGraphValue.CopyType(original[index].FunctionSignatureType.Value);
            }
    }

    static HashSet<int> SourceReferenceOwnerSlots(IEnumerable<BirParameter> parameters)
    {
        var result = new HashSet<int>();
        foreach (var parameter in parameters)
            if (SignatureValueTypes.Of(parameter.Type.OrDefault()) is TypeNode.ByRef reference)
                VisitSourceReferenceVariables(reference.Of, result);
        return result;
    }

    static void VisitSourceReferenceVariables(TypeNode type, HashSet<int> result) =>
        TypedExecutableFrames.RewriteType(type, variable => { if (variable.Scope == "type") result.Add(variable.I); return null; });

    static TypeNode ReindexSourceReferenceVariables(TypeNode type, IReadOnlyDictionary<int, int> mapping) =>
        TypedExecutableFrames.RewriteType(type, variable => variable.Scope != "type" ? null
            : new TypeNode.Tv("type", mapping.TryGetValue(variable.I, out var index) ? index
                : throw new InvalidOperationException("Managed-reference contract dropped a required owner parameter")));
}
