using DotKt.Bir;
using DotKt.Bir.Lowering;

static class InlinePayloadSelection
{
    internal static string ReceiverRole(bool extension, bool isStatic) => extension ? "extensionParam" : !isStatic ? "dispatch" : "none";

    internal static (BirInlinePayload Payload, bool SameModule, string Diagnostic) Resolve(
        BirCallInline call, Func<string, BirInlinePayload> local, ReferenceMetadataIndex references)
    {
        if (call.DeclarationId.OrDefault() is not { } identity)
            return (null, false, "inline call has no selected Kotlin declaration identity");
        if (local(identity) is { } body) return (body, true, null);
        if (references?.InlineValueByDeclarationIdentity(identity) is { } imported) return (imported, false, null);
        return (null, false, $"no [KotlinInline] payload for selected declaration identity '{identity}'");
    }
}
