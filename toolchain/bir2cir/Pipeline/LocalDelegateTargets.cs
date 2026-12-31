using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// An occurrence supersedes its source ID. The owner of a lifted callable
// is its semantic owner even while its declaration still lives on the file.
sealed class LocalDelegateTargets<T> where T : class
{
    readonly record struct Key(string Owner, string Id, MethodDefinitionIdentity Method);
    readonly Dictionary<Key, T> definitions = new();

    internal void Add(string container, BirFunctionDeclaration method, T value)
    {
        var owner = method.SemanticOwner.OrDefault() ?? container;
        if (method.LocalMethodDefinition is { } selected)
            definitions.Add(new(owner, null, selected), value);
        if (method.DeclarationId.OrDefault() is { } id)
        {
            var key = new Key(owner, id, null);
            // Copies can share an ID after placement. Only the occurrence
            // distinguishes them; never let traversal order pick one.
            if (!definitions.TryAdd(key, value)) definitions[key] = null;
        }
    }

    internal T Selected(IBirExpression target)
    {
        var owner = target switch {
            BirNewDelegate value when !value.MemberRef.HasValue => value.CalleeOwner.OrDefault(),
            BirNewBoundDelegate value when !value.MemberRef.HasValue =>
                value.CalleeOwner.OrDefault() ?? value.OwnerType.OrDefault(),
            BirNewClosure value => value.ClosureType.OrDefault(),
            _ => null,
        };
        if (owner is not TypeNode.Fqn { DeclarationAssembly: null, ProducerRelative: not true } local) return null;
        var node = (BirGraphValue)target;
        var key = node.LocalMethodDefinition is { } occurrence
            ? new Key(local.Name, null, occurrence)
            : new Key(local.Name, node.DeclarationIdentityFact.OrDefault(), null);
        return definitions.GetValueOrDefault(key)
            ?? throw new InvalidOperationException($"Missing or ambiguous selected delegate target on '{local.Name}'");
    }
}
