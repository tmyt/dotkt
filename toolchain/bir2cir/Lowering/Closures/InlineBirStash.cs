using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Capture representation-selected executable BIR before per-file lowering.
// The local index retains producer source positions; the outgoing opaque DLL
// carrier hides those positions without changing the live method body.
static class InlineBirStash
{
    internal static InlineBirIndex Current { get; private set; } = new();
    public static void Reset() => Current = new();
    public static void Stash(IReadOnlyList<BirFileDeclaration> roots, bool trace = false) => Current.Stash(roots, trace);
}

// This is the executable publication authority. The earlier TypedInlineBirIndex
// is an independent analysis snapshot and neither publishes nor replaces it.
sealed class InlineBirIndex
{
    readonly Dictionary<string, BirInlinePayload> identities = new(StringComparer.Ordinal);
    Dictionary<string, string> tracedSources;

    // Selection reads these frozen snapshots. Only the selected payload is
    // materialized into an independently owned graph at the execution boundary.
    internal BirInlinePayload Declaration(string id) => id == null ? null : identities.GetValueOrDefault(id);
    internal string TracedSource(string id) => tracedSources?.GetValueOrDefault(id);

    internal static Dictionary<string, BirFunctionDeclaration> PayloadLifts(IReadOnlyList<BirFileDeclaration> roots)
    {
        var generated = new Dictionary<string, BirFunctionDeclaration>(StringComparer.Ordinal);
        // Generic-static placement can move a lift into a type in another file.
        // Capture the current module inventory before publishing any of its bodies.
        foreach (var root in roots)
            foreach (var method in root.Methods.OrEmpty().Concat(root.Types.OrEmpty().SelectMany(type => type.Methods.OrEmpty())))
                if (method.PayloadLift.OrDefault() && (method.DeclarationId.OrDefault() is not string id
                    || !generated.TryAdd(id, method)))
                    throw new InvalidOperationException("missing or duplicate executable payload lift identity");
        return generated;
    }

    internal void Stash(IReadOnlyList<BirFileDeclaration> roots, bool trace = false)
    {
        if (trace) tracedSources = new(StringComparer.Ordinal);
        var generated = PayloadLifts(roots);
        foreach (var root in roots)
        {
            var fileClass = root.FileClass.OrDefault();
            if (fileClass != null)
                foreach (var method in root.Methods.OrEmpty()) StashMethod(fileClass, method, fileClass, generated);
            foreach (var type in root.Types.OrEmpty())
            {
                if (!type.Name.HasValue) continue;
                var owner = type.Name.Value;
                foreach (var method in type.Methods.OrEmpty()) StashMethod(owner, method, fileClass, generated);
            }
        }
        // Inline publication consumes the source-only eligibility fact. A copied payload
        // carries the selected declarations explicitly, so its membership no longer uses it.
        foreach (var method in generated.Values) method.PayloadLift = default;
    }

    void StashMethod(string owner, BirFunctionDeclaration method, string fileClass,
        IReadOnlyDictionary<string, BirFunctionDeclaration> generated)
    {
        if (method.Mods.OrDefault()?.Inline.OrDefault() != true || !method.Name.HasValue || !method.Body.HasValue) return;
        // The selected MethodDef remains the owner of the inline body. A
        // private storage relay is not callable from the consuming assembly.
        var implementation = method.InlineImplementation ?? method;
        var parameters = implementation.Params.OrEmpty();
        var extension = parameters.Length != 0 && parameters[0].Mods.OrDefault()?.ExtensionReceiver.OrDefault() == true;
        var isStatic = method.Static.OrDefault();
        var role = InlinePayloadSelection.ReceiverRole(extension, isStatic);
        var name = method.Name.Value;
        var payload = (BirInlinePayload)new BirInlinePayload {
            V = 1, Fqn = owner + "." + name, Owner = owner, FileClass = OptionalField<string>.Of(fileClass),
            Recv = role, Static = isStatic,
            TypeParams = implementation.TypeParams.OrEmpty(), Params = parameters,
            ExpansionFrame = method.InlineImplementation == null ? default : implementation.NullableRepresentationFrame,
            Ret = implementation.Ret.HasValue ? implementation.Ret : OptionalField<TypeNode>.Null,
            Body = implementation.Body.Value,
            DeclarationId = method.DeclarationId.HasValue ? method.DeclarationId : default,
        }.DeepClone();
        var lifted = new List<BirFunctionDeclaration>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var statement in payload.Body.Value) CollectLifted((BirGraphValue)statement, generated, seen, lifted);
        payload.Lifted = lifted.ToArray();
        DeclarationSignatureIdentity.RemoveCapturedFacts(payload);

        if (payload.DeclarationId.HasValue && !identities.TryAdd(payload.DeclarationId.Value, payload))
            throw new InvalidOperationException($"duplicate inline declaration identity '{payload.DeclarationId.Value}'");
        if (payload.DeclarationId.HasValue && implementation.HostedSourceOrigin is
            { Kind: BirDefinitionOriginKind.Declaration, OwnsBody: true } origin)
            tracedSources?.Add(payload.DeclarationId.Value, origin.SourceId);
        var outgoing = (BirInlinePayload)payload.DeepClone();
        LocalRuntimeStaticCalls.PublishReferences(outgoing);
        MaterializedBirPayload.HideSourceSpans(outgoing);
        DeclarationSelectionCustody.Publish(outgoing, $"inline payload of {owner}.{name}");
        method.InlineBir = ExecutableBirCodec.EncodeInline(ExecutableBirCodec.Codec, outgoing);
    }

    static void CollectLifted(BirGraphValue root,
        IReadOnlyDictionary<string, BirFunctionDeclaration> generated, HashSet<string> seen,
        List<BirFunctionDeclaration> into)
    {
        LexicalDeclarationIds.WalkBody(root, node => {
            if (LexicalDeclarationIds.LocalLiftTarget(node) is not string id
                || !generated.TryGetValue(id, out var declaration) || !seen.Add(id)) return;
            into.Add((BirFunctionDeclaration)declaration.DeepClone() with { PayloadLift = default });
            CollectLifted(declaration, generated, seen, into);
        });
    }
}
