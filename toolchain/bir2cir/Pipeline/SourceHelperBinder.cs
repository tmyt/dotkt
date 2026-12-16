using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Only declaration facts cross this boundary. Helper selection and argument
// canonicalization are shared by owning source producers and remaining DOM
// consumers; executable arguments never change representation for binding.
sealed class SourceHelperBinder
{
    sealed record Declaration(string Owner, string Name, bool Static, int Arity,
        TypeNode[] Parameters, string Identity, TypeNode Result);
    readonly Declaration[] declarations;
    readonly ReferenceMetadataIndex references;
    internal ReferenceMetadataIndex References => references;

    internal SourceHelperBinder(IEnumerable<BirFileDeclaration> roots, ReferenceMetadataIndex references)
        : this((references == null || references.CompilesStdlib ? roots : []).SelectMany(root => root.Methods.OrEmpty().Select(method => new Declaration(
            root.FileClass.OrDefault(), method.Name.OrDefault(), method.Static.OrDefault(),
            method.TypeParams.OrEmpty().Length, method.Params.HasValue
                ? method.Params.Value.Select(parameter => parameter.Type.OrDefault()).ToArray() : null,
            method.DeclarationId.OrDefault(), method.Ret.OrDefault()))), references) { }

    SourceHelperBinder(IEnumerable<Declaration> declarations, ReferenceMetadataIndex references)
    {
        this.declarations = declarations.ToArray();
        this.references = references;
    }

    internal TypeNode.Fqn StdlibClassifier(string sourceName) =>
        references == null || references.OwnsStdlibRuntimeDeclaration(sourceName)
            ? new TypeNode.Fqn(sourceName)
            : references.SelectedStdlibKotlinType(sourceName, []) with { Args = null };

    internal (string Identity, TypeNode Result) Select(string owner, string name, int arity, TypeNode[] parameters)
    {
        var matches = declarations.Where(method => method.Owner == owner && method.Name == name
            && method.Static && method.Arity == arity && method.Parameters is { } declared
            && declared.Length == parameters.Length
            && declared.Select((parameter, index) =>
                ReferenceMetadataIndex.SourceDeclarationDescribesCall(parameter, parameters[index])).All(match => match)).ToArray();
        if (matches.Length == 1)
            return (matches[0].Identity ?? throw new InvalidOperationException("Collection helper has no declaration identity"), matches[0].Result);
        if (matches.Length > 1)
            throw new InvalidOperationException("Ambiguous source collection helper declaration: " + owner + "." + name);
        var binding = references?.AuthoredKotlinHelper(owner, name, arity, parameters)
            ?? throw new InvalidOperationException("Missing source collection helper declaration: " + owner + "." + name);
        return (binding.DeclarationId, binding.DeclarationSemanticReturn);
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

    // A late optimization can classify a selected compiler helper, but it
    // cannot turn an owner and method spelling into a new helper selection.
    internal bool SelectsCompilerHelper(BirCallStatic call, string owner)
    {
        if (call.DeclarationId.OrDefault() is not { } id) return false;
        var name = call.Method.OrDefault();
        if (!call.MemberRef.HasValue
            && declarations.Any(method => method.Identity == id && method.Static
                && method.Owner == owner && method.Name == name)) return true;
        return references?.SelectsCompilerHelper(id, owner, name, call.MemberRef.OrDefault()) == true;
    }

    internal BirCallStatic Bind(BirCallStatic call) => call with {
        DeclarationId = Select(((TypeNode.Fqn)call.Owner.Value).Name, call.Method.Value,
            call.TypeArgs.HasValue ? call.TypeArgs.Value.Length : 0, call.Sig.Value).Identity,
        TypeArgs = call.TypeArgs.HasValue ? call.TypeArgs.Value.Select(SourceArgument).ToArray() : call.TypeArgs,
    };
}
