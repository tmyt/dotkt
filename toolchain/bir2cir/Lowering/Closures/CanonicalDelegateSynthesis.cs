using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// #220 — materialize the CLR declarations selected by BirTypeLowering for Kotlin function arities 17..22.
// The family is part of the stdlib ABI, so bir2cir (the Kotlin-semantics -> CLR-representation owner) authors
// every physical fact in CIR. ilemit only realizes kind:"delegate"; it does not choose the family, its range,
// names, generic variance, parameter vector, or return position.
static class CanonicalDelegateSynthesis
{
    const string Ns = "DotKt.Runtime.CompilerServices.";
    const string CarrierTable = "kotlin.clr.ClrCanonicalFunctionCarriers";
    // Sort after source CIR. The former ilemit-owned synthesis defined this family after all ordinary TypeDefs;
    // preserving that metadata order avoids turning an ownership move into unrelated stdlib token churn.
    public const string OutputName = "zzz-dotkt-wide-delegates.cir.json";

    internal sealed record Definitions(CirFileDeclaration File, IReadOnlyDictionary<string, CirTypeDeclaration> Types)
    {
        internal int NextMethodSlot => Types.Count;
    }

    internal static Definitions Synthesize()
    {
        var types = new List<CirTypeDeclaration>();
        for (var arity = BirTypeLowering.CanonicalDelegateMinArity;
             arity <= BirTypeLowering.CanonicalDelegateMaxArity;
             arity++)
        {
            types.Add(Delegate("KAction", arity, returnsValue: false, types.Count));
            types.Add(Delegate("KFunc", arity, returnsValue: true, types.Count));
        }

        var file = new CirFileDeclaration
        {
            FileClass = "", Methods = [], Fields = [], Types = types.ToArray(),
        };
        return new(file, types.ToDictionary(type => type.Name, StringComparer.Ordinal));
    }

    // The stdlib classifier asks for the very same closed CLR TypeDefs used
    // by ordinary function values, not a reconstruction from delegate names.
    internal static void MaterializeCarrierTables(IEnumerable<BirFileDeclaration> roots, ReferenceMetadataIndex refs)
    {
        foreach (var file in roots)
        {
            if (file.Types.OrEmpty().Any(type => type.Name.OrDefault() == CarrierTable))
                file.Types = file.Types.Value.Where(type => type.Name.OrDefault() != CarrierTable).ToArray();
            foreach (var method in file.Methods.OrEmpty())
            {
                var marker = method.Attrs.OrEmpty().SingleOrDefault(attribute =>
                    attribute.Attr.OrDefault() is TypeNode.Fqn { Name: CarrierTable, DeclarationAssembly: null });
                if (marker == null) continue;
                method.Attrs = method.Attrs.Value.Where(attribute => !ReferenceEquals(attribute, marker)).ToArray();
                var value = refs.PlatformTypeNode("System.Object");
                var reflectionType = refs.PlatformTypeNode("System.Type");
                var tokens = Enumerable.Range(0, BirTypeLowering.CanonicalDelegateMaxArity + 1).Select(arity =>
                    (IBirExpression)new BirClassReference {
                        Type = BirTypeLowering.SelectedDelegateCarrier(
                            BirTypeLowering.PhysicalDelegate(value, Enumerable.Repeat<TypeNode>(value, arity).ToArray()), refs),
                    }).ToArray();
                method.Body = new IBirStatement[] { new BirReturn {
                    Value = new BirNewArray { Elem = reflectionType, Elems = tokens },
                } };
            }
        }
    }

    static CirTypeDeclaration Delegate(string family, int kotlinArity, bool returnsValue, int methodSlot)
    {
        var genericArity = kotlinArity + (returnsValue ? 1 : 0);
        var typeParams = new List<CirTypeParameter>();
        var parameters = new List<CirParameter>();
        for (var i = 0; i < kotlinArity; i++)
        {
            typeParams.Add(new CirTypeParameter { Name = "T" + (i + 1), Variance = "in" });
            parameters.Add(new CirParameter
            {
                Name = "p" + (i + 1), Type = new TypeNode.Tv("type", i),
            });
        }
        if (returnsValue) typeParams.Add(new CirTypeParameter { Name = "TResult", Variance = "out" });

        return PhysicalDelegateDeclarations.Define(Ns + family + "`" + genericArity, "public", typeParams.ToArray(),
            parameters.ToArray(), returnsValue ? new TypeNode.Tv("type", genericArity - 1) : new TypeNode.Fqn("System.Void"),
            shared: true, methodSlot: methodSlot);
    }
}
