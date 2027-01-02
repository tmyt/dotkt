using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class ClrGenericScalarFacades
{
    sealed record OpenVector(TypeNode.Tv Element, int Depth, bool Invariant, bool TypedInput,
        bool NullableElement, TypeNode Annotation)
    {
        // A typed input is the caller's actual vector, not an allocation.
        // A nested Kotlin output can instead contain System.Array slots;
        // an out-projected result can have a different CLR component.
        internal bool CanUseTypedSurface(bool export) =>
            TypedInput && (!export || Depth == 1 && Invariant);

        // Unlike one-way entries, the virtual slot must also accept a
        // Kotlin dispatch. Only an invariant vector with an unqualified
        // method binder can use its ordinary CLR component here.
        internal bool CanUseTypedVirtualInput =>
            Invariant && TypedInput && Element.DefinitelyNotNull != true;

        internal TypeNode Close(TypeNode element)
        {
            for (var i = 0; i < Depth; i++) element = new TypeNode.Array(element);
            return element;
        }
    }

    // Only source SZ-vector links ending in a method binder are open here.
    // Reference annotations on the links do not change their CLI shape;
    // a nullable or oblivious leaf does not establish the ordinary element.
    static OpenVector DeclaredVector(TypeNode slot)
    {
        List<TypeNode> links = null;
        var invariant = true;
        var writable = false;
        var typed = true;
        while (WithoutNominalNullability(slot) is TypeNode.Array { Rank: 1, SzArray: true } link)
        {
            (links ??= []).Add(slot);
            slot = link.Elem;
            if (slot is TypeNode.Projection projection)
            {
                invariant = false;
                // A writable parent may store any vector permitted by this
                // projected component, including a primitive vector into
                // a row of Array<out Any>. T[] cannot represent that row.
                typed &= projection.Variance == "out" && !writable;
                slot = projection.Of;
            }
            else writable = true;
        }
        if (links == null || WithoutNominalNullability(slot) is not TypeNode.Tv { Scope: "method" } parameter)
            return null;
        var annotation = slot;
        // Variance doesn't occupy a CLR annotation position. Retain each
        // vector reference's annotation, including below an out projection.
        for (var i = links.Count - 1; i >= 0; i--)
            annotation = AnnotateVectorCarrier(links[i], new TypeNode.Array(annotation));
        static bool Nullable(TypeNode type) => type switch {
            TypeNode.Nullable => true,
            TypeNode.Oblivious oblivious => Nullable(oblivious.Of),
            _ => false,
        };
        return new(parameter, links.Count, invariant, typed && slot is TypeNode.Tv, Nullable(slot), annotation);
    }

    static bool AdmitsOpenVectorFamily(TypeNode[] slots, OpenVector[] vectors) =>
        vectors.Any(vector => vector != null)
        && !slots.Any(slot => ClrMemberResolution.FunctionTypeOf(slot) != null);

    // Preserve the annotation at this link while replacing its head. For a
    // System.Array surface only the outer link survives in the public walk.
    static TypeNode AnnotateVectorCarrier(TypeNode slot, TypeNode carrier) => slot switch {
        TypeNode.Nullable nullable => new TypeNode.Nullable(AnnotateVectorCarrier(nullable.Of, carrier)),
        TypeNode.Oblivious oblivious => new TypeNode.Oblivious(AnnotateVectorCarrier(oblivious.Of, carrier)),
        _ => carrier,
    };

    static bool ClosedArraySlot(TypeNode physical)
    {
        if (WithoutNominalNullability(SignatureValueTypes.Of(physical)) is not TypeNode.Array array) return false;
        // No representation argument can change this selected CLR slot
        // when the forwarding call instantiates the Kotlin frame.
        var closed = true;
        TypedExecutableFrames.RewriteType(array, _ => { closed = false; return null; });
        return closed;
    }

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
