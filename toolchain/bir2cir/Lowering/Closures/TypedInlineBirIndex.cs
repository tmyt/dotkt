using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Private source-declaration snapshots for analysis. Capturing declarations here
// neither replaces the executable splice stash nor emits metadata on live BIR.
sealed class TypedInlineBirIndex
{
    readonly Dictionary<string, BirInlinePayload> identities = new(StringComparer.Ordinal);
    readonly InnerApplicationOrder ownerApplications;

    internal TypedInlineBirIndex(IReadOnlyList<BirFileDeclaration> files)
    {
        ownerApplications = new InnerApplicationOrder(files, null);
        foreach (var file in files)
        {
            void Owner(BirGraphValue declaration, string owner)
            {
                foreach (var method in NullableWitnessDemand.TypedMethods(declaration))
                {
                    if (owner == null || method.Mods.OrDefault()?.Inline.OrDefault() != true || !method.Name.HasValue || !method.Body.HasValue) continue;
                    var parameters = method.Params.OrEmpty();
                    var extension = parameters.Length != 0 && parameters[0].Mods.OrDefault()?.ExtensionReceiver.OrDefault() == true;
                    var payload = (BirInlinePayload)new BirInlinePayload {
                        Owner = owner, Fqn = owner + "." + method.Name.Value, FileClass = file.FileClass,
                        Recv = InlinePayloadSelection.ReceiverRole(extension, method.Static.OrDefault()), Static = method.Static.OrDefault(),
                        DeclarationId = method.DeclarationId, TypeParams = method.TypeParams.OrEmpty(), Params = parameters,
                        Ret = method.Ret, Body = method.Body.Value, Lifted = Array.Empty<BirFunctionDeclaration>(),
                    }.DeepClone();
                    if (payload.DeclarationId.HasValue && !identities.TryAdd(payload.DeclarationId.Value, payload))
                        throw new InvalidOperationException($"duplicate inline declaration identity '{payload.DeclarationId.Value}'");
                }
                var nested = declaration is BirFileDeclaration root ? root.Types.OrEmpty() : Array.Empty<IBirTypeDeclaration>();
                foreach (var type in nested)
                {
                    var name = type switch {
                        BirClassDefinition value => value.Name.OrDefault(), BirInterfaceDefinition value => value.Name.OrDefault(),
                        BirEnumDefinition value => value.Name.OrDefault(), _ => null,
                    };
                    if (name != null) Owner((BirGraphValue)type, name);
                }
            }
            Owner(file, file.FileClass.OrDefault());
        }
    }

    internal BirInlinePayload Resolve(BirCallInline call, ReferenceMetadataIndex references, string context = "default witness demand")
        => Resolve(call, references, out _, context);

    internal (BirInlinePayload Payload, bool SameModule, TypeNode[] DeclarationOwnerArguments) ResolveDefaults(
        BirCallInline call, ReferenceMetadataIndex references, string context = "default witness demand")
    {
        var payload = Resolve(call, references, out var sameModule, context);
        var arguments = call.Recvs.OrDefault()?.DispatchTypeArgs.OrDefault();
        if (arguments is not { Length: > 0 }) return (payload, sameModule, arguments);
        // The receiver supplies a Kotlin application. Default expressions use the
        // selected provider's declaration binders, before any physical expansion.
        if (sameModule)
            return (payload, true, ownerApplications.DeclarationArguments(new TypeNode.Fqn(payload.Owner.Value, arguments)));
        var identity = call.DeclarationId.Value;
        var owner = references.SelectedReferenceMemberOwner(identity)
            ?? throw new InvalidOperationException($"Inline default provider '{identity}' has no selected reference owner");
        return (payload, false, references.SourceDeclarationArguments(owner with { Args = arguments }));
    }

    internal BirInlinePayload Resolve(BirCallInline call, ReferenceMetadataIndex references, out bool sameModule, string context)
    {
        var result = InlinePayloadSelection.Resolve(call, identities.GetValueOrDefault, references);
        if (result.Payload == null) throw new InvalidOperationException("bir2cir: " + context + ": " + result.Diagnostic);
        sameModule = result.SameModule;
        return (BirInlinePayload)result.Payload.DeepClone();
    }
}

sealed partial class ReferenceMetadataIndex
{
    internal NullableRepresentationDemand.InlineFrame InlineExpansionFrame(string id)
    {
        RequireAvailableSourceMethod(id);
        return _snapshot.ExecutablePayloads.ExpansionFrame(id);
    }

    internal BirInlinePayload InlineValueByDeclarationIdentity(string id)
    {
        RequireAvailableSourceMethod(id);
        return _snapshot.ExecutablePayloads.InlineByIdentity(id);
    }
}
