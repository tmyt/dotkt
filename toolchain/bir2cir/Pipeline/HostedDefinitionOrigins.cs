using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// This ledger belongs to one opted-in request. A relation starts at a producer's opaque
// identity and ends on the actual projected object, never on a spelling or emission slot.
sealed class HostedDefinitionOrigins(bool trackInlineBodies = false)
{
    readonly HashSet<BirInlineBodyUse> inlineBodyUses = trackInlineBodies ? [] : null;
    internal bool TracksInlineBodies => inlineBodyUses != null;
    internal IEnumerable<BirInlineBodyUse> InlineBodyUses =>
        inlineBodyUses.OrderBy(use => use.ProducerId, StringComparer.Ordinal)
            .ThenBy(use => use.ConsumerId, StringComparer.Ordinal);

    internal void RecordInlineBodyUse(string producer, BirGraphValue consumer)
    {
        if (producer == null || inlineBodyUses == null) return;
        var consumerId = consumer switch
        {
            BirFunctionDeclaration { HostedSourceOrigin: { Kind: BirDefinitionOriginKind.Declaration, OwnsBody: true } origin }
                => origin.SourceId,
            BirConstructor { DeclarationId.HasValue: true } constructor when constructors.Contains(constructor.DeclarationId.Value)
                => constructor.DeclarationId.Value,
            _ => null,
        };
        if (consumerId != null) inlineBodyUses.Add(new(producer, consumerId));
    }

    internal sealed record Callable(BirDefinitionOriginKind Kind, string SourceId, string CurrentId, bool OwnsBody = true,
        bool DirectSynchronous = false);

    internal static void Forward(BirFunctionDeclaration method)
    {
        if (method.HostedSourceOrigin is { } source)
            method.HostedSourceOrigin = source with { OwnsBody = false };
    }
    internal sealed class Splice(BirInputRegion source)
    {
        internal BirInputRegion Source { get; } = source;
    }

    readonly HashSet<string> methods = new(StringComparer.Ordinal);
    readonly HashSet<string> constructors = new(StringComparer.Ordinal);
    readonly HashSet<string> fields = new(StringComparer.Ordinal);
    readonly HashSet<string> types = new(StringComparer.Ordinal);
    readonly HashSet<string> sourceStorage = new(StringComparer.Ordinal);
    readonly Dictionary<BirFieldDeclaration, string> consumedStorage = new(ReferenceEqualityComparer.Instance);
    readonly HashSet<BirFieldDeclaration> singletonStorage = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<BirFunctionDeclaration, Callable> consumedMethods = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<string, Callable> callableOrigins = new(StringComparer.Ordinal);
    readonly Dictionary<object, List<BirDefinitionOrigin>> projected = new(ReferenceEqualityComparer.Instance);
    readonly List<BirDefinitionOrigin> literals = [];
    readonly List<Splice> attemptedSplices = [];
    readonly HashSet<BirInputRegion> unavailableInlineRegions = [];
    readonly Dictionary<object, IReadOnlyCollection<Splice>> projectedSplices = new(ReferenceEqualityComparer.Instance);

    readonly Dictionary<BirFileDeclaration, string> inputs = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<BirGraphValue, (string Key, string Role)> adapters = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<FieldDefinitionIdentity, string> inputCells = new();
    readonly Dictionary<BirGraphValue, (string Id, string Role)> cells = new(ReferenceEqualityComparer.Instance);

    // A registry entry can be copied during representation lowering. Keep
    // the exact storage identity established at the local binding boundary.
    internal void BindCells(IEnumerable<BirFileDeclaration> roots)
    {
        foreach (var root in roots)
            foreach (var cell in root.RefTypes.OrEmpty())
                if (cell.LocalFieldDefinition is { } storage && cell.SourceFieldId.OrDefault() is { } id)
                    inputCells.Add(storage, id);
    }

    internal void MaterializeCell(BirRefTypeDeclaration input, BirClassDefinition type,
        BirFieldDeclaration field, BirConstructor constructor)
    {
        if (input.LocalFieldDefinition is not { } storage || !inputCells.TryGetValue(storage, out var id)) return;
        cells.Add(type, (id, "type"));
        cells.Add(field, (id, "storage"));
        cells.Add(constructor, (id, "constructor"));
    }

    // Each compiler carrier schema owns one constructor. Bind it at the
    // catalog entry, before a delta needs to attach it to a new definition.
    internal void MaterializeCarrier(CompilerCarrier schema, CirConstructor constructor) =>
        projected.Add(constructor, [new(constructor, BirDefinitionOriginKind.CompilerCarrierConstructor,
            schema.Name, Array.Empty<string>())]);

    // The same template can be instantiated in different documents and by
    // separate caches. Only the creating cache knows the key and the roles.
    internal void MaterializeAdapter(BirFileDeclaration document, bool valueFlow, string key, BirClassDefinition type,
        BirFieldDeclaration storage, BirConstructor constructor, BirFunctionDeclaration invoke, BirFunctionDeclaration entry)
    {
        if (!inputs.TryGetValue(document, out var input)) return;
        var id = $"{input.Length}:{input}:{(valueFlow ? "flow" : "construction")}:{key}";
        adapters.Add(type, (id, "type"));
        adapters.Add(storage, (id, "storage"));
        adapters.Add(constructor, (id, "constructor"));
        adapters.Add(invoke, (id, "invoke"));
        if (entry != null) adapters.Add(entry, (id, "entry"));
    }

    internal void PhysicalInput(BirFileDeclaration root, string path) => inputs.Add(root, Path.GetFileName(path));

    internal void ReadInput(BirFileDeclaration root)
    {
        LexicalDeclarationIds.WalkBody(root, node => {
            switch (node)
            {
                case BirFunctionDeclaration { DeclarationId.HasValue: true } method:
                    var id = method.DeclarationId.Value;
                    methods.Add(id);
                    method.HostedSourceOrigin = new(BirDefinitionOriginKind.Declaration, id, id,
                        DirectSynchronous: HasDirectSynchronousBody(method));
                    break;
                case BirLocalFunction { Id.HasValue: true } local:
                    local.HostedSourceId = local.Id.Value;
                    break;
                case BirConstructor { DeclarationId.HasValue: true } constructor:
                    constructors.Add(constructor.DeclarationId.Value);
                    break;
                case BirFieldDeclaration field:
                    if (field.DeclarationId.OrDefault() is { } declarationId) fields.Add(declarationId);
                    if (field.ExecutableFieldId.OrDefault() is { } executableId) fields.Add(executableId);
                    if (field.SourceFieldId.OrDefault() is { } sourceId) sourceStorage.Add(sourceId);
                    break;
                case IBirTypeDeclaration { DefinitionKey.HasValue: true } type:
                    types.Add(type.DefinitionKey.Value);
                    break;
                case BirClosureDefinition closure:
                    var captures = closure.Fields.OrEmpty().Where(field => field.SourceFieldId.HasValue)
                        .Select(field => field.SourceFieldId.Value).ToArray();
                    if (captures.Length != 0) closure.HostedCaptureIds = Array.AsReadOnly(captures);
                    break;
            }
        });
    }

    static bool HasDirectSynchronousBody(BirFunctionDeclaration method)
    {
        if (!method.Body.HasValue || method.Generated.OrDefault() || method.CompilerSuppliedBody.OrDefault() ||
            method.SuspendRet.HasValue || method.Mods.OrDefault()?.Suspend.OrDefault() == true ||
            method.Mods.OrDefault()?.Inline.OrDefault() == true) return false;
        return method.Body.Value.All(statement => Direct((BirGraphValue)statement));

        static bool Direct(BirGraphValue node)
        {
            // Constructing a delegate does not transfer ownership of the
            // enclosing method's instructions to the delegate's target. Keep
            // checking the subtree, including any embedded synthetic class.
            if (node is BirLocalFunction or BirNewSuspendLambda or BirInlineLambda or IBirExecutablePayload)
                return false;
            bool direct = true;
            node.VisitChildren(child => { if (direct) direct = Direct(child); });
            return direct;
        }
    }

    internal void ConsumeFieldIdentity(BirFieldDeclaration field)
    {
        if (field.ObjectSingleton.OrDefault()) singletonStorage.Add(field);
        if (field.SourceFieldId.OrDefault() is { } id && sourceStorage.Contains(id)) consumedStorage.TryAdd(field, id);
    }

    internal void ConsumeMethodIdentity(BirFunctionDeclaration method, string id)
    {
        var origin = method.HostedSourceOrigin;
        if (origin?.CurrentId != id)
            origin = methods.Contains(id) ? new(BirDefinitionOriginKind.Declaration, id, id) : null;
        if (origin == null) return;
        consumedMethods[method] = origin;
        callableOrigins.TryAdd(id, origin);
    }

    internal static string SelectedSource(BirFunctionDeclaration method, string selectedId)
        => method?.HostedSourceOrigin is { Kind: BirDefinitionOriginKind.Declaration } origin
            && origin.CurrentId == selectedId ? origin.SourceId : null;

    internal Splice BeginSplice(BirInputRegion source)
    {
        var splice = new Splice(source);
        attemptedSplices.Add(splice);
        return splice;
    }

    internal void MaterializeInlineRegion(BirInputRegion region) => unavailableInlineRegions.Add(region);

    internal static IReadOnlyList<Splice> CombineSplices(IReadOnlyList<Splice> first,
        IReadOnlyList<Splice> second) => first == null ? second : second == null ? first
            : first.Concat(second).Distinct().ToArray();

    // BuildClosureClass supplies the actual invoke, constructor and descriptor/storage pairs;
    // a candidate which was discarded during admission will never reach CIR projection.
    internal static void MaterializeClosure(IReadOnlyList<string> captures, MethodDefinitionIdentity invoke, BirConstructor constructor,
        IReadOnlyList<(BirCaptureDescriptor Descriptor, BirFieldDeclaration Storage)> slots)
    {
        invoke.HostedClosureCaptures = captures;
        constructor.HostedClosureCaptures = captures;
        foreach (var (descriptor, storage) in slots)
            if (descriptor.SourceFieldId.OrDefault() is { } id && captures.Contains(id)
                && storage.LocalFieldDefinition is { } identity)
                identity.HostedClosureCapture = (id, captures);
    }

    internal void Project(BirGraphValue source, object definition, IReadOnlyCollection<Splice> inlineSplices = null)
    {
        void Add(BirDefinitionOriginKind kind, string id = null, IReadOnlyList<string> captures = null, string generatedRole = null,
            BirDefinitionOriginKind sourceKind = BirDefinitionOriginKind.Declaration, BirInputRegion region = null)
        {
            if (!projected.TryGetValue(definition, out var origins)) projected.Add(definition, origins = []);
            origins.Add(new(definition, kind, id, captures ?? Array.Empty<string>(), generatedRole, region, sourceKind));
        }

        if (inlineSplices != null) projectedSplices.Add(definition, inlineSplices);
        if (adapters.TryGetValue(source, out var template))
            Add(BirDefinitionOriginKind.DelegateAdapter, template.Key, generatedRole: template.Role);
        if (cells.TryGetValue(source, out var cell))
            Add(BirDefinitionOriginKind.SharedCell, cell.Id, generatedRole: cell.Role);

        switch (source)
        {
            case BirConstant { HostedInputRegion: { } literal }:
                literals.Add(new(definition, BirDefinitionOriginKind.Literal, null, Array.Empty<string>(), InputRegion: literal));
                break;
            case IBirTypeDeclaration type:
                if (type.DefinitionKey.OrDefault() is { } typeId && types.Contains(typeId))
                    Add(BirDefinitionOriginKind.Declaration, typeId);
                if (source.ClosureInvokeDefinition?.HostedClosureCaptures is { } typeCaptures)
                    Add(BirDefinitionOriginKind.ClosureType, captures: typeCaptures);
                if (source is BirClassDefinition { HostedInputRegion: { } carrier })
                    Add(BirDefinitionOriginKind.MaterializedClosureType, region: carrier);
                break;
            case BirFunctionDeclaration method:
                // Unlike the consumed declaration, the source body follows a
                // clone or move, even if that new definition has no stable role.
                if (method.HostedSourceOrigin is { OwnsBody: true } body)
                {
                    Add(BirDefinitionOriginKind.ExecutableBody, body.SourceId, sourceKind: body.Kind);
                    if (body.DirectSynchronous && inlineSplices is not { Count: > 0 } &&
                        method.HostedGeneratedOrigin == null && method.OverrideAdapterGroup == null &&
                        method.LocalMethodDefinition?.GeneratedFrom == null &&
                        method.LocalMethodDefinition?.HostedClosureCaptures == null &&
                        consumedMethods.GetValueOrDefault(method) == body)
                        Add(BirDefinitionOriginKind.DirectSynchronousBody, body.SourceId);
                }
                if (consumedMethods.TryGetValue(method, out var origin))
                    Add(origin.Kind, origin.SourceId);
                else if (method.DefinitionKey.OrDefault() is { } methodId && methods.Contains(methodId))
                    Add(BirDefinitionOriginKind.Declaration, methodId);
                if (method.OverrideAdapterGroup is KotlinOverrideSlotBridge.OverrideAdapterOrigin {
                        HostedDefinition: { } adapter })
                    Add(BirDefinitionOriginKind.GeneratedMethod, adapter.SourceId, generatedRole: adapter.Role);
                if (method.HostedGeneratedOrigin is { } generatedOrigin)
                    Add(BirDefinitionOriginKind.GeneratedMethod, generatedOrigin.SourceId, generatedRole: generatedOrigin.Role);
                if (method.LocalMethodDefinition is { } methodDefinition)
                {
                    if (methodDefinition.HostedClosureCaptures is { } methodCaptures)
                        Add(BirDefinitionOriginKind.ClosureInvoke, captures: methodCaptures);
                    if (methodDefinition.GeneratedFrom is { } generated)
                    {
                        var selected = callableOrigins.GetValueOrDefault(generated.Source);
                        if (selected != null || methods.Contains(generated.Source) || constructors.Contains(generated.Source)
                            || fields.Contains(generated.Source))
                            Add(BirDefinitionOriginKind.GeneratedMethod, selected?.SourceId ?? generated.Source,
                                generatedRole: generated.Role.ToString(), sourceKind: selected?.Kind ?? BirDefinitionOriginKind.Declaration);
                    }
                }
                break;
            case BirConstructor constructor:
                if (constructor.DefinitionKey.OrDefault() is { } constructorId && constructors.Contains(constructorId))
                    Add(BirDefinitionOriginKind.Declaration, constructorId);
                if (constructor.HostedClosureCaptures is { } constructorCaptures)
                    Add(BirDefinitionOriginKind.ClosureConstructor, captures: constructorCaptures);
                break;
            case BirFieldDeclaration field:
                if (singletonStorage.Contains(field)) Add(BirDefinitionOriginKind.ObjectSingleton);
                if (field.DefinitionKey.OrDefault() is { } fieldId && fields.Contains(fieldId))
                    Add(BirDefinitionOriginKind.Declaration, fieldId);
                if (consumedStorage.TryGetValue(field, out var sourceId) && field.DefinitionKey.OrDefault() != sourceId)
                    Add(BirDefinitionOriginKind.Declaration, sourceId);
                if (field.LocalFieldDefinition?.HostedClosureCapture is { } capture)
                    Add(BirDefinitionOriginKind.ClosureField, capture.Id, capture.All);
                break;
        }
    }

    internal void ReplaceDefinition<T>(T original, T replacement) where T : class
    {
        if (projected.Remove(original, out var origins))
            projected.Add(replacement, origins.Select(origin => origin with { Definition = replacement }).ToList());
        if (projectedSplices.Remove(original, out var splices))
            projectedSplices.Add(replacement, splices);
    }

    internal IReadOnlyList<BirDefinitionOrigin> Finish(IReadOnlyList<CirFile> files)
    {
        var result = new List<BirDefinitionOrigin>(literals);
        var emittedSplices = new HashSet<Splice>();
        var inline = new List<(object Definition, IReadOnlyCollection<Splice> Splices)>();
        void Add(object definition)
        {
            if (projected.Remove(definition, out var origins)) result.AddRange(origins);
            if (projectedSplices.Remove(definition, out var splices))
            {
                emittedSplices.UnionWith(splices);
                inline.Add((definition, splices));
            }
        }

        foreach (var file in files)
        {
            foreach (var method in file.Model.Methods) Add(method);
            foreach (var field in file.Model.Fields) Add(field);
            foreach (var type in file.Model.Types)
            {
                Add(type);
                foreach (var method in type.Methods.OrEmpty()) Add(method);
                foreach (var constructor in type.Ctors.OrEmpty()) Add(constructor);
                foreach (var field in type.Fields.OrEmpty()) Add(field);
            }
        }
        // Do not claim only a surviving copy of an inline region when another
        // known splice did not reach an emitted frame, or escaped as a value.
        foreach (var splice in attemptedSplices)
            if (!emittedSplices.Contains(splice)) unavailableInlineRegions.Add(splice.Source);
        foreach (var (definition, splices) in inline)
            foreach (var source in splices.Select(splice => splice.Source).Distinct())
                if (!unavailableInlineRegions.Contains(source))
                    result.Add(new(definition, BirDefinitionOriginKind.InlineRegion, null, Array.Empty<string>(), InputRegion: source));
        return result;
    }
}
