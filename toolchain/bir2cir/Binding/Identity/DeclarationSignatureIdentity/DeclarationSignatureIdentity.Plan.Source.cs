using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class DeclarationSignatureIdentity
{
    // One allocation decision serves the runtime-only shadow and the actual
    // declaration graph. Its values are signature facts, never value operands.
    internal sealed class SignatureAllocationPlan
    {
        internal IReadOnlyDictionary<string, TypeNode[]> Parameters { get; }
        internal SignatureAllocationPlan(IReadOnlyDictionary<string, TypeNode[]> parameters)
            => Parameters = parameters.ToDictionary(pair => pair.Key,
                pair => pair.Value.Select(BirGraphValue.CopyType).ToArray(), StringComparer.Ordinal);
    }

    sealed record SignatureParameter(TypeNode Type, TypeNode[] Bounds, TypeNode Nominal);
    sealed record SignatureDeclaration(string Owner, string Name, string Identity, bool Generated,
        bool GeneratedNameCanMove, int Arity, TypeNode Return, SignatureParameter[] Parameters, string[] Overrides,
        IReadOnlyList<(string Id, TypeNode.Fqn Owner)> Constructions = null, bool Private = false);

    internal static SignatureAllocationPlan Plan(IReadOnlyList<BirFileDeclaration> roots,
        ReferenceMetadataIndex refs, IReadOnlyDictionary<string, string> preferredNames)
    {
        var rows = new List<SignatureDeclaration>();
        void Collect(string owner, BirFunctionDeclaration[] methods, BirConstructor[] constructors,
            IBirTypeDeclaration[] types)
        {
            foreach (var method in methods)
            {
                var id = method.DeclarationId.OrDefault();
                var generated = method.Generated.OrDefault();
                rows.Add(new(owner, id == null ? method.Name.OrDefault() : preferredNames[id],
                    id, generated, generated && method.GeneratedNameCanMove && id != null && !method.ExplicitClrName.HasValue,
                    method.TypeParams.OrEmpty().Length,
                    method.Ret.OrDefault(), ReadParameters(method.Params.OrEmpty()), method.SignatureOverrideDeclarations.OrEmpty(),
                    method.ConstructedOverrideOwners, method.Vis.OrDefault() == "private"));
            }
            foreach (var constructor in constructors)
                rows.Add(new(owner, ".ctor", constructor.DeclarationId.OrDefault(), false, false, 0, null,
                    ReadParameters(constructor.Params.OrEmpty()), Array.Empty<string>(),
                    Private: constructor.Vis.OrDefault() == "private"));
            foreach (var type in types)
                Collect(type.Name.OrDefault(), type.Methods.OrEmpty(), type.Ctors.OrEmpty(), Array.Empty<IBirTypeDeclaration>());
        }
        foreach (var root in roots)
            Collect(root.FileClass.OrDefault(), root.Methods.OrEmpty(), Array.Empty<BirConstructor>(), root.Types.OrEmpty());
        return new(PlanCore(rows, SupertypeGraph.CollectSource(roots), refs));
    }

    static SignatureParameter[] ReadParameters(BirParameter[] parameters) => parameters.Select(parameter =>
        new SignatureParameter(parameter.Type.OrDefault(), parameter.GenericParameterSignatureBounds.OrEmpty(),
            parameter.NominalParameterSignatureIdentity.OrDefault())).ToArray();

    static IReadOnlyDictionary<string, TypeNode[]> PlanCore(IReadOnlyList<SignatureDeclaration> methods,
        IReadOnlyDictionary<string, SupertypeGraph.Def> definitions, ReferenceMetadataIndex refs)
    {
        var sourceMethods = methods.Where(item => item.Identity != null).GroupBy(item => item.Identity, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        bool Authored(SignatureDeclaration method) => method.Identity != null && !method.Generated;
        bool Eligible(SignatureDeclaration method) => Authored(method)
            || method.Identity?.EndsWith("|cold", StringComparison.Ordinal) == true
                && sourceMethods.TryGetValue(method.Identity[..^5], out var source) && Authored(source);
        var result = new Dictionary<string, TypeNode[]>(StringComparer.Ordinal);
        string PhysicalParameters(TypeNode[] parameters) => string.Join(";",
            parameters.Select(parameter => DeclarationIdentityBinding.PhysicalTypeSignature(parameter, refs)));
        foreach (var group in methods.GroupBy(item => (item.Owner, item.Name,
                     Signature: DeclarationIdentityBinding.PhysicalSignature(item.Arity,
                         item.Parameters.Select(parameter => parameter.Type), item.Return, refs))))
        {
            // A generated declaration whose name can move does not own this signature family.
            // Leave its signature unchanged; final name allocation still sees the whole group.
            var candidates = group.Where(item => !item.GeneratedNameCanMove || Eligible(item)).ToArray();
            if (candidates.Length < 2) continue;
            // An optional modifier is part of the selected MethodDef signature.
            // Private declarations may need to move; they must never trigger or
            // change the choice of a discriminator on a published declaration.
            var occupied = new HashSet<string>(StringComparer.Ordinal);
            foreach (var tier in candidates.GroupBy(m => m.Private).OrderBy(tier => tier.Key))
            {
                var batch = tier.ToArray();
                var ordinary = PhysicalParameters(batch[0].Parameters.Select(p => p.Type).ToArray());
                if (batch.Length == 1 && occupied.Add(ordinary)) continue;
                if (batch.All(Eligible) && (Allocate(false) || Allocate(true))) continue;
                // If the names will have to move instead, the unmodified
                // signature is still occupied by this tier.
                occupied.Add(ordinary);

                bool Allocate(bool nominal)
                {
                    var projected = batch.Select(m => Project(m.Parameters, nominal)).ToArray();
                    var keys = projected.Select(PhysicalParameters).ToHashSet(StringComparer.Ordinal);
                    if (keys.Count != batch.Length || keys.Overlaps(occupied)) return false;
                    for (int i = 0; i < batch.Length; i++) result.Add(batch[i].Identity, projected[i]);
                    occupied.UnionWith(keys);
                    return true;
                }
            }
        }
        var resolved = new HashSet<string>(StringComparer.Ordinal);
        void ResolveOverride(string id)
        {
            if (!resolved.Add(id) || !sourceMethods.TryGetValue(id, out var method)) return;
            foreach (var target in method.Overrides.OrderBy(value => value, StringComparer.Ordinal))
            {
                if (target == null) continue;
                ResolveOverride(target);
                string selectedOwnerName;
                System.Reflection.MethodInfo selectedMethod = null;
                if (result.TryGetValue(target, out var signature)) selectedOwnerName = sourceMethods[target].Owner;
                else if (refs?.TryDeclarationSignatureSlot(target, out var referenced) == true && referenced.SignatureAllocated)
                {
                    signature = referenced.Parameters;
                    foreach (var parameter in signature)
                        for (var type = parameter; type is TypeNode.Mod modifier; type = modifier.Of)
                            if (modifier.M is TypeNode.Fqn marker)
                                ReferencedModifiers.Add((modifier.Req, marker.Name, marker.Args?.Length ?? 0));
                    selectedOwnerName = referenced.Owner;
                    selectedMethod = referenced.RequireReference();
                }
                else continue;
                var owners = SupertypeGraph.SelectedOverrideOwners(definitions[method.Owner], definitions, refs, method.Constructions,
                    target, selectedOwnerName, selectedMethod);
                var closed = owners.Select(owner => signature.Select(type => SupertypeGraph.SubstOwnerTvs(type, owner.Args ?? [])).ToArray())
                    .DistinctBy(PhysicalParameters).ToArray();
                // If a single authored body covers distinct signatures, the MethodImpl bridges
                // below retain each one; neither construction supplies the shared body signature.
                if (closed.Length == 1) result[id] = closed[0];
                break;
            }
        }
        foreach (var id in sourceMethods.Keys) ResolveOverride(id);
        return result;
    }

    static TypeNode[] Project(SignatureParameter[] parameters, bool nominal = false) => parameters.Select(parameter => {
        var type = parameter.Type;
        foreach (var bound in parameter.Bounds.Where(bound => bound is not TypeNode.Fqn { Name: "object" or "System.Object" })
                     .OrderBy(bound => TypeJson.Write(bound).ToJsonString(), StringComparer.Ordinal))
            type = new TypeNode.Mod(false, bound, type);
        if (nominal && parameter.Nominal != null) type = new TypeNode.Mod(false, parameter.Nominal, type);
        return type;
    }).ToArray();
}
