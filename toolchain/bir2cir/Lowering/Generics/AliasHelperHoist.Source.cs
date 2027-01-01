using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class AliasHelperHoist
{
    internal static BirFileDeclaration Apply(BirFileDeclaration root, ReferenceMetadataIndex refs,
        GenericRepresentationPolicy representations, AliasDeclarationTransitions transitions,
        Action<BirFunctionDeclaration> retireActual)
    {
        var original = root.Types.OrEmpty();
        RehomeGeneratedMethods(root, original, refs);
        var aliases = original.Where(type => IsAliasTypeDef(type.Name.OrDefault(), refs, out _))
            .Select(type => type.Name.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var type in original)
            if (type.Vis.OrDefault() == "private"
                && (aliases.Contains(type.NestedIn.OrDefault() ?? "") || aliases.Contains(type.SemanticOwner.OrDefault() ?? "")))
                type.Vis = "internal";
        var continuing = new List<IBirTypeDeclaration>();
        var replacements = new List<AliasDeclarationTransitions.Replacement>();
        foreach (var type in original)
        {
            if (!IsAliasTypeDef(type.Name.OrDefault(), refs, out var owner)) { continuing.Add(type); continue; }
            var host = BuildOwnershipHost(type, original);
            var helper = BuildHelper(type, owner, refs, representations);
            foreach (var method in type.Methods.OrEmpty()) retireActual(method);
            replacements.Add(new(type, host, helper));
            if (host != null) continuing.Add(host);
            if (helper != null) continuing.Add(helper);
        }
        var output = replacements.Count == 0 ? original : continuing.ToArray();
        if (replacements.Count != 0) root.Types = output;
        transitions.Record(root, original, output, replacements);
        return root;
    }

    internal static bool IsAliasTypeDef(string name, ReferenceMetadataIndex refs, out string fqn)
    {
        fqn = null;
        if (name == null || !refs.OwnsStdlibRuntimeDeclaration(name)) return false;
        var bare = ReferenceMetadataIndex.BareOwnerFqn(name);
        if (!refs.TryResolveClrOwner(new TypeNode.Fqn(name), out _, out _) && !IsNativeArrayOwner(bare)) return false;
        fqn = bare;
        return true;
    }

    static BirClassDefinition BuildOwnershipHost(IBirTypeDeclaration owner, IBirTypeDeclaration[] types)
    {
        // Physical nested children still need an enclosing TypeDef after the
        // alias implementation is replaced by a BCL type. Keep only that shell
        // and companion value storage, never the original implementation state.
        if (!owner.Name.HasValue) return null;
        var children = types.Where(type => type.NestedIn.OrDefault() == owner.Name.Value
            || type.SemanticOwner.OrDefault() == owner.Name.Value).ToArray();
        if (children.Length == 0) return null;
        var companions = children.Where(type => type.CompanionCarrier.HasValue)
            .Where(type => type.Name.HasValue).Select(type => type.Name.Value).ToHashSet(StringComparer.Ordinal);
        return new BirClassDefinition {
            Name = owner.Name, Kind = "class", Generated = true, Abstract = false,
            Vis = owner.Vis.HasValue ? owner.Vis : OptionalField<string>.Of("public"),
            Base = OptionalField<TypeNode>.Null, Interfaces = Array.Empty<TypeNode>(),
            Fields = owner.Fields.OrEmpty().Where(field => field.Static.OrDefault()
                && field.Type.OrDefault() is TypeNode.Fqn target && companions.Contains(target.Name)).ToArray(),
            Ctors = Array.Empty<BirConstructor>(), Methods = Array.Empty<BirFunctionDeclaration>(),
            Properties = Array.Empty<BirPropertyDeclaration>(), TypeParams = owner.TypeParams,
            CapturedTypeParams = owner.CapturedTypeParams, NestedIn = owner.NestedIn, SemanticOwner = owner.SemanticOwner,
        };
    }

    static BirClassDefinition BuildHelper(IBirTypeDeclaration declaration, string owner,
        ReferenceMetadataIndex refs, GenericRepresentationPolicy representations)
    {
        // Reference metadata can report alias-interface default members as
        // concrete rule-3 candidates. Only an alias class owns these helpers.
        if (declaration.Kind.OrDefault() != "class") return null;
        var frame = NullableRepresentationViews.TypeFacts((BirGraphValue)declaration)?.NullableFrame
            ?? new NullableRepresentationFrame(declaration.TypeParams.OrEmpty().Length, Array.Empty<int>());
        TypeNode receiver = null;
        var methods = new List<BirFunctionDeclaration>();
        foreach (var method in declaration.Methods.OrEmpty())
        {
            if (HasReceiverBody(declaration, owner, method)
                && refs.IsRule3Declaration(method.DeclarationId.OrDefault(), new TypeNode.Fqn(declaration.Name.Value)))
                methods.Add(HoistMethod(method, declaration.TypeParams.OrDefault(),
                    receiver ??= ReceiverType(declaration.Name.Value, frame, representations)));
        }
        if (methods.Count == 0) return null;
        var host = ReferenceMetadataIndex.HelperTypeName(owner);
        MovePrivateBodies(declaration, methods, host);
        return new BirClassDefinition { Name = host, Kind = "class",
            Generated = true, Abstract = false, Vis = "public", Base = OptionalField<TypeNode>.Null,
            Interfaces = Array.Empty<TypeNode>(), Fields = Array.Empty<BirFieldDeclaration>(),
            Ctors = Array.Empty<BirConstructor>(), Methods = methods.ToArray() };
    }

    // Rule-3 entries move off the alias. Their implementation-only chain
    // already has an explicit receiver and its own method frame. Move only
    // bodies reached by a selected local definition; never rebind them as
    // members of the CLR type replacing the alias.
    static void MovePrivateBodies(IBirTypeDeclaration source, List<BirFunctionDeclaration> methods, string host)
    {
        var bodies = source.Methods.OrEmpty().Where(NullableRepresentationViews.IsPrivateBodyEntry)
            .ToDictionary(RuntimeMethodDefinitions.IdentityOf);
        if (bodies.Count == 0) return;
        var moved = new Dictionary<MethodDefinitionIdentity, BirFunctionDeclaration>();
        for (var i = 0; i < methods.Count; ++i)
            VisitLive(methods[i], node => {
                if (node is not BirCallStatic { LocalMethodDefinition: { } target } call
                    || !bodies.TryGetValue(target, out var body)) return;
                if (!moved.TryGetValue(target, out var physical))
                {
                    physical = RuntimeMethodDefinitions.CloneForNewDefinitions(body);
                    physical.DeclarationId = DeclarationIdentity(body.DeclarationId.Value);
                    physical.LocalBodyEntry = body.LocalBodyEntry.Value with { Id = physical.DeclarationId.Value };
                    moved.Add(target, physical);
                    methods.Add(physical);
                }
                call.Target = call.Target.Relocated(new TypeNode.Fqn(host)).WithDeclarationId(physical.DeclarationId);
                call.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(physical);
            });
    }

    // The source declaration supplies the receiver obligation while building
    // the reference image. Runtime hoisting also checks its selected row.
    internal static bool HasSourceReceiver(IBirTypeDeclaration declaration, string owner, BirFunctionDeclaration method) =>
        method.DeclarationId.HasValue && !method.Abstract.OrDefault() && !method.FakeOverride.OrDefault()
        && !method.Attrs.OrEmpty().Any(attribute => attribute.Attr.OrDefault() is TypeNode.Fqn {
            Name: "kotlin.clr.ClrIntrinsic" or "kotlin.clr.ClrProperty" or "kotlin.clr.ClrConv",
        }) && HasReceiverBody(declaration, owner, method);

    static bool HasReceiverBody(IBirTypeDeclaration declaration, string owner, BirFunctionDeclaration method)
    {
        if (!method.Name.HasValue || method.Static.OrDefault() || !method.Body.HasValue) return false;
        // An accessor reading erased backing state cannot become a static
        // helper on the native representation.
        if (KotlinPropertyAccessors.TryIdentity(method, out _, out _)
            && method.Body.Value.Any(statement => BodyReadsBackingField((BirGraphValue)statement))) return false;
        var objectSlot = method.ObjectOverride.OrDefault();
        // Neither inline value nor native-array object slots use this helper ABI.
        return !UsesNativeArrayObjectSlot(owner, objectSlot)
            && !(declaration.Mods.OrDefault()?.Value.OrDefault() == true && objectSlot);
    }

    static BirFunctionDeclaration HoistMethod(BirFunctionDeclaration source, BirTypeParameter[] ownerParameters,
        TypeNode receiver)
    {
        var ownerArity = ownerParameters?.Length ?? 0;
        TypeNode Rebind(TypeNode type) => RebindRule3Type(type, ownerArity);
        var method = ExecutableLocalBindings.Instantiate(source);
        StaticBodyLift.RewriteLexicalTypes(method, Rebind);
        var parameters = ownerParameters?.Select(parameter => (BirTypeParameter)parameter.DeepClone()).ToArray();
        if (parameters != null) foreach (var parameter in parameters) StaticBodyLift.RewriteLexicalTypes(parameter, Rebind);
        var all = (parameters ?? Array.Empty<BirTypeParameter>()).Concat(method.TypeParams.OrEmpty()).ToArray();
        var self = new BirParameter { Name = "__self", Type = Rebind(receiver) };
        var result = new BirFunctionDeclaration { Name = method.Name, Static = true, Override = false,
            Virtual = false, Abstract = false, Vis = "public",
            Params = new[] { self }
                .Concat(method.Params.OrEmpty()).ToArray(),
            Ret = method.Ret.IsPresent ? method.Ret : OptionalField<TypeNode>.Null,
            Body = method.Body };
        if (all.Length != 0) result.TypeParams = all;
        foreach (var statement in result.Body.OrEmpty()) StaticBodyLift.RewriteThis((BirGraphValue)statement, self);
        if (source.DeclarationId.HasValue)
        {
            result.DeclarationId = DeclarationIdentity(source.DeclarationId.Value);
            result.DeclarationSourceName = source.DeclarationSourceName.HasValue ? source.DeclarationSourceName
                : throw new InvalidOperationException($"Hoisted declaration '{source.DeclarationId.Value}' has no preserved source name");
            result.Generated = true;
            // This method is a static implementation with its own selected
            // identity, not the virtual CLR slot of the original receiver.
            result.IndependentAliasSlot = true;
        }
        return result;
    }

    static bool BodyReadsBackingField(BirGraphValue root)
    {
        if (root is IBirExecutablePayload) return false;
        var found = root is BirFieldGet or BirFieldSetExpression or BirStaticFieldGet or BirStaticFieldSet;
        root.VisitChildren(child => { if (!found) found = BodyReadsBackingField(child); });
        return found;
    }

    static void RehomeGeneratedMethods(BirFileDeclaration root, IBirTypeDeclaration[] types, ReferenceMetadataIndex refs)
    {
        if (!root.Methods.HasValue || !root.FileClass.HasValue) return;
        var aliases = types.Where(type => IsAliasTypeDef(type.Name.OrDefault(), refs, out _))
            .Select(type => type.Name.Value).ToHashSet(StringComparer.Ordinal);
        foreach (var method in root.Methods.Value)
        {
            if (!method.Name.HasValue || !method.SemanticOwner.HasValue || !aliases.Contains(method.SemanticOwner.Value)) continue;
            var owner = method.SemanticOwner.Value;
            var identity = method.DeclarationId.OrDefault()
                ?? throw new InvalidOperationException($"generated alias helper '{owner}.{method.Name.Value}' has no source declaration identity");
            var frame = GeneratedMethodFrame(root, method, identity);
            StaticBodyLift.RewriteLexicalTypes(method, type => RemapTypeVariables(type, frame));
            method.SemanticOwner = root.FileClass;
            VisitLive(method, node => {
                if (node is BirNewClosure closure && closure.SynthClass.OrDefault() is { } ingredients
                    && ingredients.SemanticOwner.OrDefault() == owner) ingredients.SemanticOwner = root.FileClass;
                if (node is BirNewSam sam && sam.SynthClass.OrDefault() is { } implementation
                    && implementation.SemanticOwner.OrDefault() == owner) implementation.SemanticOwner = root.FileClass;
            });
            VisitLive(root, node => {
                switch (node)
                {
                    case BirNewDelegate edge when SelectsLocalLift(edge, edge.CalleeOwner, edge.MemberRef, identity):
                        edge.CalleeOwner = new TypeNode.Fqn(root.FileClass.Value); break;
                    case BirCallStatic edge when SelectsLocalLift(edge, edge.CalleeOwner, edge.MemberRef, identity):
                        edge.Target = edge.Target.WithCalleeOwner(new TypeNode.Fqn(root.FileClass.Value)); break;
                    case BirNewBoundDelegate edge when SelectsLocalLift(edge, edge.CalleeOwner, edge.MemberRef, identity):
                        edge.CalleeOwner = new TypeNode.Fqn(root.FileClass.Value); break;
                }
            });
        }
    }

    static bool SelectsLocalLift(BirGraphValue edge, OptionalField<TypeNode> calleeOwner,
        OptionalField<BirMemberReference> linkedTarget, string identity) =>
        !linkedTarget.HasValue && edge.DeclarationIdentityFact.OrDefault() == identity
        && calleeOwner.OrDefault() is TypeNode.Fqn { DeclarationAssembly: null, ProducerRelative: not true };

    static Dictionary<(string Scope, int Index), int> GeneratedMethodFrame(BirFileDeclaration root,
        BirFunctionDeclaration method, string identity)
    {
        var arity = method.TypeParams.OrEmpty().Length;
        if (arity == 0) return new();
        Dictionary<(string Scope, int Index), int> result = null;
        VisitLive(root, node => {
            if (node is not BirNewDelegate edge || !SelectsLocalLift(edge, edge.CalleeOwner, edge.MemberRef, identity)
                || !edge.TypeArgs.HasValue || edge.TypeArgs.Value.Length != arity) return;
            var candidate = new Dictionary<(string Scope, int Index), int>();
            for (var index = 0; index < arity; index++)
            {
                if (edge.TypeArgs.Value[index] is not TypeNode.Tv variable) return;
                candidate[(variable.Scope, variable.I)] = index;
            }
            if (candidate.Count != arity) throw new InvalidOperationException(
                $"generated alias helper '{identity}' does not carry a one-to-one lexical generic frame");
            if (result != null && !result.OrderBy(pair => pair.Key).SequenceEqual(candidate.OrderBy(pair => pair.Key)))
                throw new InvalidOperationException($"generated alias helper '{identity}' carries inconsistent lexical generic frames");
            result = candidate;
        });
        return result ?? throw new InvalidOperationException($"generated alias helper '{identity}' has no newDelegate edge defining its generic frame");
    }

    static void VisitLive(BirGraphValue root, Action<BirGraphValue> visit)
    {
        if (root is IBirExecutablePayload) return;
        visit(root);
        root.VisitChildren(child => VisitLive(child, visit));
    }
}
