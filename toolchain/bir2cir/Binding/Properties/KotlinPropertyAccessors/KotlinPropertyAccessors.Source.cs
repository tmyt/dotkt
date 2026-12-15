using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinPropertyAccessors
{
    internal static bool IsPhysicalSlotBridge(BirFunctionDeclaration declaration) =>
        IsPhysicalSlotBridge(declaration.PhysicalSlotBridge.OrDefault());

    // The readers describe existing declaration facts. Both owning representations
    // use this one association/signature/carrier decision, including late bridges.
    sealed record AccessorFacts(string Name, string Association, string Role, int Arity, int ParameterCount,
        string SourceAssociation, string EventAdderId, bool Inherited, bool ReturnsVoid);
    sealed record AccessorPlan(int Index, string Role, bool StampCarrier);
    sealed record PropertyPlan(string Name, string Association, bool Representable, AccessorPlan[] Accessors);
    readonly record struct AllocatedProperty(bool Representable, BirFunctionDeclaration Get, BirFunctionDeclaration Set,
        bool GetterPrecedesSetter);

    static PropertyPlan PlanProperty(string name, string association, IReadOnlyList<string> roles, IReadOnlyList<AccessorFacts> methods)
    {
        if (name == null) throw new InvalidOperationException("Kotlin property record has no source name");
        if (association == null) throw new InvalidOperationException($"Kotlin property record '{name}' has no accessor association");
        var resolved = new List<(int Index, string Role)>();
        foreach (var role in roles)
        {
            if (role is not ("get" or "set")) throw new InvalidOperationException($"invalid Kotlin property record accessor role '{role}'");
            var matches = Enumerable.Range(0, methods.Count).Where(index => methods[index].Association == association && methods[index].Role == role).ToArray();
            if (matches.Length != 1) throw new InvalidOperationException(
                $"Kotlin property record '{name}' association '{association}' resolves {matches.Length} '{role}' accessor declaration(s)");
            resolved.Add((matches[0], role));
        }
        // A void getter has no CLI property value. Preserve its Kotlin
        // association on the methods just like a method-generic accessor.
        var representable = resolved.All(item => methods[item.Index].Arity == 0
            && (item.Role != "get" || !methods[item.Index].ReturnsVoid));
        if (representable && resolved.Count == 2)
        {
            var getter = methods[resolved.Single(item => item.Role == "get").Index];
            var setter = methods[resolved.Single(item => item.Role == "set").Index];
            // Lowering the parameter types cannot reconcile two different index counts.
            // Keep those methods, linked by their Kotlin association, without a Property row.
            representable = setter.ParameterCount == getter.ParameterCount + 1;
        }
        var bridgeSource = methods.Any(method => method.SourceAssociation == association);
        if (resolved.Count == 0) throw new InvalidOperationException($"Kotlin property record '{name}' has no accessor roles");
        foreach (var (index, _) in resolved)
            if (methods[index].Name == null) throw new InvalidOperationException("Kotlin property accessor has no allocated physical name");
        return new(name, association, representable, resolved.Select(item => new AccessorPlan(item.Index, item.Role,
            !representable || methods[item.Index].SourceAssociation != null || methods[item.Index].EventAdderId != null
                || methods[item.Index].Inherited || bridgeSource)).ToArray());
    }

    static AccessorFacts Facts(BirFunctionDeclaration method) => new(method.Name.OrDefault(), method.PropertyAssociation.OrDefault(),
        method.PropertyAccessor.OrDefault(), method.TypeParams.OrEmpty().Length, method.Params.OrEmpty().Length,
        method.KotlinPropertyAccessorCarrier.OrDefault()?.SourceAssociation.OrDefault(),
        method.KotlinPropertyAccessorCarrier.OrDefault()?.EventAdderId.OrDefault(),
        method.KotlinPropertyAccessorCarrier.OrDefault()?.Inherited.OrDefault() == true,
        SignatureValueTypes.IsVoid(method.Ret.OrDefault())
            || !method.DotktValueReturn.OrDefault() && BirTypeLowering.IsKotlinUnitToken(method.Ret.OrDefault()));

    internal static bool TryIdentity(BirFunctionDeclaration declaration, out string sourceName, out string kind)
    {
        sourceName = declaration.PropertyName.OrDefault(); kind = declaration.PropertyAccessor.OrDefault();
        return HasIdentity(sourceName, kind);
    }

    internal static void PreserveCallIdentity(BirCallStatic call, string sourceName, string kind)
    {
        ValidateCallIdentity(sourceName, kind);
        call.PropertyName = sourceName;
        call.PropertyAccessor = kind;
    }

    internal static bool IsCall(BirCallStatic call, string sourceName, string kind) =>
        IsCall(call.PropertyName.OrDefault(), call.PropertyAccessor.OrDefault(), call.Method.OrDefault(),
            call.Prop.OrDefault(), sourceName, kind);

    internal static void PreserveCallIdentity(BirCallInstance call, string sourceName, string kind)
    {
        ValidateCallIdentity(sourceName, kind);
        call.PropertyName = sourceName;
        call.PropertyAccessor = kind;
    }

    static void ValidateCallIdentity(string sourceName, string kind)
    {
        if (sourceName == null || kind is not ("get" or "set"))
            throw new InvalidOperationException("incomplete Kotlin property call identity");
    }
    internal static void SetPhysicalName(BirFunctionDeclaration declaration, string physicalName)
    {
        if (!TryIdentity(declaration, out _, out _)) throw new InvalidOperationException("cannot allocate a physical accessor name without Kotlin identity");
        declaration.Name = physicalName;
    }

    public static void AllocateDeclarationsAndProperties(IReadOnlyList<BirFileDeclaration> roots)
    {
        void Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return;
            var (methods, properties) = node switch {
                BirFileDeclaration file => (file.Methods.OrEmpty(), file.Properties.OrEmpty()),
                IBirTypeDeclaration type => (type.Methods.OrEmpty(), type.Properties.OrEmpty()),
                _ => (Array.Empty<BirFunctionDeclaration>(), Array.Empty<BirPropertyDeclaration>()),
            };
            foreach (var method in methods)
                if (TryIdentity(method, out var sourceName, out var kind) && method.Name.OrDefault() == sourceName)
                    SetPhysicalName(method, method.SelectedClrAccessorName ?? PhysicalName(sourceName, kind));
            foreach (var property in properties) AllocateProperty(property, methods);
            node.VisitOwnChildSlots((_, role, slot) => {
                if (role != BirGenericFrameRole.FrozenSourceFact) Walk(slot.Value);
            });
        }
        foreach (var root in roots) Walk(root);
    }

    static AllocatedProperty AllocateProperty(BirPropertyDeclaration property, IReadOnlyList<BirFunctionDeclaration> methods, bool methodsOnly = false)
    {
        if (!property.KotlinAccessors.HasValue) return new(true, null, null, false);
        var facts = methods.Select(Facts).ToArray();
        var plan = PlanProperty(property.Name.OrDefault(), property.PropertyAssociation.OrDefault(), property.KotlinAccessors.Value, facts);
        BirFunctionDeclaration get = null, set = null;
        int getterIndex = -1, setterIndex = -1;
        foreach (var item in plan.Accessors)
        {
            var method = methods[item.Index]; var fact = facts[item.Index];
            if (methodsOnly || item.StampCarrier) method.KotlinPropertyAccessorCarrier = new EventPropertySourceFacts {
                Name = plan.Name, Kind = item.Role, Association = plan.Association,
                SourceAssociation = fact.SourceAssociation != null ? OptionalField<string>.Of(fact.SourceAssociation) : default,
                EventAdderId = fact.EventAdderId != null ? OptionalField<string>.Of(fact.EventAdderId) : default,
                Inherited = fact.Inherited ? OptionalField<bool>.Of(true) : default,
            };
            if (item.Role == "get") { get = method; getterIndex = item.Index; }
            else { set = method; setterIndex = item.Index; }
        }
        var indexes = get != null ? get.Params.OrEmpty()
            : set != null ? set.Params.OrEmpty().SkipLast(1) : Array.Empty<BirParameter>();
        property.IndexParameters = indexes.Select(FunctionSignatureIdentity.SignatureType).ToArray();
        return new(plan.Representable, get, set, getterIndex < setterIndex);
    }
}
