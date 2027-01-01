using System.Security.Cryptography;
using System.Text;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Placement decisions are allocated once over the owning typed declarations.
static partial class CompanionExtensionBinding
{
    internal sealed record Binding(string PhysicalName, TypeNode.Fqn PhysicalOwner, string ValueType = null,
        string AccessorDeclarationId = null);
    internal sealed record StaticMethodPair(string ImplementationId, MethodDefinitionIdentity Signature,
        MethodDefinitionIdentity Wrapper, int ReceiverArity);
    internal sealed record WrapperMethodPair(MethodDefinitionIdentity Signature, MethodDefinitionIdentity Wrapper, int ReceiverArity);
    public sealed class LocalIndex
    {
        internal LocalIndex(IReadOnlyDictionary<string, Binding> bindings, bool embedExtensionMarker,
            IReadOnlyList<StaticMethodPair> staticMethods, IReadOnlyList<WrapperMethodPair> wrappers) =>
            (Bindings, EmbedExtensionMarker, StaticMethods, Wrappers) = (bindings, embedExtensionMarker, staticMethods, wrappers);
        internal IReadOnlyDictionary<string, Binding> Bindings { get; }
        internal bool EmbedExtensionMarker { get; }
        internal IReadOnlyList<StaticMethodPair> StaticMethods { get; }
        IReadOnlyList<WrapperMethodPair> Wrappers { get; }

        internal void CompleteWrapperSignatures(IEnumerable<BirFileDeclaration> roots)
        {
            if (Wrappers.Count == 0) return;
            var selected = Wrappers.SelectMany(pair => new[] { pair.Signature, pair.Wrapper }).ToHashSet();
            var methods = roots.SelectMany(root => root.Types.OrEmpty()).SelectMany(type => type.Methods.OrEmpty())
                .Where(method => method.LocalMethodDefinition is { } definition && selected.Contains(definition))
                .ToDictionary(method => method.LocalMethodDefinition);
            foreach (var pair in Wrappers)
            {
                var signature = methods[pair.Signature].Params.OrEmpty();
                var wrapper = methods[pair.Wrapper].Params.OrEmpty();
                if (signature.Length != wrapper.Length)
                    throw new InvalidOperationException("Companion-extension wrapper does not match its selected marker signature");
                // Roslyn links an extension marker to its static wrapper by the exact
                // signature, including ordered modifiers. Allocate on the marker only;
                // the wrapper flattens the receiver frame ahead of its method frame.
                for (var i = 0; i < wrapper.Length; i++)
                {
                    wrapper[i].Type = RemapWrapperType(signature[i].Type.Value, pair.ReceiverArity);
                    wrapper[i].FunctionSignatureType = signature[i].FunctionSignatureType.HasValue
                        ? RemapWrapperType(signature[i].FunctionSignatureType.Value, pair.ReceiverArity) : default(OptionalField<TypeNode>);
                }
            }
        }
    }

    static TypeNode RemapWrapperType(TypeNode type, int methodShift) => TypedExecutableFrames.RewriteType(type, tv => tv.Scope switch {
        "type" => tv with { Scope = "method" },
        "method" when methodShift != 0 => tv with { I = tv.I + methodShift },
        _ => null,
    });

    static string CoreName(string kind, string sourceName)
    {
        var root = "dotkt$core$" + sourceName;
        return kind is "get" or "set" ? KotlinPropertyAccessors.PhysicalName(root, kind) : root;
    }

    static string StableId(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 16));

    static void ValidateKind(string kind)
    {
        if (kind is not ("get" or "set" or "function" or "field"))
            throw new InvalidOperationException("invalid companion extension member kind: " + kind);
    }

    static string PhysicalRoot(string receiverJson, string sourceName)
    {
        var receiver = ReceiverHead(TypeNode.Parse(receiverJson))
            ?? throw new InvalidOperationException(
                "companion extension receiver is not a classifier type: " + receiverJson);
        var encoded = Convert.ToHexString(Encoding.UTF8.GetBytes(ReceiverIdentity(receiver))).ToLowerInvariant();
        return "dotkt$companion$" + encoded + "$" + sourceName;
    }

    // A use selects its companion member by the declaration the frontend resolved: a call, accessor call or delegate
    // by its declaration id, a storage read or write by its source field and role. Owner, receiver and source name
    // describe the use; they select nothing.
    static string DeclarationKey(string declarationId) => "declaration\u001f" + declarationId;

    static string StorageKey(string sourceFieldId, string role) => "storage\u001f" + sourceFieldId + "\u001f" + role;

    static string ReceiverIdentity(TypeNode.Fqn receiver) => receiver.DeclarationAssembly is { } assembly
        ? assembly + "\u001f" + receiver.Name : receiver.Name;

    static TypeNode.Fqn ReceiverHead(TypeNode type)
    {
        while (type is TypeNode.Oblivious oblivious) type = oblivious.Of;
        while (type is TypeNode.Nullable nullable) type = nullable.Of;
        return type as TypeNode.Fqn;
    }

    readonly record struct UseFacts(string NodeKind, string DeclarationId, string SourceFieldId, string Receiver,
        TypeNode.Fqn Owner, string Name, string Accessor);
    sealed record UsePlan(Binding Target, string SourceName, string Kind, bool Identified);

    static UsePlan PlanUse(UseFacts facts, IReadOnlyDictionary<string, Binding> bindings, ReferenceMetadataIndex refs)
    {
        if (facts.DeclarationId != null && refs.TryDeclarationIdentity(facts.DeclarationId,
                out var exactName, out _, out var intrinsic, out _) && intrinsic == null)
        {
            if (facts.NodeKind is not ("callInline" or "callStatic" or "newDelegate"))
                throw new InvalidOperationException($"identified companion extension appears on unsupported BIR node '{facts.NodeKind ?? "<missing>"}'");
            return new(new Binding(exactName, refs.DeclarationOwner(facts.DeclarationId)), facts.Name, null, true);
        }
        var (kind, key) = facts.NodeKind switch {
            "callInline" or "newDelegate" => ("function", DeclarationKeyOf(facts.DeclarationId)),
            "callStatic" => (facts.Accessor is "get" or "set" ? facts.Accessor : "function", DeclarationKeyOf(facts.DeclarationId)),
            "staticField" or "lateinitGet" => ("get", StorageKeyOf(facts.SourceFieldId, "get")),
            "staticFieldSet" => ("set", StorageKeyOf(facts.SourceFieldId, "set")),
            _ => throw new InvalidOperationException($"companion extension tag appears on unsupported BIR node '{facts.NodeKind ?? "<missing>"}'"),
        };
        var name = facts.Name;
        if (facts.NodeKind == "callInline" && name != null)
        {
            var dot = name.LastIndexOf('.');
            name = dot < 0 ? name : name[(dot + 1)..];
        }
        if (key == null || !bindings.TryGetValue(key, out var binding)) throw Missing(facts, kind, name);
        return new(binding, name, kind, false);
    }

    static string DeclarationKeyOf(string declarationId) => declarationId == null ? null : DeclarationKey(declarationId);

    static string StorageKeyOf(string sourceFieldId, string role) => sourceFieldId == null ? null : StorageKey(sourceFieldId, role);

    static InvalidOperationException Missing(UseFacts facts, string kind, string sourceName) =>
        new($"no companion-extension declaration selected by {(facts.NodeKind is "staticField" or "staticFieldSet" or "lateinitGet"
                ? $"source field '{facts.SourceFieldId ?? "<missing>"}'" : $"declaration '{facts.DeclarationId ?? "<missing>"}'")} " +
            $"for '{facts.Owner?.Name ?? "<missing>"}.{sourceName ?? "<missing>"}' (receiver {facts.Receiver}, kind {kind}, BIR node {facts.NodeKind})");

}
