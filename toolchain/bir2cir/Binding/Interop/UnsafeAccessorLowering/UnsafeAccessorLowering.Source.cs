using System.Collections.Immutable;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class UnsafeAccessorLowering
{
    sealed class SourceHost
    {
        internal readonly BirFileDeclaration File;
        internal readonly IBirTypeDeclaration Type;
        internal readonly string Name;
        internal SourceHost(BirFileDeclaration file, IBirTypeDeclaration type, string name)
        {
            File = file; Type = type; Name = name;
            if (type == null) { if (!file.Methods.HasValue) file.Methods = Array.Empty<BirFunctionDeclaration>(); }
            else if (!type.Methods.HasValue) type.Methods = Array.Empty<BirFunctionDeclaration>();
        }
        internal string NestedIn => Type?.NestedIn.OrDefault();
        internal BirFunctionDeclaration[] Methods => Type == null ? File.Methods.OrEmpty() : Type.Methods.OrEmpty();
        internal BirConstructor[] Constructors => Type?.Ctors.OrEmpty() ?? Array.Empty<BirConstructor>();
        internal BirFieldDeclaration[] Fields => Type == null ? File.Fields.OrEmpty() : Type.Fields.OrEmpty();
        internal BirFunctionDeclaration[] LookupMethods;
        internal BirFieldDeclaration[] LookupFields;
        internal SourceHost[] Occurrences;
        internal void Append(BirFunctionDeclaration method, SuspendColdLowering.SourceDeclarationTransitions transitions)
        {
            if (Type == null) File.Methods = Methods.Append(method).ToArray();
            else Type.Methods = Methods.Append(method).ToArray();
            transitions?.PublishMethods(File, Type, new[] { method });
        }
    }

    sealed record SourceAccessor(string EntryName, string HolderName, TypeNode[] Signature,
        int OwnerTypeParamCount, int MethodTypeParamCount, string Identity = null);

    sealed partial class SourceAccessContext
    {
        internal readonly Dictionary<string, SourceHost> Hosts;
        internal readonly ReferenceMetadataIndex References;
        internal readonly ModuleNames Names;
        internal readonly InnerApplicationOrder SourceOrder;
        internal readonly IReadOnlyDictionary<string, SupertypeGraph.Def> Hierarchy;
        internal readonly SuspendColdLowering.SourceDeclarationTransitions Transitions;
        internal readonly ILookup<string, FBoundStarProjectionErasure.PrivateAccessSlot> PrivateCarrierSlots;
        internal readonly Dictionary<(string Shape, MethodDefinitionIdentity LocalTarget), SourceAccessor> Accessors = new();
        internal readonly Dictionary<(MethodDefinitionIdentity Target, bool Virtual), BirFunctionDeclaration> MethodRelays = new();
        internal readonly Dictionary<FieldDefinitionIdentity, BirFunctionDeclaration> FieldRelays = new();
        internal readonly Dictionary<BirConstructor, BirFunctionDeclaration> ConstructorRelays =
            new(ReferenceEqualityComparer.Instance);
        internal readonly Dictionary<(string Shape, MethodDefinitionIdentity LocalTarget), BirFunctionDeclaration> SuperForwarders = new();
        internal readonly List<string> Holders = new();
        readonly FamilyAccessPolicy<SourceHost> _family;
        readonly Func<BirGraphValue, IReadOnlyDictionary<BirLocalBinding, TypeNode>, TypeNode> _physicalType;

        internal SourceAccessContext(IReadOnlyList<BirFileDeclaration> roots, Dictionary<string, SourceHost> hosts,
            ReferenceMetadataIndex refs, SuspendColdLowering.SourceDeclarationTransitions transitions, ModuleNames names,
            bool sourceFrames = false, IEnumerable<FBoundStarProjectionErasure.PrivateAccessSlot> privateSlots = null)
        {
            Hosts = hosts; References = refs; Transitions = transitions; Names = names;
            PrivateCarrierSlots = privateSlots?.ToLookup(slot => slot.Carrier, StringComparer.Ordinal);
            if (sourceFrames) SourceOrder = new(roots, refs);
            _physicalType = TypedPhysicalValueCoercion.ResultTypeOracle(roots);
            Hierarchy = SupertypeGraph.CollectSource(roots);
            _family = new(hosts, Hierarchy, refs, h => h.Name, h => h.NestedIn,
                h => h.Type?.Vis.OrDefault(), SourceSelfType,
                (caller, target) => SourcePrivateAccess(caller, target, hosts));
        }
        internal bool Allows(SourceHost caller, IBirExpression receiver, TypeNode.Fqn owner, string visibility,
            bool isStatic, IReadOnlyDictionary<BirLocalBinding, TypeNode> scope, IEnumerable<TypeNode> signature)
        {
            if (visibility != "protected" || isStatic || receiver == null) return false;
            return _family.Allows(caller, receiver is BirThis ? SourceSelfType(caller)
                : SignatureValueTypes.Receiver(_physicalType((BirGraphValue)receiver, scope)),
                owner, visibility, isStatic, true, signature);
        }

        // A selected Kotlin declaration can be accessible to the source caller even when its CLR TypeDef is not.
        // Native projection has its own accessibility contract; do not grant it Kotlin friend access here.
        internal bool NeedsReferencedTypeAccess(SourceHost caller, TypeNode.Fqn owner) =>
            owner.DeclarationAssembly != null && References?.FindSelectedType(owner) is { } declaration
            && NeedsReferencedTypeAccess(caller, declaration);

        internal bool NeedsReferencedTypeAccess(SourceHost caller, Type declaration) =>
            !_family.AllowsReferencedType(caller, declaration)
            && References.DescribeTypeDef(declaration) is { KotlinAbi: true, ClrAlias: null }
            && !(References.GrantsInternals(declaration.Assembly) && _family.AllowsReferencedType(caller, declaration, friend: true));
    }

    // Returns the holder types this module synthesized. They are local declarations: a reference built by this
    // compiler may declare a holder of the same name, which the unscoped spelling must not select.
    internal static IReadOnlyList<string> ApplyAll(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs,
        SuspendColdLowering.SourceDeclarationTransitions transitions, ModuleNames names,
        IEnumerable<FBoundStarProjectionErasure.PrivateAccessSlot> privateSlots = null)
    {
        ArgumentNullException.ThrowIfNull(transitions);
        var callers = CollectSourceHosts(roots, out var hosts);
        if (hosts.Count == 0) return [];
        var context = new SourceAccessContext(roots, hosts, refs, transitions, names, privateSlots: privateSlots);
        RewriteSourceHosts(callers, context);
        return context.Holders;
    }

    static List<SourceHost> CollectSourceHosts(IReadOnlyList<BirFileDeclaration> roots, out Dictionary<string, SourceHost> hosts)
    {
        var callers = new List<SourceHost>();
        foreach (var file in roots)
        {
            if (file.FileClass.HasValue) callers.Add(new(file, null, file.FileClass.Value));
            foreach (var type in file.Types.OrEmpty())
                if (type.Name.HasValue) callers.Add(new(file, type, type.Name.Value));
        }
        // Duplicate physical hosts share lookup snapshots, but executable inputs
        // and appends retain their exact occurrence. Lookup is first-host-wins.
        hosts = callers.GroupBy(h => h.Name, StringComparer.Ordinal).ToDictionary(g => g.Key, g => {
            var occurrences = g.ToArray();
            var methods = occurrences.SelectMany(h => h.Methods).ToArray();
            var fields = occurrences.SelectMany(h => h.Fields).ToArray();
            foreach (var occurrence in occurrences)
            { occurrence.LookupMethods = methods; occurrence.LookupFields = fields; occurrence.Occurrences = occurrences; }
            return occurrences[0];
        }, StringComparer.Ordinal);
        return callers;
    }

    static void RewriteSourceHosts(List<SourceHost> callers, SourceAccessContext context)
    {
        foreach (var caller in callers)
        {
            // Unlike a call to an inaccessible owner, an inheritance edge cannot use an accessor.
            if (caller.Type is { } declaration)
            {
                context.CheckSupertype(caller, declaration.Base.OrDefault());
                foreach (var edge in declaration.Interfaces.OrEmpty()) context.CheckSupertype(caller, edge);
            }
            foreach (var method in caller.Methods.ToArray())
                if (method.Body.HasValue) RewriteSourceSequence(method.Body.Value, SourceScope(method), caller, context);
            foreach (var ctor in caller.Constructors)
            {
                var scope = SourceScope(ctor);
                // Delegation operands can read locals authored by preStmts;
                // carry that scope through both delegation and the body.
                if (ctor.PreStmts.HasValue) scope = RewriteSourceSequence(ctor.PreStmts.Value, scope, caller, context);
                RewriteSourceExpressions(ctor.BaseArgs.OrEmpty(), scope, caller, context);
                RewriteSourceExpressions(ctor.ThisArgs.OrEmpty(), scope, caller, context);
                if (ctor.Body.HasValue) RewriteSourceSequence(ctor.Body.Value, scope, caller, context);
            }
            foreach (var field in caller.Fields)
                if (field.Init.HasValue) field.Init = OptionalField<IBirExpression>.Of((IBirExpression)
                    RewriteSource((BirGraphValue)field.Init.Value, EmptySourceScope(), caller, context));
        }
    }

    static ImmutableDictionary<BirLocalBinding, TypeNode> EmptySourceScope()
        => ImmutableDictionary<BirLocalBinding, TypeNode>.Empty;
    static ImmutableDictionary<BirLocalBinding, TypeNode> SourceScope(BirGraphValue declaration)
    {
        var scope = EmptySourceScope();
        declaration.VisitSourceParameterBindings((binding, type) => scope = scope.SetItem(binding, type));
        return scope;
    }
    static ImmutableDictionary<BirLocalBinding, TypeNode> RewriteSourceSequence(IBirStatement[] statements,
        ImmutableDictionary<BirLocalBinding, TypeNode> scope, SourceHost caller, SourceAccessContext context)
    {
        foreach (ref var statement in statements.AsSpan())
        {
            statement = (IBirStatement)RewriteSource((BirGraphValue)statement, scope, caller, context);
            if (statement is BirVariable { Binding.HasValue: true, Type.HasValue: true } variable)
                scope = scope.SetItem(variable.Binding.Value, variable.Type.Value);
        }
        return scope;
    }
    static void RewriteSourceExpressions(IBirExpression[] values, ImmutableDictionary<BirLocalBinding, TypeNode> scope,
        SourceHost caller, SourceAccessContext context)
    {
        for (var index = 0; index < values.Length; index++)
            values[index] = (IBirExpression)RewriteSource((BirGraphValue)values[index], scope, caller, context);
    }
    static BirGraphValue RewriteSource(BirGraphValue node, ImmutableDictionary<BirLocalBinding, TypeNode> scope,
        SourceHost caller, SourceAccessContext context)
    {
        if (node == null || node is IBirExecutablePayload) return node;
        var inner = scope;
        node.VisitSourceParameterBindings((binding, type) => inner = inner.SetItem(binding, type));
        node.VisitSourceChildren(slot => slot.Replace(RewriteSource(slot.Value, inner, caller, context)), region => {
            var current = RewriteSourceSequence(region.Statements, inner, caller, context);
            if (region.Result is { } result) result.Replace(RewriteSource(result.Value, current, caller, context));
        });
        context.CheckProjectedOperand(caller, node);
        if (node is BirEventAdd add)
            node = ClrMemberResolution.RestrictedEventCall(add, context.References,
                declaration => context.NeedsReferencedTypeAccess(caller, declaration)) ?? node;
        else if (node is BirEventRemove remove)
            node = ClrMemberResolution.RestrictedEventCall(remove, context.References,
                declaration => context.NeedsReferencedTypeAccess(caller, declaration)) ?? node;
        if (node is not BirCallInstance && SourceSuperEdgeOf(node) is { Receiver: not BirThis } super)
            return RewriteSourceSuper(node, super, caller, context);
        return node switch {
            BirCallInstance or BirCallStatic or BirConstrainedCall => RewriteSourceMethod(node, caller, context, inner),
            BirNewBoundDelegate bound => RewriteSourceBound(bound, caller, context, inner),
            BirNew construction => RewriteSourceConstructor(construction, caller, context),
            BirFieldGet or BirFieldSetExpression or BirSetField or BirStaticFieldGet or BirStaticFieldSet or BirLateinitGet
                => RewriteSourceField(node, caller, context, inner),
            _ => DropSourceMemberFacts(node, preserveConstructorSignature: node is BirNewClr),
        };
    }

    internal static void DropFacts(IReadOnlyList<BirFileDeclaration> roots)
    {
        void Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            DropSourceMemberFacts(node, node is BirNew or BirNewClr);
            node.VisitChildSlots(slot => Walk(slot.Value));
        }
        foreach (var root in roots) Walk(root);
    }

    static TypeNode.Fqn SourceSelfType(SourceHost host)
    {
        var count = host.Type == null ? 0 : TypeParameterFrame.Count(host.Type);
        return new(host.Name, count == 0 ? null : Enumerable.Range(0, count).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray());
    }
    static bool SourcePrivateAccess(string caller, string target, IReadOnlyDictionary<string, SourceHost> hosts)
    {
        if (caller == target) return true;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (caller != null && seen.Add(caller) && hosts.TryGetValue(caller, out var host))
        { if (host.NestedIn == target) return true; caller = host.NestedIn; }
        return false;
    }
    static string SourceTypeKey(TypeNode type) => type == null ? "null" : TypeNode.ToJson(type);
    // Accessors and their holders use open declaration slots. The use site
    // alone carries the exact constructed arguments through SourceCallOwner.
    static string SourceOpenOwnerKey(TypeNode.Fqn owner) => SourceTypeKey(owner with { Args = null });
    static TypeNode CopySourceType(TypeNode type) => type == null ? null : BirGraphValue.CopyType(type);
    static TypeNode[] CopySourceTypes(IEnumerable<TypeNode> types) => types.Select(CopySourceType).ToArray();
    static TypeNode OpenSourceOwner(TypeNode.Fqn owner, int count) => owner with {
        Args = count == 0 ? null : Enumerable.Range(0, count).Select(i => (TypeNode)new TypeNode.Tv("type", i)).ToArray(),
    };
    static TypeNode SourceCallOwner(SourceHost caller, SourceAccessor definition, TypeNode.Fqn target)
        => definition.HolderName == null ? SourceSelfType(caller)
            : new TypeNode.Fqn(definition.HolderName, target.Args is { Length: > 0 } ? CopySourceTypes(target.Args) : null);
    // Referenced native holders use the selected physical owner's complete
    // frame, not a potentially different Kotlin projection of that owner.
    static BirTypeParameter[] SourceOwnerParameters(SourceHost host, BirTypeParameter[] semantic,
        TypeNode.Fqn owner, ReferenceMetadataIndex refs)
        => host != null ? (host.Type == null ? Array.Empty<BirTypeParameter>() : TypeParameterFrame.Declarations(host.Type).ToArray())
            : owner.DeclarationAssembly != null ? refs?.SelectedOwnerTypeParametersInPhysicalFrame(owner) ?? semantic
            : refs?.OwnerTypeParametersInPhysicalFrame(owner)?.ToArray() ?? semantic;
    static BirTypeParameter[] SourceMethodParameters(BirFunctionDeclaration target, BirTypeParameter[] semantic)
        => target?.TypeParams.OrDefault() ?? semantic;

    static BirFunctionDeclaration SelectedSourceMethod(BirGraphValue use, SourceHost host, string identity)
        => use.LocalMethodDefinition is { } definition
            ? host.LookupMethods.SingleOrDefault(method => ReferenceEquals(method.LocalMethodDefinition, definition))
            : identity == null ? null : host.LookupMethods.SingleOrDefault(method =>
                !KotlinPropertyAccessors.IsPhysicalSlotBridge(method) && method.DeclarationId.OrDefault() == identity);

    static ReferenceMetadataIndex.SourceUnsafeAccessorMethod SourceReferencedMethod(BirFunctionDeclaration local,
        string id, TypeNode.Fqn owner, string method, int arity, bool isStatic, ReferenceMetadataIndex refs)
    {
        if (local != null || id == null) return null;
        if (refs?.TryUnsafeAccessorSourceMethod(id, owner, arity, isStatic, out var target) == true) return target;
        throw new InvalidOperationException($"UnsafeAccessor target '{owner.Name}.{method}' has no exact referenced MethodDef for declaration identity '{id}'");
    }
}
