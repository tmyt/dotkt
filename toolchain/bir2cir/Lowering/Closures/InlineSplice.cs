using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Executable expansion owns the live typed graph until every inline call and
// prepared omission is consumed. Each file allocates a disjoint sequence of
// module-wide physical spellings, not evidence for declaration correspondence.
// Labels, hoisted methods and capture requests also belong to the file.
static class InlineSplice
{
    internal static void Apply(BirFileDeclaration file, ReferenceMetadataIndex references,
        IReadOnlyCollection<string> moduleMethodIds,
        CompanionExtensionBinding.LocalIndex companions, bool requireCompleteDefaults,
        DeclarationSelectionCustody.LocalOwners sourceOwners, Func<long> nextSpliceIdentity, HostedDefinitionOrigins origins = null)
        => new InlineExpansion(new InlinePassContext {
            File = file, References = references, Bodies = InlineBirStash.Current,
            CompanionExtensions = companions,
            NextSpliceIdentity = nextSpliceIdentity,
            AppLocalMethodIds = new HashSet<string>(moduleMethodIds, StringComparer.Ordinal),
            NextLabelId = ExecutableLabelBindings.MaxId(file) + 1,
            RequireCompleteDefaults = requireCompleteDefaults,
            SourceOwners = sourceOwners,
            Origins = origins,
        }).Apply();

    internal static HashSet<string> CollectAppLocalMethodIds(IEnumerable<BirFileDeclaration> roots)
        // Static placement participates before splice and can move a selected
        // helper from the file facade into a local type without changing its ID.
        => roots.SelectMany(root => root.Methods.OrEmpty().Concat(root.Types.OrEmpty()
                .SelectMany(type => type.Methods.OrEmpty()).Where(method => method.Static.OrDefault())))
            .Where(method => method.DeclarationId.HasValue)
            .Select(method => method.DeclarationId.Value).ToHashSet(StringComparer.Ordinal);

    internal static (BirInlinePayload Payload, bool SameModule, string Diagnostic) ResolvePayload(
        BirCallInline call, InlineBirIndex locals, ReferenceMetadataIndex references)
    {
        var selected = InlinePayloadSelection.Resolve(call, locals.Declaration, references);
        return (selected.Payload == null ? null : (BirInlinePayload)selected.Payload.DeepClone(),
            selected.SameModule, selected.Diagnostic);
    }
}
