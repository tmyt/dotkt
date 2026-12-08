using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// kotc emits ordinary selected Kotlin calls. The selected stdlib declaration
// identifies which intrinsic to realize; the spelling at the use does not.
// On the CLR every type arg is reified, so values/parse lower at the call
// site exactly like `T.values()` / `T.valueOf(name)` — a Kotlin<->CLR equivalence, so it lives HERE:
//
//   enumValues<T>()                    -> rich enum: callStatic <T>.values(); otherwise an enumValues semantic node
//   enumValueOf<T>(name)                -> rich enum: callStatic <T>.valueOf(name)      ; basic/gp: {k:enumParse,type:T,arg}
//
// RICH vs BASIC comes from an explicit producer fact: local BIR carries `enumRich:true`, while a referenced producer
// carries rich entries and the selected CLR API. EnumValueLowering resolves the semantic values node to declaration-ordered
// physical tables or the ordered runtime helper for a generic parameter. No values()/valueOf() name/signature
// convention is used to classify a referenced owner.
//
// Runs EARLY (grouped with the range/array/char faithful recognitions, before MemberCallSubstitution / BirTypeLowering)
// so the produced enumValues/enumParse/values nodes enter the ordinary CIR pipeline with their semantic enum identity
// still available.
static partial class EnumIntrinsicLowering
{
    internal enum Operation { None, Values, Parse, Entries }

    internal static Operation SelectedOperation(BirCallStatic call, Func<string, SourceModuleIndex.Declaration?> select) =>
        call.DeclarationId.OrDefault() is { } id ? select(id) switch {
            ("kotlin.LibraryKt", "enumValues", 0, true) => Operation.Values,
            ("kotlin.LibraryKt", "enumValueOf", 1, true) => Operation.Parse,
            ("kotlin.enums.EnumEntriesKt", "enumEntries", 0, true) => Operation.Entries,
            ("kotlin.enums.EnumEntriesClrKt", "enumEntriesIntrinsic", 0, true) => Operation.Entries,
            _ => Operation.None,
        } : Operation.None;

    internal sealed record LocalRichEnumApis(BirFunctionDeclaration Values, BirFunctionDeclaration Parse);

    internal static Dictionary<string, LocalRichEnumApis> CollectRichEnums(IEnumerable<BirFileDeclaration> roots)
    {
        var apis = new Dictionary<string, LocalRichEnumApis>(System.StringComparer.Ordinal);
        foreach (var root in roots)
            foreach (var type in root.Types.OrEmpty().OfType<BirClassDefinition>())
                if (type.Kind.OrDefault() == "class" && type.EnumRich.OrDefault()
                    && type.Name.OrDefault() is string n)
                {
                    var link = type.RichEnum.Value;
                    apis.Add(n, new(RichEnumMethod(type, link.Values.Value), RichEnumMethod(type, link.ValueOf.Value)));
                }
        return apis;
    }

    // An enum type owns the two selected source declarations. Read those same
    // identities before or after declaration-metadata transfer, never by name.
    internal static BirFunctionDeclaration RichEnumMethod(IBirTypeDeclaration owner, string id) =>
        owner.Methods.OrEmpty().Single(method => method.DeclarationId.OrDefault() == id
            || method.RoundtripDeclarationIdentity.OrDefault()?.DeclarationId.OrDefault() == id);
}
