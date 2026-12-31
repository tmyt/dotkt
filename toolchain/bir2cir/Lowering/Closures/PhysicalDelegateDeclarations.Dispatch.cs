using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class PhysicalDelegateDeclarations
{
    readonly Dictionary<BirFileDeclaration, Dictionary<TypeNode.Fn, CirTypeDeclaration>> dispatchDelegates =
        new(ReferenceEqualityComparer.Instance);

    internal (TypeNode.Fqn Slot, BirMemberReference Constructor) DispatchBinding(
        BirFileDeclaration file, TypeNode[] parameters, TypeNode result, ReferenceMetadataIndex refs)
    {
        if (parameters.Length > 16 || parameters.Append(result).Any(t => t is TypeNode.ByRef or TypeNode.FnPtr or TypeNode.Ptr or TypeNode.Mod))
        {
            var constructor = DispatchDelegateConstructor(file, parameters, result);
            return ((TypeNode.Fqn)constructor.DeclaringType.Value, constructor);
        }
        var slot = BirTypeLowering.SelectedDelegateCarrier(result, parameters, refs);
        return (slot, ClrMemberResolution.DelegateConstructorReference(null, refs, slot));
    }

    // A managed reference or native pointer cannot be a generic argument to
    // Func/Action. Keep its signature shape on Invoke; instantiate only the
    // ordinary leaf types. No delegate is invoked to identify the target.
    internal BirMemberReference DispatchDelegateConstructor(BirFileDeclaration file, TypeNode[] parameters, TypeNode result)
    {
        var actuals = new List<TypeNode>();
        TypeNode Leaf(TypeNode value)
        {
            var variable = new TypeNode.Tv("type", actuals.Count);
            actuals.Add(value);
            return variable;
        }
        TypeNode Shape(TypeNode value) => value switch {
            TypeNode.ByRef b => new TypeNode.ByRef(Shape(b.Of)),
            TypeNode.Ptr p => new TypeNode.Ptr(Shape(p.Of)),
            TypeNode.Mod m => m with { M = TypedExecutableFrames.RewriteType(m.M, Leaf), Of = Shape(m.Of) },
            TypeNode.FnPtr f => f with { Ret = Shape(f.Ret), Params = f.Params.Select(Shape).ToArray() },
            TypeNode.Fqn primitive when SignatureValueTypes.IsVoid(primitive) => new TypeNode.Fqn("System.Void"),
            _ => Leaf(value),
        };
        var inputs = parameters.Select(Shape).ToArray();
        var signature = new TypeNode.Fn(false, Shape(result), inputs);
        if (!dispatchDelegates.TryGetValue(file, out var declarations)) dispatchDelegates[file] = declarations = new();
        if (!declarations.TryGetValue(signature, out var definition))
        {
            var name = FreshAdapterName(file.FileClass.OrDefault(), "VirtualTarget")
                + (actuals.Count == 0 ? "" : "`" + actuals.Count);
            declarations[signature] = definition = Define(name, "internal",
                actuals.Select((_, i) => new CirTypeParameter { Name = "T" + i, SpecialConstraints = new[] { "allowsRefStruct" } }).ToArray(),
                inputs.Select((p, i) => new CirParameter { Name = "p" + i, Type = p }).ToArray(), signature.Ret);
        }
        return SelectLocalMember(definition, new TypeNode.Fqn(definition.Name,
            actuals.Count != 0 ? actuals.ToArray() : null), constructor: true);
    }

    internal CirFileDeclaration IncludeDispatchDelegates(BirFileDeclaration source, CirFileDeclaration output,
        Func<TypeNode, TypeNode> projectPhysicalType)
    {
        dispatchDelegates.TryGetValue(source, out var dispatch);
        publishedWideDelegates.TryGetValue(source, out var wide);
        if (dispatch == null && wide == null) return output;
        var added = (dispatch?.Values.AsEnumerable() ?? []).Concat(wide ?? []);
        return output with { Types = output.Types.Concat(added.Select(
            definition => ProjectDispatchDeclaration(definition, projectPhysicalType))).ToArray() };
    }

    static CirTypeDeclaration ProjectDispatchDeclaration(CirTypeDeclaration definition, Func<TypeNode, TypeNode> project) =>
        definition with { Methods = definition.Methods.Value.Select(method => method with {
            Ret = project(method.Ret),
            Params = method.Params.Select(parameter => parameter with { Type = project(parameter.Type) }).ToArray(),
        }).ToArray() };
}
