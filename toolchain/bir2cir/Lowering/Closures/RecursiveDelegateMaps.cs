using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A recursive Invoke can change D<T> into D<Func<T>>. Specializing its
// invocation body at each closed construction would enumerate infinitely many
// signatures. Name the adapter by its open declaration instead; pass conversions
// of its varying arguments as ordinary typed functions.
sealed class RecursiveDelegateMaps(IReadOnlySet<string> localTypes, ReferenceMetadataIndex refs, Func<string, string> fresh)
{
    readonly Dictionary<Type, bool> recursion = new();
    sealed record AdapterTarget(string Name, MethodDefinitionIdentity Invoke);
    readonly Dictionary<(Type, string), AdapterTarget> templates = new();
    BirFileDeclaration file;
    AdapterTarget scalar;
    AdapterTarget Fresh() => new(fresh(string.Concat((file.FileClass.OrDefault() ?? "File")
        .Select(c => char.IsLetterOrDigit(c) ? c : '_'))), new MethodDefinitionIdentity());

    bool Recursive(Type root)
    {
        if (recursion.TryGetValue(root, out var known)) return known;
        var active = new HashSet<Type>(); var done = new HashSet<Type>();
        bool Visit(Type definition)
        {
            if (active.Contains(definition)) return true;
            if (!done.Add(definition)) return false;
            active.Add(definition);
            var invoke = definition.GetMethod("Invoke");
            bool Child(Type type) => type.IsConstructedGenericType && type.ContainsGenericParameters
                && refs.IsDelegateType(type) &&
                (Visit(type.GetGenericTypeDefinition()) || type.GetGenericArguments().Any(Child));
            var cycle = Child(invoke.ReturnType) || invoke.GetParameters().Any(p => Child(p.ParameterType));
            active.Remove(definition);
            return cycle;
        }
        return recursion[root] = Visit(root);
    }

    internal IBirExpression TryMap(BirFileDeclaration document, TypeNode.Fqn from, TypeNode.Fqn to, IBirExpression original)
    {
        var definition = ClrMemberResolution.ResolveOwnerType(from, refs);
        if (!Recursive(definition)) return null;
        if (file != document) { file = document; templates.Clear(); scalar = null; }
        return Apply(Mapper(from, to, new()), from, to, original);
    }

    static TypeNode.Tv Tv(int i) => new("type", i);
    TypeNode.Fqn FuncOf(TypeNode a, TypeNode b) => BirTypeLowering.SelectedDelegateCarrier(b, [a], refs);
    static BirLocal Local(BirParameter parameter) => new() { Binding = parameter.Binding };
    static IBirExpression Cast(TypeNode t, IBirExpression e) => new BirCast { Type = t, E = OptionalField<IBirExpression>.Of(e) };
    static BirReturn Return(IBirExpression e) => new() { Value = OptionalField<IBirExpression>.Of(e) };
    static BirConstant Null() => new() { Type = new TypeNode.Fqn("System.Object"), Value = new BirLiteral.NullLiteral() };
    static BirParameter Parameter(TypeNode type, int index) => new() { Name = "p" + index, Type = type };
    static BirFieldGet Field(TypeNode.Fqn owner, BirFieldDeclaration field) => LocalFieldDefinitions.Select(
        new BirFieldGet { OwnerType = owner, Recv = new BirThis(), Name = field.Name }, field);

    IBirExpression Close(AdapterTarget target, TypeNode[] args, TypeNode.Fqn slot, params IBirExpression[] captures) => new BirNewClosure
    {
        ClosureType = new TypeNode.Fqn(target.Name),
        Method = "invoke", LocalMethodDefinition = target.Invoke,
        TypeArgs = args,
        FuncType = slot,
        Captures = captures,
        DelegateCtorRef = ClrMemberResolution.PhysicalDelegateMember(localTypes, refs, slot, true),
    };
    (TypeNode ret, TypeNode[] ps, BirMemberReference member) Signature(TypeNode.Fqn owner)
    {
        var member = ClrMemberResolution.PhysicalDelegateMember(localTypes, refs, owner, false);
        TypeNode Sub(TypeNode type) => SupertypeGraph.SubstOwnerTvs(type, owner.Args ?? []);
        return (Sub(member.ReturnType.Value), member.ParameterTypes.Value.Select(Sub).ToArray(), member);
    }
    IBirExpression Call(TypeNode.Fqn owner, IBirExpression recv, params IBirExpression[] args)
    {
        var (ret, ps, member) = Signature(owner);
        return new BirNativeInstance
        {
            Type = owner,
            Method = "Invoke",
            Dispatch = "callvirt",
            Recv = OptionalField<IBirExpression>.Of(recv),
            Ret = ret,
            ArgTypes = ps,
            MemberRef = member,
            Args = args
        };
    }
    IBirExpression Apply(IBirExpression mapper, TypeNode from, TypeNode to, IBirExpression value) =>
        Call(FuncOf(from, to), mapper, value);

    void Class(AdapterTarget target, BirTypeParameter[] frame, BirFieldDeclaration[] fields,
        BirParameter[] parameters, TypeNode result, IBirStatement[] body, bool native = false)
    {
        var self = new TypeNode.Fqn(target.Name, frame.Length == 0 ? null
            : Enumerable.Range(0, frame.Length).Select(i => (TypeNode)Tv(i)).ToArray());
        var captures = fields.Select(f => new BirParameter { Name = f.Name, Type = f.Type }).ToArray();
        var type = new BirClassDefinition
        {
            Name = target.Name, ClosureInvokeDefinition = target.Invoke,
            Kind = "class",
            Generated = true,
            TypeParams = frame.Select(p => (BirTypeParameter)p.DeepClone()).ToArray(),
            Base = OptionalField<TypeNode>.Null,
            Interfaces = Array.Empty<TypeNode>(),
            Fields = fields,
            Ctors = new[] { new BirConstructor {
                Params = captures,
                BaseArgs = OptionalField<IBirExpression[]>.Null, Body = fields.Zip(captures).Select(pair => (IBirStatement)LocalFieldDefinitions.Select(
                    new BirSetField { OwnerType = self, Recv = new BirThis(), Name = pair.First.Name, Value = Local(pair.Second) },
                    pair.First)).ToArray() } },
            Methods = new[] { new BirFunctionDeclaration { Name = "invoke", Static = false, Virtual = false, Override = false,
                Params = parameters,
                Ret = result, Body = body, BodyTerminates = true, SourceClrBoundary = native, LocalMethodDefinition = target.Invoke } },
        };
        file.Types = file.Types.OrEmpty().Append(type).ToArray();
    }

    // The environment contains the caller's conversions, oriented according to
    // the native variance. Building captures descends only through the argument
    // expression. A reference to a cached template never unfolds Invoke again.
    IBirExpression Mapper(TypeNode from, TypeNode to, Dictionary<(TypeNode, TypeNode), Func<IBirExpression>> maps)
    {
        if (maps.TryGetValue((from, to), out var mapped)) return mapped();
        var slot = FuncOf(from, to);
        if (from is TypeNode.Fqn { Args: { } aa } a && to is TypeNode.Fqn { Args: { } bb } b
            && aa.Length == bb.Length && refs.IsClrDelegate(a) && ClrMemberResolution.ResolveOwnerType(a, refs) is { } def
            && def == ClrMemberResolution.ResolveOwnerType(b, refs))
        {
            var formals = def.GetGenericArguments();
            var different = aa.Select((t, i) => t != bb[i]).ToArray();
            var key = (def, string.Concat(different.Select(v => v ? '1' : '0')));
            if (!templates.TryGetValue(key, out var adapter))
            {
                // Reserve the real invoke definition before traversing its recursive shape.
                templates[key] = adapter = Fresh();
                Define(adapter, def, different);
            }
            var actual = new List<TypeNode>(aa);
            var captures = new List<IBirExpression>();
            for (int i = 0; i < aa.Length; i++) if (different[i])
            {
                actual.Add(bb[i]);
                captures.Add(Contra(formals[i]) ? Mapper(bb[i], aa[i], maps) : Mapper(aa[i], bb[i], maps));
            }
            return Close(adapter, actual.ToArray(), slot, captures.ToArray());
        }
        if (scalar == null)
        {
            scalar = Fresh();
            var input = Parameter(Tv(0), 0);
            Class(scalar, [new() { Name = "From" }, new() { Name = "To" }], [], [input], Tv(1),
                [Return(Cast(Tv(1), Cast(new TypeNode.Fqn("System.Object"), Local(input))))]);
        }
        return Close(scalar, [from, to], slot);
    }
    static bool Contra(Type parameter) => (parameter.GenericParameterAttributes & GenericParameterAttributes.VarianceMask)
        == GenericParameterAttributes.Contravariant;

    void Define(AdapterTarget adapter, Type def, bool[] different)
    {
        var ps = def.GetGenericArguments();
        var source = Enumerable.Range(0, ps.Length).Select(i => (TypeNode)Tv(i)).ToArray();
        var target = source.ToArray();
        var extra = Enumerable.Range(0, ps.Length).Where(i => different[i]).ToArray();
        for (int j = 0; j < extra.Length; j++) target[extra[j]] = Tv(ps.Length + j);
        var frame = ps.Select((p, i) => Parameter(p, source, i)).Concat(extra.Select((i, j) => Parameter(ps[i], target, ps.Length + j))).ToArray();
        // A shared slot can depend on a varying sibling (where Keep : T).
        // It occupies both constructed types, and must satisfy both sets of bounds.
        for (var i = 0; i < ps.Length; i++)
            if (!different[i] && frame[i].Constraints.HasValue)
                frame[i].Constraints = frame[i].Constraints.Value.Concat(
                    Parameter(ps[i], target, i).Constraints.OrEmpty()).Distinct().ToArray();
        BirTypeParameter Parameter(Type p, TypeNode[] arguments, int ordinal)
        {
            var declaration = CapturedGenericInvocation.CloneParameter(refs.SelectedNativeTypeParameter(p),
                t => SupertypeGraph.SubstOwnerTvs(t, arguments));
            declaration.Name = "T" + ordinal; declaration.Variance = default; return declaration;
        }
        var declaration = (TypeNode.Fqn)ClrDeclarationMatching.RefTypeOf(refs, localTypes, def, scoped: true);
        var a = declaration with { Args = source }; var b = declaration with { Args = target };
        var all = Enumerable.Range(0, frame.Length).Select(i => (TypeNode)Tv(i)).ToArray();
        var invoker = Fresh();
        var invokerSelf = new TypeNode.Fqn(invoker.Name, all);
        var mapperSelf = new TypeNode.Fqn(adapter.Name, all);
        var mapperFields = new List<BirFieldDeclaration>();
        var sourceDelegate = new BirFieldDeclaration { Name = "source", Type = a };
        var invocationFields = new List<BirFieldDeclaration> { sourceDelegate };
        var env = new Dictionary<(TypeNode, TypeNode), Func<IBirExpression>>();
        foreach (int i in extra)
        {
            var (left, right) = Contra(ps[i]) ? (target[i], source[i]) : (source[i], target[i]);
            var field = new BirFieldDeclaration { Name = "c" + i, Type = FuncOf(left, right) };
            mapperFields.Add(new BirFieldDeclaration { Name = field.Name, Type = field.Type });
            invocationFields.Add(field);
            env[(left, right)] = () => Field(invokerSelf, field);
        }
        IBirExpression Convert(IBirExpression e, TypeNode left, TypeNode right) =>
            left == right ? e : Apply(Mapper(left, right, env), left, right, e);
        var (ra, pa, _) = Signature(a); var (rb, pb, _) = Signature(b);
        var parameters = pb.Select(RecursiveDelegateMaps.Parameter).ToArray();
        var call = Call(a, Field(invokerSelf, sourceDelegate), pa.Select((t, i) => Convert(Local(parameters[i]), pb[i], t)).ToArray());
        var body = SignatureValueTypes.IsVoid(rb) ? new IBirStatement[] {
            new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(call) }, new BirReturn() } :
            [Return(SignatureValueTypes.Of(rb) is TypeNode.ByRef ? new BirByRefOf { Inner = OptionalField<IBirExpression>.Of(call) }
                : Convert(call,ra,rb))];
        Class(invoker, frame, invocationFields.ToArray(), parameters, rb, body, native: rb is TypeNode.Array);
        var input = RecursiveDelegateMaps.Parameter(a, 0);
        var made = Close(invoker, all, b, [Local(input), .. mapperFields.Select(f => (IBirExpression)Field(mapperSelf, f))]);
        Class(adapter, frame, mapperFields.ToArray(), [input], b, [Return(new BirConditional { Type = b,
            Cond = new BirBinaryOperation { Op = "==", Lhs = Local(input), Rhs = Null() }, Then = Null(),
            Else = new BirConditional { Type = b, Cond = new BirIsInstance { Type = b,E = Local(input) },
                Then = OptionalField<IBirExpression>.Of(Cast(b,Local(input))), Else = OptionalField<IBirExpression>.Of(made) } })]);
    }
}
