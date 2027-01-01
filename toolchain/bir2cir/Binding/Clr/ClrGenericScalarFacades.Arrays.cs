using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class ClrGenericScalarFacades
{
    // A CLR caller supplies the exact CLR component, not Kotlin's projected
    // storage arguments. A nullable component must still admit null when T
    // is a value type. Share the choice between all uses of that binder and
    // stage one helper per binder, rather than cloning a tree of calls.
    void BindArrayArguments(SelectedMethod selected, string name, FacadeDraft draft,
        NullableRepresentationFrame frame, ReferenceMetadataIndex refs, Func<BirFunctionDeclaration, string> allocate)
    {
        if (draft.Forwarder is not BirGraphValue call || draft.Method.Abstract.OrDefault()) return;
        var nullable = frame.NullableIndices.Union(frame.NullableElementIndices).ToArray();
        if (nullable.Length == 0) return;
        var surface = draft.Method;
        var arguments = call.ApplicationTypeArguments.Value;
        var current = surface;
        foreach (var index in nullable)
        {
            var rows = current.TypeParams.Value.Select(row => (BirTypeParameter)row.DeepClone()).ToList();
            var chosen = new TypeNode.Tv("method", rows.Count);
            foreach (var position in Enumerable.Range(0, frame.PhysicalArity))
                if (frame.PhysicalSlot(position) is { Representation: NullableRepresentationFrame.Role.Nullable
                    or NullableRepresentationFrame.Role.NullableElement } slot && slot.SourceIndex == index)
                    arguments[position] = chosen;
            if (frame.NullableIndices.Contains(index))
                rows[index].Constraints = rows[index].Constraints.OrEmpty().Append(chosen).ToArray();
            rows.Add(new BirTypeParameter { Name = "$arg" + index });
            var helper = new BirFunctionDeclaration {
                Vis = "private", Generated = true, Static = current.Static, Virtual = false, Override = false, Abstract = false,
                Ret = current.Ret, Params = current.Params.Value.Select(p => new BirParameter {
                    Name = p.Name, Type = p.Type, Binding = p.Binding,
                }).ToArray(), TypeParams = rows.ToArray(), Body = current.Body,
            };
            helper.Name = allocate(helper);
            publications.Add(new(selected, name, helper));
            foreach (var parameter in current.Params.Value) parameter.Binding = new BirLocalBinding();
            var owner = selected.Owner.Self();
            var target = RuntimeMethodDefinitions.IdentityOf(helper);
            var signature = helper.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray();
            IBirExpression Invoke(TypeNode argument)
            {
                var args = current.Params.Value.Select(p => (IBirExpression)new BirLocal { Binding = p.Binding }).ToArray();
                var types = current.TypeParams.Value.Select((_, i) => (TypeNode)new TypeNode.Tv("method", i)).Append(argument).ToArray();
                return current.Static.OrDefault()
                    ? new BirCallStatic { Target = BirStaticTarget.Lowered(owner), LocalMethodDefinition = target,
                        Method = helper.Name, Sig = signature, Args = args, TypeArgs = types, Ret = helper.Ret }
                    : new BirCallInstance { Target = BirInstanceTarget.Lowered(owner), LocalMethodDefinition = target,
                        Method = helper.Name, Sig = signature, Args = args, TypeArgs = types, Ret = helper.Ret,
                        Recv = new BirThis(), Virtual = false };
            }
            var dispatch = NullableBodyDispatch.SelectRepresentation(refs, NullableRepresentationFrame.Role.Nullable,
                new TypeNode.Tv("method", index), current.Ret.Value, Invoke);
            IBirStatement[] body = SignatureValueTypes.IsVoid(current.Ret.Value)
                ? [new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(dispatch) }]
                : [new BirReturn { Value = OptionalField<IBirExpression>.Of(dispatch) }];
            current.Body = body;
            current = helper;
        }
    }
}
