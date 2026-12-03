using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class RoundtripMetadata
{
    static readonly Dictionary<string, byte[]> NativeCallableVisibilityPayloads = new[] { "private", "internal", "protected" }
        .ToDictionary(visibility => visibility, VisibilityContent, StringComparer.Ordinal);

    // Earlier passes need the recorded source access when moving a callable.
    // Only compare at the final declaration boundary, after all widening.
    internal static void PreferNativeCallableVisibility(BirFileDeclaration file)
    {
        Methods(file.Methods.OrEmpty());
        Fields(file.Fields.OrEmpty());
        foreach (var type in file.Types.OrEmpty())
        {
            Methods(type.Methods.OrEmpty());
            Fields(type.Fields.OrEmpty());
            foreach (var constructor in type.Ctors.OrEmpty())
                constructor.Attrs = RemoveMatching(constructor.Vis, constructor.Attrs);
        }

        static void Methods(BirFunctionDeclaration[] methods)
        {
            foreach (var method in methods) method.Attrs = RemoveMatching(method.Vis, method.Attrs);
        }

        static void Fields(BirFieldDeclaration[] fields)
        {
            foreach (var field in fields) field.Attrs = RemoveMatching(field.Vis, field.Attrs);
        }
    }

    static OptionalField<BirAttribute[]> RemoveMatching(OptionalField<string> visibility, OptionalField<BirAttribute[]> attrs)
    {
        if (!attrs.HasValue || !visibility.HasValue ||
            !NativeCallableVisibilityPayloads.TryGetValue(visibility.Value, out var payload)) return attrs;
        var attributes = attrs.Value;
        bool Redundant(BirAttribute attribute) => !attribute.AttrExternal.OrDefault() &&
            attribute.Attr.OrDefault() is TypeNode.Fqn { Name: CallableVisibilityLowering.Carrier, Assembly: null } &&
            attribute.Args.OrEmpty() is [var codec, BirOpaqueBytes { Bytes.Value: var content }] &&
            codec is (BirConstant { Value.Value: BirLiteral.TextLiteral { Value: BirCarrier.MessagePackV1 } } or
                BirAttributeLiteral { Value.Value: BirLiteral.TextLiteral { Value: BirCarrier.MessagePackV1 } }) &&
            content.AsSpan().SequenceEqual(payload);
        if (!attributes.Any(Redundant)) return attrs;
        var remaining = attributes.Where(attribute => !Redundant(attribute)).ToArray();
        return remaining.Length == 0 ? default : OptionalField<BirAttribute[]>.Of(remaining);
    }
}
