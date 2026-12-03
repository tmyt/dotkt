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
        readonly Dictionary<IBirTypeDeclaration, SourceTypeFacts> facts = new(ReferenceEqualityComparer.Instance);

        internal bool Defer(IBirTypeDeclaration type, SourceTypeFacts source)
        {
            if (type.Kind.OrDefault() is not ("interface" or "delegate") || source.Variances.Count == 0) return false;
            facts.Add(type, source);
            return true;
        }

        internal bool TryGetFrame(IBirTypeDeclaration type, out NullableRepresentationFrame frame)
        {
            var exists = facts.TryGetValue(type, out var source);
            frame = source?.NullableFrame;
            return exists;
        }

        internal CirFileDeclaration Apply(BirFileDeclaration source, CirFileDeclaration physical, bool release)
        {
            if (facts.Count == 0) return physical;
            CirTypeDeclaration[] updated = null;
            var sourceTypes = source.Types.OrEmpty();
            // Projection and the variance pass preserve the source declaration sequence.
            for (var i = 0; i < sourceTypes.Length; i++)
            {
                if (!facts.TryGetValue(sourceTypes[i], out var owned)) continue;
                var type = physical.Types[i];
                var captured = type.CapturedTypeParams.OrEmpty().Length;
                var parameters = type.TypeParams.OrEmpty();
                var remaining = owned.RetainVariances((sourceIndex, variance) =>
                {
                    var ownIndex = (owned.NullableFrame?.SourcePosition(sourceIndex) ?? sourceIndex) - captured;
                    return (uint)ownIndex >= (uint)parameters.Length || parameters[ownIndex].Variance.OrDefault() != variance;
                });
                if (remaining.IsEmpty) continue;
                var attribute = new AttributeApplication(new TypeNode.Fqn(AKSupertypes),
                    [new TypeNode.Fqn("System.String"), new TypeNode.Array(new TypeNode.Fqn("System.Byte"))],
                    [new A.TextValue(BirCarrier.MessagePackV1), new A.BytesValue(BirCarrier.EncodeMetadata(remaining,
                        SourceTypeFacts.WriteMetadata))]);
                updated ??= physical.Types.ToArray();
                updated[i] = type with { Attrs = type.Attrs.OrEmpty().Append(SelectCarrierTransport(attribute, release)).ToArray() };
            }
            return updated is null ? physical : physical with { Types = updated };
        }
    }
}
