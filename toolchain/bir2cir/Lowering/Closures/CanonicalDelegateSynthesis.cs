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
    const string RefCarrier = "kotlin.clr.ClrRefFunctionCarrier";
    const string RefFunction = Ns + "RefFunction`3";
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

        // A byref is a property of Invoke, not a legal type argument to Func.
        // The reflective dispatch path binds this type but never calls it.
        types.Add(PhysicalDelegateDeclarations.Define(RefFunction, "internal",
            [new() { Name = "T" }, new() { Name = "U" }, new() { Name = "TResult" }],
            [new() { Name = "value", Type = new TypeNode.Tv("type", 0) },
             new() { Name = "location", Type = new TypeNode.ByRef(new TypeNode.Tv("type", 1)) }],
            new TypeNode.Tv("type", 2), shared: true, methodSlot: types.Count));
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
            if (file.Types.OrEmpty().Any(type => type.Name.OrDefault() is CarrierTable or RefCarrier))
                file.Types = file.Types.Value.Where(type => type.Name.OrDefault() is not (CarrierTable or RefCarrier)).ToArray();
            foreach (var method in file.Methods.OrEmpty())
            {
                var marker = method.Attrs.OrEmpty().SingleOrDefault(attribute =>
                    attribute.Attr.OrDefault() is TypeNode.Fqn { Name: CarrierTable or RefCarrier, DeclarationAssembly: null });
                if (marker == null) continue;
                method.Attrs = method.Attrs.Value.Where(attribute => !ReferenceEquals(attribute, marker)).ToArray();
                var value = refs.PlatformTypeNode("System.Object");
                if (marker.Attr.Value is TypeNode.Fqn { Name: RefCarrier })
                {
                    method.Body = new IBirStatement[] { new BirReturn { Value = new BirClassReference {
                        Type = new TypeNode.Fqn(RefFunction, [value, value, refs.PlatformTypeNode("System.Boolean")]),
                    } } };
                    continue;
                }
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
