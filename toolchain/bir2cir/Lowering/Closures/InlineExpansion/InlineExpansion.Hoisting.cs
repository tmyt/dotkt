using System;
using System.Linq;
using DotKt.Bir.Lowering;

sealed partial class InlineExpansion
{
    string RehoistPayloadDelegates(BirInlinePayload payload, ref BirValueBlock body)
    {
        if (!payload.Lifted.HasValue) return "[KotlinInline] payload is missing its required lifted-method set";
        if (payload.Lifted.Value.Length == 0)
        {
            body = (BirValueBlock)LocalCallableOwnership.AnchorShared(body);
            LexicalDeclarationIds.Freshen(body);
            return null;
        }
        var destination = Pass.File.FileClass.OrDefault();
        if (destination == null) return "cannot re-hoist a closed [KotlinInline] delegate target because the consuming BIR file has no fileClass";
        var methods = payload.Lifted.Value.Select(method => (BirFunctionDeclaration)method.DeepClone()).ToArray();
        body = (BirValueBlock)LexicalDeclarationIds.RelocateLifts(body, methods, destination,
            () => "__inl$lift$" + Pass.NextSpliceIdentity());
        foreach (var method in methods)
        {
            method.PayloadLift = true;
            RenameSpliceSynthClasses(method, Pass.NextSpliceIdentity(), destination);
        }
        Pass.PendingHelpers.AddRange(methods);
        return null;
    }
}
