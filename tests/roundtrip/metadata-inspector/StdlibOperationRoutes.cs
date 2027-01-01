extern alias BirBackend;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DotKt.Bir;
using Backend = BirBackend::ReferenceMetadataIndex;
using Substitution = BirBackend::MemberCallSubstitution;
using Body = BirBackend::DotKt.Bir.Lowering;

internal sealed class StdlibOperationRoutes : IDisposable
{
    readonly Backend refs;
    readonly MetadataReader metadata;
    readonly MetadataAttributes attributes;
    readonly Guid module;
    readonly HashSet<string> inherited = new(StringComparer.Ordinal);

    internal static string[] CompileReferences(string project)
    {
        const string prefix = "compile-ref=";
        return File.ReadLines(Path.Combine(project, "dotkt-compile-options.txt"))
            .Where(line => line.StartsWith(prefix, StringComparison.Ordinal))
            .Select(line => line[prefix.Length..]).ToArray();
    }

    internal StdlibOperationRoutes(MetadataReader metadata, string project)
    {
        this.metadata = metadata;
        attributes = new(metadata);
        module = metadata.GetGuid(metadata.GetModuleDefinition().Mvid);
        refs = Backend.Build(CompileReferences(project));
        // A redeclaration can have no CLR binding of its own. Only a real
        // call identifies the overridden slot; the private MethodDef does not.
        foreach (var input in File.ReadLines(Path.Combine(project, "dotkt-bir-outputs.txt")))
            BirBackend::BirFileCodec.Decode(BirBackend::BirBuffer.Read(input)).Visit(node => {
                if (node is Body.BirCallInstance call && call.DeclarationId.OrDefault() is { } id &&
                    call.Overrides.HasValue && BirBackend::DeclarationRename.ResolveSlot(call, refs) != null)
                    inherited.Add(id);
            });
    }

    public void Dispose() => refs.Dispose();

    TypeNode.Fqn SelectedOwner(TypeDefinitionHandle declaring)
    {
        var owner = new TypeNode.Fqn(Backend.BareOwnerFqn(NativeSignatureReader.NominalLeaf(metadata, declaring).Name)) {
            KotlinAssembly = refs.CompileStdlibName,
        };
        if (refs.DeclaredClrAlias(owner, out var arity) == null) arity = attributes.TypeFacts(declaring)?.Hierarchy?.NullableFrame?.SourceArity
            ?? metadata.GetTypeDefinition(declaring).GetGenericParameters().Count;
        if (arity > 0) owner = owner with { Args = Enumerable.Range(0, arity).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray() };

        return owner;
    }

    // Kotlin's built-in Enum is initialized by enum lowering, never a
    // superclass whose constructor user code can select for delegation.
    internal bool CanDelegate(int token)
    {
        var method = metadata.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.EntityHandle(token));
        var owner = SelectedOwner(method.GetDeclaringType());
        var builtin = new TypeNode.Fqn("kotlin.Enum") { KotlinAssembly = refs.CompileStdlibName };
        if (refs.SameNominalTypeDefinition(builtin, owner)) return false;
        return !refs.IsAliasedOwner(owner) || refs.PhysicalOwnerDefinition(owner) is not { IsSealed: true };
    }

    internal bool Binds(int token, bool delegation)
    {
        var id = $"{module:N}:{token:X8}";
        var method = metadata.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.EntityHandle(token));
        var declaring = method.GetDeclaringType();
        var owner = SelectedOwner(declaring);
        const MethodAttributes ctor = MethodAttributes.SpecialName | MethodAttributes.RTSpecialName;
        if ((method.Attributes & ctor) == ctor && metadata.StringComparer.Equals(method.Name, ".ctor"))
            return StdlibConstructorRoute.Binds(refs, owner, id, delegation);
        if (refs.TryDeclarationClrBinding(id, out _) || refs.TryDeclarationArrayFactory(id, out _, out _)) return true;
        if (!refs.IsAliasedOwner(owner) || (method.Attributes & MethodAttributes.Static) != 0) return false;

        // Calling the adapter does not cover a direct super call into a
        // concrete body. Such a body requires its own shipped target.
        if ((method.Attributes & MethodAttributes.Abstract) != 0 && refs.ValueAdapter(id) != null) return true;
        if ((metadata.GetTypeDefinition(declaring).Attributes & TypeAttributes.Interface) != 0)
            return inherited.Contains(id) || BindInterface(owner, id, (MethodDefinitionHandle)MetadataTokens.EntityHandle(token));
        if (attributes.TypeFacts(declaring) is not { ValueStorage: { } storage } facts || !facts.HasFlag(KotlinTypeFlags.Value))
            return false;
        _ = attributes.SelectedValueField(declaring, storage);
        const MethodAttributes virtualSlot = MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.Abstract;
        return storage.GetterToken == token || (method.Attributes & virtualSlot) == MethodAttributes.Virtual;
    }

    bool BindInterface(TypeNode.Fqn owner, string id, MethodDefinitionHandle method)
    {
        if (refs.SelectedStdlibDeclaration(id) is not { } source) return false;
        static Body.BirLocal Input(TypeNode type) => new() { Binding = new Body.BirLocalBinding(), Sty = type };
        var signature = refs.DeclarationOverrideParameters(id) ?? refs.KotlinValueSignature(id).Parameters
            ?? refs.PhysicalDeclarationSignature(id).Parameters;
        if (signature == null) return false;
        var call = new Body.BirCallInstance {
            Target = Body.BirInstanceTarget.Kotlin(owner, id),
            Method = source.Name,
            Recv = Input(owner), Sig = signature,
            Args = signature.Select(type => (Body.IBirExpression)Input(type)).ToArray(),
        };
        foreach (var property in metadata.GetTypeDefinition(metadata.GetMethodDefinition(method).GetDeclaringType()).GetProperties())
        {
            var accessors = metadata.GetPropertyDefinition(property).GetAccessors();
            if (accessors.Getter != method && accessors.Setter != method) continue;
            call.Prop = accessors.Getter == method ? "get" : "set";
            call.PropertyAccessor = call.Prop;
            call.PropertyName = source.Name;
            break;
        }
        var statement = new Body.BirExpressionStatement { Expr = call };
        var file = new Body.BirFileDeclaration { Methods = new[] { new Body.BirFunctionDeclaration {
            Body = new Body.IBirStatement[] { statement },
        } } };
        var captured = new BirBackend::SourceCollectionInputs([file], refs);
        BirBackend::CollectionHelperBinding.Apply([file], refs, new Dictionary<string, string>(), captured,
            selectedDeclaration: refs.SelectedStdlibDeclaration);
        if (!ReferenceEquals(statement.Expr.Value, call))
            return statement.Expr.Value is Body.BirCallStatic helper
                && helper.DeclarationId.OrDefault() is { } target && refs.SelectedPhysicalMethod(target) != null;
        var context = new BirBackend::CollectionHelperBinding.CollectionSourceContext(refs.SelectedStdlibDeclaration);
        return Substitution.TransformCall(call, refs, context) != null;
    }
}
