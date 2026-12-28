using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;
using A = DotKt.Cir.AttributeArgument;

static partial class RoundtripMetadata
{
    // Hold declaration-owned facts through the physical variance pass. In
    // particular, do not encode and compress a carrier that may disappear.
    internal sealed class PendingTypeVariance
    {
        readonly HashSet<IBirTypeDeclaration> deferred = new(ReferenceEqualityComparer.Instance);

        internal void Defer(IBirTypeDeclaration type)
        {
            if (type.Kind.OrDefault() is "interface" or "delegate" &&
                type.RoundtripTypeFacts?.Hierarchy?.Variances is { Count: > 0 })
                deferred.Add(type);
        }

        internal bool IsDeferred(IBirTypeDeclaration type)
        {
            if (type.RoundtripTypeFacts?.Hierarchy?.Variances == null) deferred.Remove(type);
            return deferred.Contains(type);
        }

        internal CirFileDeclaration Apply(BirFileDeclaration source, CirFileDeclaration physical, bool release,
            HostedDefinitionOrigins origins = null)
        {
            if (deferred.Count == 0) return physical;
            CirTypeDeclaration[] updated = null;
            var sourceTypes = source.Types.OrEmpty();
            // Projection and the variance pass preserve the source declaration sequence.
            for (var i = 0; i < sourceTypes.Length; i++)
            {
                var sourceType = sourceTypes[i];
                if (!deferred.Remove(sourceType)) continue;
                var record = sourceType.RoundtripTypeFacts;
                var owned = record.Hierarchy;
                sourceType.RoundtripTypeFacts = null;
                var type = physical.Types[i];
                var captured = type.CapturedTypeParams.OrEmpty().Length;
                var parameters = type.TypeParams.OrEmpty();
                var remaining = owned.Variances.RemoveRange(owned.Variances.Where(pair =>
                {
                    var ownIndex = (owned.NullableFrame?.SourcePosition(pair.Key) ?? pair.Key) - captured;
                    return (uint)ownIndex < (uint)parameters.Length && parameters[ownIndex].Variance.OrDefault() == pair.Value;
                }).Select(pair => pair.Key));
                var hierarchy = owned with { Variances = remaining.Count == 0 ? null : remaining };
                record = record with { Hierarchy = hierarchy.PartCount == 0 ? null : hierarchy };
                if (record.IsEmpty) continue;
                var attribute = new AttributeApplication(new TypeNode.Fqn(TypeMetadataCodec.AttributeName),
                    [new TypeNode.Fqn("System.String"), new TypeNode.Array(new TypeNode.Fqn("System.Byte"))],
                    [new A.TextValue(BirCarrier.DotKtAbiV1), new A.BytesValue(TypeMetadataCodec.Encode(record))],
                    LocalCtorIndex: CompilerCarrierConstructorIndex);
                updated ??= physical.Types.ToArray();
                updated[i] = type with { Attrs = type.Attrs.OrEmpty().Append(SelectCarrierTransport(attribute, release)).ToArray() };
                origins?.ReplaceDefinition(type, updated[i]);
            }
            return updated is null ? physical : physical with { Types = updated };
        }
    }
}
