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

    internal void Index(IReadOnlyList<BirFileDeclaration> roots, bool trace = false)
    {
        if (trace) tracedSources = new(StringComparer.Ordinal);
        Capture(roots, (method, payload) => {
            if (!payload.DeclarationId.HasValue) return;
            var id = payload.DeclarationId.Value;
            if (!identities.TryAdd(id, payload))
                throw new InvalidOperationException($"duplicate inline declaration identity '{id}'");
            if ((method.InlineImplementation?.Method ?? method).HostedSourceOrigin is
                { Kind: BirDefinitionOriginKind.Declaration, OwnsBody: true } origin)
                tracedSources?.Add(id, origin.SourceId);
        });
    }

    internal void Publish(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex references = null)
    {
        var helpers = new SourceHelperBinder(roots, references);
        var lifts = Capture(roots, (method, outgoing) => {
            LocalRuntimeStaticCalls.PublishReferences(outgoing, helpers);
            LocalFieldDefinitions.PublishCaptures(outgoing);
            MaterializedBirPayload.HideSourceSpans(outgoing);
            DeclarationSelectionCustody.Publish(outgoing, $"inline payload of {outgoing.Fqn.Value}");
            method.InlineBir = ExecutableBirCodec.EncodeInline(outgoing);
        });
        foreach (var lift in lifts) lift.PayloadLift = default;
    }

    static IEnumerable<BirFunctionDeclaration> Capture(IReadOnlyList<BirFileDeclaration> roots, Action<BirFunctionDeclaration, BirInlinePayload> consume)
    {
        var generated = PayloadLifts(roots);
        foreach (var root in roots)
        {
            var fileClass = root.FileClass.OrDefault();
            if (fileClass != null)
                foreach (var method in root.Methods.OrEmpty()) StashMethod(fileClass, method, fileClass, generated, consume);
            foreach (var type in root.Types.OrEmpty())
            {
                if (!type.Name.HasValue) continue;
                var owner = type.Name.Value;
                foreach (var method in type.Methods.OrEmpty()) StashMethod(owner, method, fileClass, generated, consume);
            }
        }
        return generated.Values;
    }

    static void StashMethod(string owner, BirFunctionDeclaration method, string fileClass,
        IReadOnlyDictionary<string, BirFunctionDeclaration> generated, Action<BirFunctionDeclaration, BirInlinePayload> consume)
    {
        if (method.Mods.OrDefault()?.Inline.OrDefault() != true || !method.Name.HasValue || !method.Body.HasValue) return;
        // The selected MethodDef remains the owner of the inline body. A
        // private storage relay is not callable from the consuming assembly.
        var implementation = method.InlineImplementation?.Method ?? method;
        var parameters = implementation.Params.OrEmpty();
        var liftedReceiver = method.InlineImplementation.HasValue && !method.Static.OrDefault()
            && implementation.LocalBodyEntry?.CapturedOwnerStart != null;
        // The implementation supplies storage, but the selected declaration
        // owns the extension receiver role, even when its body was lifted.
        var extension = method.Params.OrEmpty().FirstOrDefault()?.Mods.OrDefault()?.ExtensionReceiver.OrDefault() == true;
        var isStatic = method.Static.OrDefault();
        var receiver = liftedReceiver ? parameters[0].Binding : default;
        if (method.InlineImplementation.HasValue)
        {
            // The helper owns the executable bindings, but defaults still
            // belong to the source declaration, not the private relay.
            var declared = method.Params.OrEmpty();
            parameters = parameters.Skip(liftedReceiver ? 1 : 0).Select((p, i) => p with {
                Default = declared[i].Default, Attrs = declared[i].Attrs,
            }).ToArray();
        }
        var role = InlinePayloadSelection.ReceiverRole(extension, isStatic);
        var name = method.Name.Value;
        var payload = (BirInlinePayload)new BirInlinePayload {
            Fqn = owner + "." + name, Owner = owner, FileClass = OptionalField<string>.Of(fileClass),
            Recv = role, Static = isStatic,
            TypeParams = implementation.TypeParams.OrEmpty(), Params = parameters, CapturedDispatch = receiver,
            ExpansionFrame = method.InlineImplementation is { } liftedBody ? OptionalField<NullableRepresentationFrame>.Of(liftedBody.Frame) : default,
            Ret = implementation.Ret.HasValue ? implementation.Ret : OptionalField<TypeNode>.Null,
            Body = implementation.Body.Value,
            DeclarationId = method.DeclarationId.HasValue ? method.DeclarationId : default,
        }.DeepClone();
        var lifted = new List<BirFunctionDeclaration>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var statement in payload.Body.Value) CollectLifted((BirGraphValue)statement, generated, seen, lifted);
        payload.Lifted = lifted.ToArray();
        DeclarationSignatureIdentity.RemoveCapturedFacts(payload);

        consume(method, payload);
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
