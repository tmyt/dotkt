using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class MapVarianceRealign
{
    internal static BirFileDeclaration Apply(BirFileDeclaration root,
        IReadOnlyDictionary<string, TypeNode[]> calleeTypeParams, ReferenceMetadataIndex refs)
    {
        var typeFrames = CollectTypeFrames(root, refs?.Vocabulary.NullableFrames);
        ProcessMethods(root.Methods.OrEmpty(), calleeTypeParams, typeFrames, refs);
        foreach (var owner in root.Types.OrEmpty())
            ProcessMethods(owner.Methods.OrEmpty(), calleeTypeParams, typeFrames, refs);
        return root;
    }

    static SpellingOverlay<NullableRepresentationFrame> CollectTypeFrames(BirFileDeclaration root,
        IReadOnlyDictionary<string, NullableRepresentationFrame> referenced)
    {
        var typeFrames = new SpellingOverlay<NullableRepresentationFrame>(referenced);
        // The old owner overlaid only this file, not every local declaration in
        // the module. An explicit local declaration without a frame shadows one
        // from a reference just as completely as a declaration with a frame.
        foreach (var owner in root.Types.OrEmpty())
            if (owner.Name.HasValue)
            {
                var frame = NullableRepresentationViews.TypeFacts((BirGraphValue)owner)?.NullableFrame;
                if (frame == null) typeFrames.Remove(owner.Name.Value);
                else typeFrames[owner.Name.Value] = frame;
            }
        return typeFrames;
    }

    static void ProcessMethods(IEnumerable<BirFunctionDeclaration> methods,
        IReadOnlyDictionary<string, TypeNode[]> declarations,
        IReadOnlyDictionary<string, NullableRepresentationFrame> typeFrames, ReferenceMetadataIndex refs = null)
    {
        foreach (var method in methods)
        {
            var env = new Dictionary<BirLocalBinding, TypeNode>();
            foreach (var parameter in method.Params.OrEmpty())
                if (parameter.Binding.HasValue && parameter.Type.HasValue) env[parameter.Binding.Value] = parameter.Type.Value;
            // A receiver's method type-variable index selects its precise
            // invariant-collection bound, undoing use-site variance approximation.
            var constraints = new Dictionary<int, TypeNode>();
            var parameters = method.TypeParams.OrEmpty();
            for (var index = 0; index < parameters.Length; index++)
                foreach (var constraint in parameters[index].Constraints.OrEmpty())
                    if (InvariantGenericArgs(constraint, refs) != null) { constraints[index] = constraint; break; }
            var aliases = new Dictionary<BirLocalBinding, BirLocalBinding>();
            // Whole-body precollection is intentional. This pass does not use
            // sequential lexical inference, including in nested body regions.
            foreach (var statement in method.Body.OrEmpty()) Walk((BirGraphValue)statement, node => {
                if (node is not BirVariable { Binding.HasValue: true } variable) return;
                if (variable.Type.HasValue) env.TryAdd(variable.Binding.Value, variable.Type.Value);
                if (variable.Init.OrDefault() is BirLocal { Binding.HasValue: true } local)
                    aliases.TryAdd(variable.Binding.Value, local.Binding.Value);
            });
            foreach (var statement in method.Body.OrEmpty()) Walk((BirGraphValue)statement, node => {
                if (node is BirVariable { Binding.HasValue: true, Type.HasValue: true } variable
                    && aliases.ContainsKey(variable.Binding.Value))
                {
                    var root = ResolveAliasRoot(variable.Binding.Value, aliases);
                    if (env.TryGetValue(root, out var source)
                        && RealignedType(variable.Type.Value, source, constraints, refs) is { } aligned && aligned != variable.Type.Value)
                    { variable.Type = aligned; env[variable.Binding.Value] = aligned; }
                }
            });
            foreach (var statement in method.Body.OrEmpty()) Walk((BirGraphValue)statement, node => {
                switch (node)
                {
                    case BirCallStatic call:
                        Realign(call.TypeArgs.OrDefault(), call.DeclarationId.OrDefault(), call.Args.OrDefault(), env, declarations, typeFrames, refs);
                        break;
                    case BirCallInstance call:
                        Realign(call.TypeArgs.OrDefault(), call.DeclarationId.OrDefault(), call.Args.OrDefault(), env, declarations, typeFrames, refs);
                        // Inlined member calls can still name the approximated
                        // owner. Restore its arguments from the alias-root bound.
                        if (call.OwnerType.OrDefault() is { } owner && InvariantGenericArgs(owner, refs) is { } arguments
                            && arguments.Any(IsObjectish) && call.Recv.OrDefault() is BirLocal { Binding.HasValue: true } local
                            && env.TryGetValue(ResolveAliasRoot(local.Binding.Value, aliases), out var source)
                            && source is TypeNode.Tv variable && constraints.TryGetValue(variable.I, out var bound)
                            && InvariantGenericArgs(bound, refs) is { } boundArguments && boundArguments.Length == arguments.Length)
                        {
                            var aligned = RealignArgs((TypeNode.Fqn)owner, arguments, boundArguments);
                            if (aligned != owner) call.Target = call.Target.WithOwnerType(aligned);
                        }
                        break;
                }
            });
        }
    }

    // All writes target the existing owning records/vectors. Executable carriers
    // were opaque string/byte leaves to the former walker and stay opaque here.
    static void Walk(BirGraphValue node, Action<BirGraphValue> action)
    {
        if (node == null || node is IBirExecutablePayload) return;
        action(node);
        node.VisitChildren(child => Walk(child, action));
    }

    static void Realign(TypeNode[] arguments, string identity, IBirExpression[] values,
        Dictionary<BirLocalBinding, TypeNode> env, IReadOnlyDictionary<string, TypeNode[]> declarations,
        IReadOnlyDictionary<string, NullableRepresentationFrame> typeFrames, ReferenceMetadataIndex refs = null)
    {
        if (arguments == null || arguments.Length == 0 || identity == null || values == null
            || !declarations.TryGetValue(identity, out var parameters)) return;
        Dictionary<int, TypeNode> substitution = null;
        for (var index = 0; index < Math.Min(parameters.Length, values.Length); index++)
        {
            if (parameters[index] is not { } parameter || InvariantGenericArgs(parameter, refs) is not { } parameterArguments
                || ActualArgType(values[index], env) is not { } actual || InvariantGenericArgs(actual, refs) is not { } actualArguments) continue;
            var formal = ArgumentRoles((TypeNode.Fqn)parameter, parameterArguments, typeFrames, refs);
            var concrete = ArgumentRoles((TypeNode.Fqn)actual, actualArguments, typeFrames, refs);
            foreach (var (role, type) in formal)
                if (type is TypeNode.Tv { Scope: "method" } variable && concrete.TryGetValue(role, out var argument)
                    && argument is not TypeNode.Tv && variable.I >= 0 && variable.I < arguments.Length)
                    (substitution ??= new Dictionary<int, TypeNode>())[variable.I] = argument;
        }
        if (substitution == null) return;
        foreach (var (index, concrete) in substitution)
            if (arguments[index] != concrete) arguments[index] = BirGraphValue.CopyType(concrete);
    }

    // A local uses its declaration; otherwise only the node's own Type/Ret
    // fields supply this policy's evidence, not general Surface/Sty inference.
    static TypeNode ActualArgType(IBirExpression value, Dictionary<BirLocalBinding, TypeNode> env)
        => value is BirLocal { Binding.HasValue: true } local && env.TryGetValue(local.Binding.Value, out var declared)
            ? declared : (value as BirGraphValue)?.OwnTypeOrReturnStamp;
}
