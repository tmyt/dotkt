extern alias BirBackend;

using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using DotKt.Cir;
using Body = BirBackend::DotKt.Bir.Lowering;

// Walk only the pieces the consumer can copy before it saves its own body.
// A selected method with ordinary IL is a leaf, not a new root for scanning.
internal sealed class StdlibExecutableOperations : IDisposable
{
    internal const string Method = "kotlin.body.method";
    internal const string Field = "kotlin.body.field";

    readonly MetadataReader metadata;
    readonly Guid module;
    readonly string producer;
    readonly Dictionary<string, int> tokens;
    readonly Dictionary<string, string> definitions;
    readonly IReadOnlyDictionary<int, MetadataAttributes.CarrierEnvelope> carriers;
    readonly BirBackend::ReferenceMetadataUniverse universe;
    readonly BirBackend::DefinitionImports imports;

    internal StdlibExecutableOperations(MetadataReader metadata, string reference, Guid module)
    {
        this.metadata = metadata;
        this.module = module;
        producer = metadata.GetString(metadata.GetAssemblyDefinition().Name);
        // Find consumed rows independently of the linker's map. Otherwise a
        // missing mapping would also remove the evidence of its selection.
        tokens = metadata.MethodDefinitions.Select(h => MetadataTokens.GetToken(h))
            .Concat(metadata.FieldDefinitions.Select(h => MetadataTokens.GetToken(h)))
            .ToDictionary(token => $"{module:N}:{token:X8}", StringComparer.Ordinal);
        definitions = this.tokens.Keys.ToDictionary(id => id, StringComparer.Ordinal);
        carriers = new MetadataAttributes(metadata).ReadExecutableCarrierTable();
        universe = new(BirBackend::DotKt.Toolchain.ManagedReferenceCatalog.Create([reference],
            "stdlib executable inventory", refStdlibAliasesRuntime: true));
        imports = new(new BirBackend::StdlibDefinitionScope(reference, module), new BirBackend::PublishedMemberResolver(universe));
    }

    public void Dispose() => universe.Dispose();

    internal IReadOnlyDictionary<int, string> Selections(IEnumerable<(int Token, bool Constructor, bool Defaults, string Reason)> roots)
    {
        var result = new Dictionary<int, string>();
        var selected = new HashSet<(int Token, int Slot, bool Inline)>();
        var inlines = new Dictionary<int, Body.BirInlinePayload>();
        foreach (var (token, constructor, defaults, reason) in roots)
        {
            var method = metadata.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.EntityHandle(token));
            foreach (var parameter in method.GetParameters())
                if (carriers.TryGetValue(MetadataTokens.GetToken(parameter), out var envelope))
                    ParameterDefault(token, envelope.ParameterIndex!.Value, reason);
            if (constructor) Adapter(token, reason);
            // MethodDef carriers on ordinary inline declarations supply the
            // callback body, which expands after stash. Open them only if
            // the frontend also advertises defaults to be copied before it.
            else if (defaults && Inline(token) is { } inline)
                for (var i = 0; i < inline.Params.OrEmpty().Length; i++) InlineDefault(token, i, reason);
        }
        return result;

        int SelectedMethod(string? id) => id != null && tokens.TryGetValue(id, out var row) && row >>> 24 == (int)TableIndex.MethodDef ? row : 0;

        Body.BirInlinePayload? Inline(int token)
        {
            if (inlines.TryGetValue(token, out var inline)) return inline;
            if (!carriers.TryGetValue(token, out var carrier)) return null;
            inline = BirBackend::ExecutableBirCodec.ReadInline(carrier.Unframe(), module, imports);
            BirBackend::OpaqueCarrierTypeBinding.BindImportedExecutablePayload(inline, producer, module, imports);
            inlines.Add(token, inline);
            return inline;
        }

        void InlineDefault(int token, int slot, string reason)
        {
            if (!selected.Add((token, slot, true)) || Inline(token)?.Params.OrEmpty().ElementAtOrDefault(slot) is not { } formal) return;
            if ((formal.Default.OrDefault() ?? BirBackend::DefaultBirCarrier.OfParameter(formal)) is Body.BirGraphValue expression)
                Copy(expression, $"{reason} → inline default {slot}");
        }

        void ParameterDefault(int token, int slot, string reason)
        {
            if (token == 0 || !selected.Add((token, slot, false))) return;
            var method = metadata.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.EntityHandle(token));
            foreach (var parameter in method.GetParameters())
                if (carriers.TryGetValue(MetadataTokens.GetToken(parameter), out var carrier) && carrier.ParameterIndex == slot)
                {
                    var path = $"{reason} → default {slot}";
                    Copy((Body.BirGraphValue)BirBackend::DefaultBirCarrier.Import(carrier.Unframe(), producer, path, module, imports), path);
                }
        }

        void Adapter(int token, string reason)
        {
            if (token == 0 || !selected.Add((token, -1, false)) || !carriers.TryGetValue(token, out var carrier)) return;
            var path = $"{reason} → constructor adapter";
            Copy(BirBackend::ConstructorAdapterCarrier.Import(carrier.Unframe(), producer, path, module, imports), path);
        }

        void Copy(Body.BirGraphValue source, string reason)
        {
            Walk(source);
            // Reuse the writer's typed fixup selection, not a scan of blob sizes
            // or BIR strings. The output is never emitted to any image.
            var bytes = new Body.BirOpaqueBytes();
            new Body.BirGraphMessagePack<Body.EmbeddedBirLeafLayout>(definitions, null,
                privateAdapter: source is Body.BirConstructorAdapterPayload).Publish(bytes, source.DeepClone());
            foreach (var id in bytes.TokenKeys.OrEmpty()) result.TryAdd(tokens[id], reason);

            void Walk(Body.BirGraphValue node)
            {
                switch (node)
                {
                    case Body.BirCallInline call when SelectedMethod(call.DeclarationId.OrDefault()) is var target && target != 0:
                        var arguments = call.Args.OrEmpty();
                        if (arguments.Any(argument => argument == null) && Inline(target) is { } nested)
                        {
                            var receiver = nested.Recv.OrDefault() == "extensionParam" ? 1 : 0;
                            var prepared = call.PreparedDefaults.OrEmpty();
                            for (var i = 0; i < arguments.Length; i++)
                                if (arguments[i] == null && prepared.ElementAtOrDefault(i) == null)
                                    InlineDefault(target, i + receiver, reason);
                        }
                        break;
                    case Body.BirCallEvaluation plan:
                        switch (plan.Expr.OrDefault())
                        {
                            case Body.BirNew call: Omitted(call.ConstructorDeclarationId.OrDefault(), call.Args.OrEmpty(), plan.Bindings.OrEmpty()); break;
                            case Body.BirCallStatic call: Omitted(call.DeclarationId.OrDefault(), call.Args.OrEmpty(), plan.Bindings.OrEmpty()); break;
                            case Body.BirCallInstance call: Omitted(call.DeclarationId.OrDefault(), call.Args.OrEmpty(), plan.Bindings.OrEmpty()); break;
                        }
                        break;
                    case Body.BirNew creation:
                        Adapter(SelectedMethod(creation.ConstructorDeclarationId.OrDefault()), reason);
                        break;
                    case Body.BirConstructor delegation:
                        var id = delegation.DelegationDeclarationId.OrDefault();
                        Omitted(id, delegation.BaseArgs.OrDefault() ?? delegation.ThisArgs.OrEmpty(), delegation.DelegationBindings.OrEmpty());
                        Adapter(SelectedMethod(id), reason);
                        break;
                    case Body.BirAttribute attribute when BirBackend::DefaultBirCarrier.IsDefault(attribute):
                        if (BirBackend::DefaultBirCarrier.Decode(attribute) is Body.BirGraphValue nestedDefault) Walk(nestedDefault);
                        return;
                }
                node.VisitChildren(Walk);
            }

            void Omitted(string? provider, Body.IBirExpression[] arguments, Body.BirCallBinding[] bindings)
            {
                for (var i = 0; i < arguments.Length; i++)
                    if (arguments[i] is Body.BirBindingReference read && bindings.FirstOrDefault(binding =>
                            binding.Id.OrDefault() == read.Id.OrDefault())?.Expr.OrDefault() is Body.BirDefaultArgument omitted)
                        ParameterDefault(SelectedMethod(omitted.DeclarationId.OrDefault() ?? provider), i, reason);
            }
        }
    }
}
