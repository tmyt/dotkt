using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using RepresentationRole = DotKt.Bir.NullableRepresentationFrame.Role;

// Analysis only: source declarations and bodies are not rewritten here. Keep
// executable demand distinct from the signature of a separately callable method.
static partial class NullableRepresentationDemand
{
    static readonly RepresentationRole[] CompanionRoles = {
        RepresentationRole.Nullable, RepresentationRole.Storage, RepresentationRole.NullableStorage, RepresentationRole.Element, RepresentationRole.NullableElement,
        RepresentationRole.NonNullElement, RepresentationRole.NonNull,
    };

    internal sealed class Variables
    {
        readonly Dictionary<(string Scope, RepresentationRole Role), HashSet<int>> _indices = CompanionRoles
            .SelectMany(role => new[] { ("type", role), ("method", role) })
            .ToDictionary(key => key, _ => new HashSet<int>());
        public HashSet<int> Type => For("type", RepresentationRole.Nullable);
        public HashSet<int> Method => For("method", RepresentationRole.Nullable);
        public int Count => _indices.Values.Sum(indices => indices.Count);
        internal bool OwnerNullableOnly => Count == Type.Count;
        // A region has only its enclosing instance's type arguments. Never
        // outline an operand that private body dispatch cannot supply.
        internal bool CanOutline => CompanionRoles.All(role => For("method", role).Count == 0
            && (BodyDispatchRole(role) || For("type", role).Count == 0));

        internal IEnumerable<NullableRepresentationFrame.Slot> Missing(string scope, NullableRepresentationFrame frame) =>
            CompanionRoles.SelectMany(role => For(scope, role).Order()
                .Select(index => new NullableRepresentationFrame.Slot(index, role))).Except(frame.Companions);

        internal void CopyTo(Variables destination)
        {
            foreach (var (key, indices) in _indices) destination._indices[key].UnionWith(indices);
        }

        public HashSet<int> For(string scope, RepresentationRole role) => _indices.TryGetValue((scope, role), out var indices)
            ? indices : throw new InvalidOperationException("Unknown representation demand scope or role");

        public void Add(TypeNode.Tv variable, RepresentationRole role = RepresentationRole.Nullable) =>
            For(variable.Scope, role).Add(variable.I);
    }

    static void RequireRepresentation(TypeNode type, RepresentationRole role, Variables result, string scope = null)
    {
        if (type is TypeNode.Tv variable)
        {
            if (scope == null || variable.Scope == scope)
                result.Add(variable, variable.DefinitelyNotNull == true && role == RepresentationRole.Element ? RepresentationRole.NonNullElement : role);
        }
        else if (type is TypeNode.Nullable nullable)
            RequireRepresentation(nullable.Of, role switch { RepresentationRole.Storage => RepresentationRole.NullableStorage, RepresentationRole.Element => RepresentationRole.NullableElement, _ => role }, result, scope);
        else if (type is TypeNode.Oblivious oblivious) RequireRepresentation(oblivious.Of, role, result, scope);
        else if (type is TypeNode.Projection projection) RequireRepresentation(projection.Of, role, result, scope);
    }

    // The declared Kotlin type can retain arrays erased from the executable
    // signature. Read only method component roles here: unlike Visit, do not
    // close owner applications or follow their alias and representation frames.
    static void DemandDeclaredMethodArrayElements(TypeNode type, Variables signature)
    {
        void Visit(TypeNode nested) => DemandDeclaredMethodArrayElements(nested, signature);
        switch (type)
        {
            case TypeNode.Array { Rank: 1, SzArray: true } array:
                RequireRepresentation(array.Elem, RepresentationRole.Element, signature, scope: "method");
                Visit(array.Elem);
                break;
            case TypeNode.Fqn { Name: BirTypeLowering.PointerIntrinsicFqn or FunctionPointerVocabulary.Pointer }:
                break;
            case TypeNode.Fqn { Args: { } arguments }:
                foreach (var argument in arguments) Visit(argument);
                break;
            case TypeNode.Nullable nullable: Visit(nullable.Of); break;
            case TypeNode.Oblivious oblivious: Visit(oblivious.Of); break;
            case TypeNode.Projection projection: Visit(projection.Of); break;
            case TypeNode.ByRef reference: Visit(reference.Of); break;
            case TypeNode.Fn function:
                Visit(function.Ret);
                foreach (var parameter in function.DelegateParams) Visit(parameter);
                foreach (var context in function.Ctx ?? Array.Empty<TypeNode>()) Visit(context);
                break;
        }
    }

    static void Visit(TypeNode type, bool argument, Variables result,
        Func<TypeNode.Fqn, NullableRepresentationFrame> frames, GenericRepresentationPolicy policy, bool element = false)
    {
        switch (type)
        {
            case TypeNode.Nullable { Of: TypeNode.Tv variable } when argument:
                result.Add(variable, element ? RepresentationRole.NullableElement : RepresentationRole.Nullable);
                break;
            case TypeNode.Tv variable when argument && element:
                RequireRepresentation(variable, RepresentationRole.Element, result);
                break;
            case TypeNode.Nullable nullable:
                if (argument) RequireRepresentation(nullable.Of,
                    element ? RepresentationRole.NullableElement : RepresentationRole.Nullable, result);
                Visit(nullable.Of, false, result, frames, policy);
                break;
            case TypeNode.Oblivious oblivious:
                Visit(oblivious.Of, argument, result, frames, policy, element);
                break;
            case TypeNode.Projection projection:
                Visit(projection.Of, argument, result, frames, policy, element);
                break;
            case TypeNode.Fqn { Name: BirTypeLowering.PointerIntrinsicFqn or FunctionPointerVocabulary.Pointer }:
                break;
            case TypeNode.Fqn { Args: { } arguments } named:
                foreach (var item in arguments) Visit(item, true, result, frames, policy,
                    policy?.UsesElementArguments(named) == true);
                if (frames(named) is { } frame)
                {
                    if (arguments.Length != frame.SourceArity)
                        throw new InvalidOperationException($"Constructed type '{named.Name}' has {arguments.Length} arguments, "
                            + $"but its declared nullable frame has source arity {frame.SourceArity}");
                    foreach (var slot in frame.Companions)
                        RequireRepresentation(arguments[slot.SourceIndex],
                            policy?.ApplicationRole(named, slot.Representation) ?? slot.Representation, result);
                }
                break;
            case TypeNode.Array array:
                Visit(array.Elem, true, result, frames, policy);
                break;
            case TypeNode.ByRef byRef:
                Visit(byRef.Of, false, result, frames, policy);
                break;
            case TypeNode.Fn function:
                Visit(function.Ret, true, result, frames, policy);
                foreach (var parameter in function.DelegateParams) Visit(parameter, false, result, frames, policy);
                foreach (var context in function.Ctx ?? Array.Empty<TypeNode>()) Visit(context, false, result, frames, policy);
                break;
        }
    }

}
