using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A request to create a new stdlib operation, never an existing call to rebind.
internal sealed record SourceHelperCall(string Owner, string Method, TypeNode[] Signature,
    IBirExpression[] Arguments, TypeNode Result, TypeNode[] TypeArguments = null);

sealed class SourceHelperBinder
{
    internal readonly record struct LocalShape(bool HasReceiverParameters, TypeNode[][] GenericBounds, TypeNode Result);
    sealed record Declaration(string Owner, string Name, bool Static, TypeNode[] Parameters, string Identity, LocalShape Shape);
    readonly Declaration[] declarations;
    readonly ReferenceMetadataIndex references;
    internal ReferenceMetadataIndex References => references;

    internal SourceHelperBinder(IEnumerable<BirFileDeclaration> roots, ReferenceMetadataIndex references)
        : this((references == null || references.CompilesStdlib ? roots : []).SelectMany(root => root.Methods.OrEmpty().Select(method => new Declaration(
            root.FileClass.OrDefault(), method.Name.OrDefault(), method.Static.OrDefault(),
            method.Params.OrDefault()?.Select(parameter => parameter.Type.OrDefault()).ToArray(), method.DeclarationId.OrDefault(),
            new(method.Params.OrEmpty().Any(parameter => parameter.Mods.OrDefault() is { } modifiers
                    && (modifiers.ExtensionReceiver.OrDefault() || modifiers.Context.OrDefault())),
                method.TypeParams.OrEmpty().Select(parameter => parameter.Constraints.OrEmpty().ToArray()).ToArray(),
                method.Ret.OrDefault())))), references) { }

    SourceHelperBinder(IEnumerable<Declaration> declarations, ReferenceMetadataIndex references)
    {
        this.declarations = declarations.ToArray();
        this.references = references;
    }

    internal TypeNode.Fqn StdlibClassifier(string sourceName) =>
        references == null || references.OwnsStdlibRuntimeDeclaration(sourceName)
            ? new TypeNode.Fqn(sourceName)
            : references.SelectedStdlibKotlinType(sourceName, []) with { Args = null };

    internal sealed record Selected(TypeNode.Fqn Owner, string Method, string Identity, TypeNode Result)
    {
        internal BirCallStatic Call(TypeNode[] signature, IBirExpression[] arguments, TypeNode result, TypeNode[] typeArguments = null)
            => new() {
                Target = BirStaticTarget.Kotlin(Identity, owner: Owner), Method = Method, Sig = signature, Args = arguments,
                Ret = result == null ? default : OptionalField<TypeNode>.Of(result),
                TypeArgs = typeArguments == null ? default : OptionalField<TypeNode[]>.Of(typeArguments.Select(SourceArgument).ToArray()),
            };
    }

    internal Selected Select(string owner, string name, int arity, TypeNode[] parameters, bool required = true)
    {
        if (references != null && !references.OwnsStdlibRuntimeDeclaration(owner))
        {
            var binding = references.AuthoredKotlinHelper(owner, name, arity, parameters, required: required);
            if (binding == null) return null;
            // An unchanged result has no semantic signature delta. Its type
            // still comes from the selected compile declaration, not the call.
            return new(new TypeNode.Fqn(owner) { KotlinAssembly = binding.DeclaringReference.AssemblyName },
                name, binding.DeclarationId, binding.DeclarationSemanticReturn ?? binding.KotlinReturnType ?? binding.ReturnTypeNode);
        }
        return SelectLocal(owner, name, arity, parameters, null, required);
    }

    // A role that depends on a source declaration's receiver or bounds can be
    // selected in its own module before those facts reach the physical ABI.
    internal Selected SelectLocal(string owner, string name, int arity, TypeNode[] parameters,
        Func<LocalShape, bool> matchesRole, bool required = true)
    {
        var matches = declarations.Where(method => method.Owner == owner && method.Name == name
            && method.Static && method.Shape.GenericBounds.Length == arity && method.Parameters is { } declared
            && declared.Length == parameters.Length
            && declared.Select((parameter, index) =>
                ReferenceMetadataIndex.SourceDeclarationDescribesCall(parameter, parameters[index])).All(match => match)
            && (matchesRole == null || matchesRole(method.Shape))).ToArray();
        if (matches.Length == 0 && !required) return null;
        if (matches.Length != 1)
            throw new InvalidOperationException($"Stdlib helper '{owner}.{name}' has {matches.Length} local declarations");
        return new(new TypeNode.Fqn(owner), name, matches[0].Identity
            ?? throw new InvalidOperationException("Stdlib helper has no declaration identity"), matches[0].Shape.Result);
    }

    internal static TypeNode SourceArgument(TypeNode argument) => argument switch {
        TypeNode.Projection projection => SourceArgument(projection.Of),
        TypeNode.Star => new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")),
        _ => argument,
    };

    internal bool SelectsKotlinConsolePrint(BirCallStatic call)
    {
        const string owner = "kotlin.io.ConsoleKt";
        if (call.Method.OrDefault() is not ("print" or "println") || call.Args.OrEmpty().Length != 1
            || call.DeclarationId.OrDefault() is not { } id) return false;
        return declarations.Any(method => method.Identity == id && method.Owner == owner
                && method.Static && method.Name == call.Method.Value)
            || references?.DeclarationIdentityReturn(id, owner, 0, isStatic: true) != null;
    }

    // Only the compiler-owned contract selects a helper. A transported call
    // already has an identity; its current spelling is not an input here.
    Dictionary<string, ProjectedCollectionSlot> collectionSlots;

    internal ProjectedCollectionSlot SelectedCollectionSlot(BirCallStatic call)
    {
        if (call.DeclarationId.OrDefault() is not { } id) return null;
        collectionSlots ??= BindCollectionSlots();
        return collectionSlots.GetValueOrDefault(id);
    }

    Dictionary<string, ProjectedCollectionSlot> BindCollectionSlots()
    {
        var slots = new Dictionary<string, ProjectedCollectionSlot>(StringComparer.Ordinal);
        foreach (var slot in ProjectedCollectionSlot.All)
        {
            if (Select(slot.Owner, slot.Helper, slot.Arity, slot.Signature(), required: false) is { } selected)
                slots.Add(selected.Identity, slot);
        }
        return slots;
    }

    internal BirCallStatic Create(SourceHelperCall request) => Create(request, out _);

    internal BirCallStatic Create(SourceHelperCall request, out TypeNode declaredResult)
    {
        var selected = Select(request.Owner, request.Method, request.TypeArguments?.Length ?? 0, request.Signature);
        declaredResult = selected.Result;
        return selected.Call(request.Signature, request.Arguments, request.Result, request.TypeArguments);
    }
}
