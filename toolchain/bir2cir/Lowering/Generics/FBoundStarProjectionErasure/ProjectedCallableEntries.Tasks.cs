using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class ProjectedCallableEntries
{
    // The CLR caller supplies one type for each source variable. In particular,
    // this entry can require U : T even if a projected Kotlin call cannot.
    BirFunctionDeclaration TaskCaller(IBirTypeDeclaration owner, BirFunctionDeclaration exact,
        BirFunctionDeclaration projected, string id, Entry entry)
    {
        if (taskInputs == null || !exact.SuspendBridge.OrDefault() || !taskInputs.CallerBounds.TryGetValue(id, out var bounds)
            || exact.RoundtripDeclarationIdentity.OrDefault()?.DeclarationSemanticSignature.OrDefault() is not { } signature
            || entry.Representations is not { } frame || frame.SourceArity == entry.Original.Length
            || signature.Parameters.Count != exact.Params.OrEmpty().Length
            || signature.Parameters.Count > BirTypeLowering.CanonicalDelegateMaxArity
            || !ClrGenericScalarFacades.ConcreteScalar(signature.Return)
            || exact.Vis.OrDefault() is not (null or "public" or "protected")) return null;

        if (bounds.Length != frame.SourceArity) return null;
        var ownerRows = TypeParameterFrame.Declarations(owner).ToArray();
        var rows = new BirTypeParameter[frame.SourceArity];
        for (int i = 0; i < rows.Length; i++)
        {
            var row = entry.Original[frame.SourcePosition(i)];
            var bound = bounds[i];
            if (bound is TypeNode.Tv { Scope: "type" })
            {
                // The source row proved this is a direct bound. Its owner
                // position, unlike the method index, has since been expanded.
                if (exact.OwnerDependentSourceSlots?.GetValueOrDefault(i) is not [var upper]) return null;
                bound = new TypeNode.Tv("type", upper);
            }
            var implied = OwnerConstrainedMethodLowering.IndependentBounds(bound, ownerRows, null)
                .Select(references.WitnessConstraintKey).ToHashSet();
            if (row.SpecialConstraints.OrEmpty().Length != 0 || row.Constraints.OrEmpty()
                .Any(c => !IsRootConstraint(c) && !implied.Contains(references.WitnessConstraintKey(c)))) return null;
            rows[i] = new BirTypeParameter { Name = row.Name, Constraints = new TypeNode[] { bound } };
        }
        var parameters = new BirParameter[signature.Parameters.Count];
        var operands = new IBirExpression[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            var target = exact.Params.Value[i];
            var slot = SignatureValueTypes.Of(target.Type.Value);
            var parameter = new BirParameter { Name = target.Name, Binding = new BirLocalBinding(),
                RoundtripMetadataPending = true, NullableFlags = target.NullableFlags };
            var value = new BirLocal { Binding = parameter.Binding };
            parameters[i] = parameter;
            if (taskInputs.TryTaskInput(id, i, out var typed, out var import, out _))
            {
                parameter.Type = typed;
                if (!referenceBuild) operands[i] = import(value);
            }
            else if (signature.Parameters[i] is TypeNode.Tv { Scope: "method", DefinitelyNotNull: not true } variable)
            {
                if (slot is not TypeNode.Fqn { Name: "object" or "System.Object" }) return null;
                parameter.Type = variable;
                operands[i] = new BirCast { Type = slot, E = value, BoxPhysical = true };
            }
            else if (ClrGenericScalarFacades.ConcreteScalar(signature.Parameters[i]) && ClrGenericScalarFacades.ConcreteScalar(slot))
            {
                parameter.Type = slot;
                operands[i] = value;
            }
            else return null;
        }

        var caller = new BirFunctionDeclaration {
            Name = exact.Name, Vis = exact.Vis, Virtual = false, Abstract = false, Static = false,
            Generated = true, SourceClrBoundary = true, RoundtripMetadataPending = true, TypeParams = rows, Ret = exact.Ret,
            Attrs = ClrGenericScalarFacades.SurfaceAttributes(exact.Attrs),
            RetAttrs = ClrGenericScalarFacades.SurfaceAttributes(exact.RetAttrs),
            RetNullableFlags = exact.RetNullableFlags, Params = parameters,
        };
        RuntimeMethodDefinitions.IdentityOf(caller);
        if (referenceBuild) caller.Body = RefBodySquash.LinkedThrowStubBody(references);
        else
        {
            var call = ClrMemberResolution.SelectedPhysicalInstanceCall(OpenOwner(owner), exact, new BirThis(),
                operands, exact.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(), exact.Ret);
            caller.Body = ForwardBody(call, caller, exact.Ret.Value, Enumerable.Range(0, entry.Original.Length)
                .Select(i => (TypeNode)new TypeNode.Tv("method", frame.PhysicalSlot(i).SourceIndex)).ToArray());
        }
        // U : T is an exact-caller requirement. A projected material U
        // need not itself implement T, even though its nominal proof does.
        var materialRows = rows.Select(row => new BirTypeParameter { Name = row.Name }).ToArray();
        customizations.Add(RuntimeMethodDefinitions.IdentityOf(projected), new(owner, projected, EntryId(id),
            exact.Name.Value, MaterialArguments(entry), materialRows, parameters.Select(p => p.Type.Value).ToArray(),
            caller.Ret.Value, TaskSource: id));
        return caller;
    }

    IBirStatement AwaitCompletion(string source, BirCallInstance operation, IBirExpression completion)
    {
        var (owner, selected) = taskInputs.AwaitMethod(source);
        var host = classes[owner];
        var wait = host.Methods.Value.Single(method => method.LocalMethodDefinition == selected);
        var awaitCall = new BirCallStatic {
            Target = BirStaticTarget.Lowered(OpenOwner(host)), LocalMethodDefinition = selected,
            Method = wait.Name, Sig = wait.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(),
            Ret = wait.Ret, Args = new IBirExpression[] { operation, completion }, TypeArgs = Array.Empty<TypeNode>(),
        };
        return new BirReturn { Value = OptionalField<IBirExpression>.Of(awaitCall) };
    }

    // Pair the Task and cold MethodDefs by their selected source, not by the
    // suspend suffix or by matching the lowered parameter list.
    void PublishColdCustomization(BirFileDeclaration file, Customization task, BirFunctionDeclaration core,
        BirFunctionDeclaration taskBody, HashSet<string> localTypes,
        Dictionary<MethodDefinitionIdentity, BirFunctionDeclaration> superBodies)
    {
        var cold = localSlots[task.TaskSource + "|cold"].Projected.Method;
        var owner = task.Owner;
        var self = OpenOwner(owner);
        var variables = cold.TypeParams.Value.Select((_, i) => (TypeNode)new TypeNode.Tv("method", i)).ToArray();

        var original = cold.Body.OrEmpty();
        var hasBody = !cold.Abstract.OrDefault();
        cold.Abstract = false;
        BirFunctionDeclaration baseMethod = null;
        if (hasBody)
        {
            baseMethod = new BirFunctionDeclaration {
                Name = cold.Name.Value + "$base", Static = false, Virtual = false, Generated = true,
                Abstract = false, Override = false, Vis = owner is BirInterfaceDefinition ? "public" : "protected",
                TypeParams = ReferenceMetadataIndex.CloneReferencedTypeParameters(cold.TypeParams.Value),
                Params = cold.Params.Value.Select(p => new BirParameter { Name = p.Name, Binding = p.Binding, Type = p.Type }).ToArray(),
                Ret = cold.Ret, Body = original, HostedSourceOrigin = cold.HostedSourceOrigin,
                ColdEntryMachine = cold.ColdEntryMachine,
            };
            var baseIdentity = RuntimeMethodDefinitions.IdentityOf(baseMethod);
            baseIdentity.GeneratedFrom = (MethodRole.KotlinBase, EntryId(task.TaskSource + "|cold"));
            var coldIdentity = RuntimeMethodDefinitions.IdentityOf(cold);
            superBodies.Add(coldIdentity, baseMethod);
            HostedDefinitionOrigins.Forward(cold);
            cold.ColdEntryMachine = null;
            owner.Methods = owner.Methods.Value.Append(baseMethod).ToArray();
            taskBody.Visit(node => {
                if (node is BirCallInstance call && call.LocalMethodDefinition == coldIdentity && !call.Virtual.OrDefault())
                {
                    call.LocalMethodDefinition = baseIdentity;
                    call.Method = baseMethod.Name;
                }
            });
            foreach (var parameter in cold.Params.Value) parameter.Binding = new BirLocalBinding();
        }
        var operands = ForwardArguments(cold);
        if (referenceBuild)
        {
            cold.Body = RefBodySquash.LinkedThrowStubBody(references);
            return;
        }

        var taskMethod = task.Projected;
        var operation = ClrMemberResolution.SelectedPhysicalInstanceCall(self, taskMethod, new BirThis(), operands[..^1],
            taskMethod.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(), taskMethod.Ret)
            with { TypeArgs = variables, CalleeRet = taskMethod.Ret, ClrOwnerResolved = true, Virtual = false };
        var dispatch = AwaitCompletion(task.TaskSource, operation, operands[^1]);
        if (!hasBody) { cold.Body = new IBirStatement[] { dispatch }; return; }

        var direct = ForwardBody(owner, cold, baseMethod, variables);
        var coreCall = ClrMemberResolution.SelectedPhysicalInstanceCall(self, core, new BirThis(), [],
            core.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(), core.Ret) with {
                TypeArgs = task.Material, CalleeRet = core.Ret, Virtual = true, ClrOwnerResolved = true,
            };
        var same = ClrGenericScalarFacades.SameImplementation(file, owner, coreCall, core, localTypes, references, delegates);
        cold.Body = new IBirStatement[] {
            new BirIf { Branches = new[] { new BirBranch { Cond = OptionalField<IBirExpression>.Of(same), Body = direct } } },
            dispatch,
        };
    }
}
