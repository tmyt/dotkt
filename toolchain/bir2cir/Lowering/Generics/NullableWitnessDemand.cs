using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Reserve full evidence for each published reified binder independently of
// the current body. Private methods and lifted frames acquire only the evidence
// their operations and selected callees need. Propagate it by declaration ID
// and explicit positional type arguments, never by CLR storage type.
// Before the fixed point, private source-graph snapshots materialize actually omitted defaults, including
// callInline slots. Those operations belong to their omitting callers, not unconditionally to their declarations.
sealed partial class NullableWitnessDemand
{
    readonly IReadOnlyDictionary<string, int[]> _localDeclarations;
    readonly IReadOnlyDictionary<string, int[]> _reifiedDeclarations;
    readonly ReferenceMetadataIndex _refs;
    IReadOnlySet<string> Published { get; init; }
    internal int[] PublishedReified(string id) =>
        id != null && Published?.Contains(id) == true ? _reifiedDeclarations[id] : [];
    bool reflectedOnly;
    internal NullableWitnessDemand Reflected { get; private set; }

    // An implementation helper owns a different MethodDef, not a new
    // declaration of the lexical Kotlin binders. Keep the association local
    // to this compilation, with source positions shared by every helper.
    readonly Dictionary<string, string> bodyBinders = new(StringComparer.Ordinal);
    internal void BindBody(string helper, string declaration) => bodyBinders.Add(helper, declaration);
    internal string BinderOf(string id) => id != null && bodyBinders.TryGetValue(id, out var source) ? source : id;

    internal int[] Indices(string id) => _localDeclarations.TryGetValue(id, out var local) ? local
        : (reflectedOnly ? _refs?.ReflectedWitnessIndices(id) : _refs?.NullableWitnessTypeParameterIndices(id)) ?? [];

    internal IReadOnlySet<int> QualifiedReifiedArguments(BirGraphValue call, TypeNode[] arguments)
    {
        if (arguments == null || !arguments.Any(argument => argument is TypeNode.Tv { DefinitelyNotNull: true })
            || NullableRepresentationViews.MethodFrameId(call) is not { } id) return null;
        var reified = _reifiedDeclarations.GetValueOrDefault(id) ?? _refs?.ReifiedTypeParameterIndices(id);
        if (reified == null) return null;
        HashSet<int> selected = null;
        foreach (var index in reified)
            if (arguments[index] is TypeNode.Tv { DefinitelyNotNull: true })
                (selected ??= new()).Add(index);
        return selected;
    }

    NullableWitnessDemand(IReadOnlyDictionary<string, int[]> localDeclarations, ReferenceMetadataIndex refs,
        IReadOnlyDictionary<string, int[]> reifiedDeclarations)
    {
        _localDeclarations = localDeclarations;
        _refs = refs;
        _reifiedDeclarations = reifiedDeclarations;
    }

    public IReadOnlyDictionary<string, int[]> LocalDeclarations => _localDeclarations;

    public static void SelfTest()
    {
        var directId = "selftest:direct";
        var forwardId = "selftest:forward";
        var unusedId = "selftest:unused";
        var boolean = new TypeNode.Fqn("kotlin.Boolean");
        var variable = new TypeNode.Tv("method", 0);
        BirConstant Null() => new() { Type = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Nothing")), Value = new BirLiteral.NullLiteral() };
        BirFunctionDeclaration Method(string name, string id, IBirExpression value) => new() {
            Name = name, DeclarationId = id, Static = true, TypeParams = new[] { new BirTypeParameter { Name = "T", Reified = true } },
            Params = Array.Empty<BirParameter>(), Ret = boolean,
            Body = new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(value) } },
        };
        BirCallStatic Forward(TypeNode argument) => new() {
            Target = BirStaticTarget.Kotlin(directId, ownerType: new TypeNode.Fqn("WitnessSelfTest")), Method = "direct",
            TypeArgs = new[] { argument }, Args = Array.Empty<IBirExpression>(), Sig = Array.Empty<TypeNode>(), Ret = boolean,
        };
        var root = new BirFileDeclaration {
            FileClass = "WitnessSelfTest", Types = Array.Empty<IBirTypeDeclaration>(),
            Methods = new[] {
                Method("direct", directId, new BirIsInstance { Type = variable, E = Null() }),
                Method("forward", forwardId, Forward(variable)),
                Method("unused", unusedId, new BirConstant { Type = boolean, Value = new BirLiteral.BooleanLiteral(true) }),
                Method("safe", "selftest:safe", new BirInstanceOrNull { Type = variable, ReifiedTypeOperand = true, E = Null() }),
                Method("unchecked", "selftest:unchecked", new BirInstanceOrNull { Type = variable, ReifiedTypeOperand = false, E = Null() }),
                Method("nullableForward", "selftest:nullable-forward", Forward(new TypeNode.Nullable(variable))),
            },
        };
        root.Methods.Value[3].Ret = new TypeNode.Nullable(variable);
        root.Methods.Value[4].Ret = new TypeNode.Nullable(variable);
        var withMarkers = Collect(new[] { root }, null).LocalDeclarations;
        var withoutMarkersRoot = (BirFileDeclaration)root.DeepClone();
        withoutMarkersRoot.Visit(node => { if (node is BirTypeParameter parameter) parameter.Reified = default; });
        var withoutMarkers = Collect(new[] { withoutMarkersRoot }, null).LocalDeclarations;
        if (!withMarkers[directId].SequenceEqual(new[] { 0 })
            || !withMarkers[forwardId].SequenceEqual(new[] { 0 })
            || withMarkers[unusedId].Length != 0
            || !withMarkers["selftest:safe"].SequenceEqual(new[] { 0 })
            || withMarkers["selftest:unchecked"].Length != 0
            || !withMarkers["selftest:nullable-forward"].SequenceEqual(new[] { 0 })
            || withMarkers.Any(entry => !entry.Value.SequenceEqual(withoutMarkers[entry.Key])))
            throw new InvalidOperationException(
                "nullable-witness demand self-test failed: demand depends on Kotlin reified markers or call propagation");
        TypedDefaultDemandSelfTest();
    }

    static IReadOnlyDictionary<string, int[]> Freeze(
        IReadOnlyDictionary<string, HashSet<int>> source) => source.ToDictionary(
            entry => entry.Key,
            entry => entry.Value.OrderBy(index => index).ToArray(),
            StringComparer.Ordinal);

    static int[] ResolveFramePositions(
        IEnumerable<TypeVariable> variables,
        IReadOnlyList<TypeNode> typeArguments,
        string context,
        bool dense)
    {
        var positions = new HashSet<int>();
        foreach (var variable in variables)
        {
            if (dense)
            {
                if (variable.Index < 0 || variable.Index >= typeArguments.Count)
                    throw new InvalidOperationException(
                        $"bir2cir: {context} has no dense type argument at nullable-witness position {variable.Index}");
                positions.Add(variable.Index);
                continue;
            }

            var matches = typeArguments.Select((argument, index) => (argument, index))
                .Where(entry => entry.argument is TypeNode.Tv tv
                    && tv.Scope == variable.Scope && tv.I == variable.Index)
                .Select(entry => entry.index)
                .ToArray();
            if (matches.Length != 1)
                throw new InvalidOperationException(
                    $"bir2cir: {context} maps nullable-sensitive {variable.Scope} type parameter {variable.Index} " +
                    $"to {matches.Length} materialized type arguments");
            positions.Add(matches[0]);
        }
        return positions.OrderBy(index => index).ToArray();
    }

    readonly record struct TypeVariable(string Scope, int Index);
}
