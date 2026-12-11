using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DotKt.Bir;

// Placement decisions are allocated once over the owning typed declarations.
// The remaining DOM use binders consume these same scalar identities.
static partial class CompanionExtensionBinding
{
    internal sealed record Binding(string PhysicalName, string PhysicalOwner, string ValueType = null,
        string AccessorDeclarationId = null);
    // A use selects its placement by the identity the frontend carried: a callable by its declaration id,
    // field-backed storage by its source field id and access kind. Neither is ever re-found by spelling.
    public sealed class LocalIndex
    {
        internal LocalIndex(IReadOnlyDictionary<string, Binding> declarations,
            IReadOnlyDictionary<(string Field, string Kind), Binding> storage)
        {
            Declarations = declarations;
            Storage = storage;
        }
        internal IReadOnlyDictionary<string, Binding> Declarations { get; }
        internal IReadOnlyDictionary<(string Field, string Kind), Binding> Storage { get; }
    }

    public static void BindMaterializedUses(JsonNode root, LocalIndex local, ReferenceMetadataIndex refs)
        => RewriteUses(root, local, refs);

    static TypeNode RemapWrapperType(TypeNode type, int methodShift) => type switch
    {
        TypeNode.Tv tv when tv.Scope == "type" => new TypeNode.Tv("method", tv.I),
        TypeNode.Tv tv when tv.Scope == "method" => new TypeNode.Tv("method", tv.I + methodShift),
        TypeNode.Fqn f => f with { Args = f.Args?.Select(arg => RemapWrapperType(arg, methodShift)).ToArray() },
        TypeNode.Nullable nullable => new TypeNode.Nullable(RemapWrapperType(nullable.Of, methodShift)),
        TypeNode.Oblivious oblivious => new TypeNode.Oblivious(RemapWrapperType(oblivious.Of, methodShift)),
        TypeNode.Array array => new TypeNode.Array(RemapWrapperType(array.Elem, methodShift)),
        TypeNode.ByRef byRef => new TypeNode.ByRef(RemapWrapperType(byRef.Of, methodShift)),
        TypeNode.Fn function => new TypeNode.Fn(
            function.Suspend,
            RemapWrapperType(function.Ret, methodShift),
            function.Params.Select(parameter => RemapWrapperType(parameter, methodShift)).ToArray(),
            function.Recv == null ? null : RemapWrapperType(function.Recv, methodShift),
            function.Clr,
            function.Ctx?.Select(parameter => RemapWrapperType(parameter, methodShift)).ToArray()),
        _ => type,
    };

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

    internal static string CanonicalReceiver(string receiver)
    {
        var classifier = ReceiverHead(TypeNode.Parse(receiver))
            ?? throw new InvalidOperationException(
                "companion extension receiver is not a classifier type: " + receiver);
        // Kotlin accepts only a bare classifier here. A projected generic classifier may be rehydrated by the
        // consumer frontend as C<Any>, but those arguments are not part of the companion association.
        return TypeNode.ToJson(classifier with { Args = null, Classifier = null });
    }

    static string ReceiverIdentity(TypeNode.Fqn receiver) => receiver.DeclarationAssembly is { } assembly
        ? assembly + "\u001f" + receiver.Name : receiver.Name;

    // A classifier imported from an ordinary C# assembly is commonly a platform type (`oblivious(fqn)`). The
    // companion association is the bare classifier and is independent of NRT flexibility/nullability.
    static string ReceiverClassifier(JsonNode node) => ReceiverClassifier(TypeJson.Read(node));

    internal static string ReceiverClassifier(TypeNode type) => ReceiverHead(type)?.Name;

    static TypeNode.Fqn ReceiverHead(TypeNode type)
    {
        while (type is TypeNode.Oblivious oblivious) type = oblivious.Of;
        while (type is TypeNode.Nullable nullable) type = nullable.Of;
        return type as TypeNode.Fqn;
    }

    static void RewriteUses(JsonNode node, LocalIndex local, ReferenceMetadataIndex refs)
    {
        switch (node)
        {
            case JsonObject obj:
                RewriteUse(obj, local, refs);
                foreach (var child in obj.Select(pair => pair.Value).Where(value => value != null).ToList())
                    RewriteUses(child, local, refs);
                break;
            case JsonArray array:
                foreach (var child in array.Where(value => value != null).ToList())
                    RewriteUses(child, local, refs);
                break;
        }
    }

    readonly record struct UseFacts(string NodeKind, string DeclarationId, string SourceFieldId, string Receiver,
        string Owner, string Name, string Accessor);
    sealed record UsePlan(Binding Target, string SourceName, string Kind, bool Identified);

    static UsePlan PlanUse(UseFacts facts, LocalIndex local, ReferenceMetadataIndex refs)
    {
        var kind = facts.NodeKind switch {
            "callInline" or "newDelegate" => "function",
            "callStatic" => facts.Accessor is "get" or "set" ? facts.Accessor : "function",
            "staticField" or "lateinitGet" => "get", "staticFieldSet" => "set",
            _ => throw new InvalidOperationException($"companion extension tag appears on unsupported BIR node '{facts.NodeKind ?? "<missing>"}'"),
        };
        var name = facts.Name;
        if (facts.NodeKind == "callInline")
        {
            if (facts.Owner == null || name == null) throw Unlinked(facts, kind, "has no callee");
            var dot = name.LastIndexOf('.');
            name = dot < 0 ? name : name[(dot + 1)..];
        }
        if (facts.NodeKind is "staticField" or "staticFieldSet" or "lateinitGet")
        {
            // Direct storage access is emitted only for this module's own field-backed property.
            if (facts.SourceFieldId is not { } field) throw Unlinked(facts, kind, "carries no source field identity");
            return local.Storage.TryGetValue((field, kind), out var storage)
                ? new(storage, name, kind, false)
                : throw Unlinked(facts, kind, $"selects storage '{field}' with no {kind} accessor in this module");
        }
        if (facts.DeclarationId is not { } id) throw Unlinked(facts, kind, "carries no declaration identity");
        if (local.Declarations.TryGetValue(id, out var binding)) return new(binding, name, kind, false);
        if (!refs.TryDeclarationIdentity(id, out var exactName, out var exactOwner, out var intrinsic, out _))
            throw Unlinked(facts, kind, $"selects unknown declaration identity '{id}'");
        if (intrinsic != null) throw Unlinked(facts, kind, $"selects intrinsic declaration '{id}', which has no physical placement");
        return new(new Binding(exactName, exactOwner), facts.Name, null, true);
    }

    static void RewriteUse(JsonObject node, LocalIndex local, ReferenceMetadataIndex refs)
    {
        if (Str(node["companionReceiver"]) is not string receiver
            || node["companionSourceName"] != null || node["companionMemberKind"] != null) return;
        var nodeKind = Str(node["k"]);
        var owner = nodeKind switch {
            "callInline" => TypeJson.OwnerName(node["owner"]),
            "callStatic" => TypeJson.OwnerName(node["calleeOwner"]) ?? TypeJson.OwnerName(node["owner"]) ?? TypeJson.OwnerName(node["ownerType"]),
            "newDelegate" => TypeJson.OwnerName(node["calleeOwner"]),
            _ => TypeJson.OwnerName(node["ownerType"]),
        };
        var name = nodeKind == "callInline" ? TypeJson.OwnerName(node["callee"])
            : Str(node[nodeKind is "staticField" or "staticFieldSet" or "lateinitGet" ? "name" : "method"]);
        var plan = PlanUse(new(nodeKind, Str(node[DeclarationIdentityBinding.Key]), Str(node["sourceFieldId"]), receiver, owner, name,
            Str(node["prop"])), local, refs);
        var target = plan.Target;
        switch (nodeKind)
        {
            case "callInline":
                node["owner"] = TypeJson.Fqn(target.PhysicalOwner);
                node["callee"] = TypeJson.Fqn(target.PhysicalOwner + "." + target.PhysicalName);
                break;
            case "callStatic":
                if (!plan.Identified && plan.Kind is "get" or "set") KotlinPropertyAccessors.PreserveCallIdentity(node, plan.SourceName, plan.Kind);
                node["method"] = target.PhysicalName;
                RewriteStaticOwner(node, target.PhysicalOwner);
                if (node[DeclarationIdentityBinding.Key] == null && target.AccessorDeclarationId is { } accessor)
                    node[DeclarationIdentityBinding.Key] = accessor;
                node.Remove("prop");
                break;
            case "newDelegate":
                node["method"] = target.PhysicalName;
                node["calleeOwner"] = TypeJson.Fqn(target.PhysicalOwner);
                break;
            default:
                var value = nodeKind == "staticFieldSet" ? node["value"]?.DeepClone() : null;
                var style = node["sty"]?.DeepClone();
                node.Clear();
                if (style != null) node["sty"] = style;
                node["k"] = "callStatic";
                node["ownerType"] = TypeJson.Fqn(target.PhysicalOwner);
                node["method"] = target.PhysicalName;
                KotlinPropertyAccessors.PreserveCallIdentity(node, plan.SourceName, plan.Kind);
                if (target.AccessorDeclarationId is { } selected) node[DeclarationIdentityBinding.Key] = selected;
                node["sig"] = plan.Kind == "set" && target.ValueType != null ? new JsonArray(JsonNode.Parse(target.ValueType)) : new JsonArray();
                node["args"] = value == null ? new JsonArray() : new JsonArray(value);
                break;
        }
        node.Remove("companionReceiver");
    }

    static void RewriteStaticOwner(JsonObject node, string physicalOwner)
    {
        if (node["calleeOwner"] is not null) node["calleeOwner"] = TypeJson.Fqn(physicalOwner);
        else if (node["owner"] is not null) node["owner"] = TypeJson.Fqn(physicalOwner);
        else if (node["ownerType"] is not null) node["ownerType"] = TypeJson.Fqn(physicalOwner);
        else node["calleeOwner"] = TypeJson.Fqn(physicalOwner);
    }

    static InvalidOperationException Unlinked(UseFacts facts, string kind, string problem) =>
        new($"bir2cir: companion-extension use '{facts.Owner ?? "<missing>"}.{facts.Name ?? "<missing>"}' " +
            $"(receiver {facts.Receiver}, kind {kind}, BIR node {facts.NodeKind}) {problem}");

    static string Str(JsonNode node) =>
        node is JsonValue value && value.TryGetValue<string>(out var result) ? result : null;
}
