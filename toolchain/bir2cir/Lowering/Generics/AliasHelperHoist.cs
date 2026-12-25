using DotKt.Bir;

// Rule-3 declaration synthesis is the representation boundary of CLR-bound
// aliases. Calls and declarations share the same owner/receiver policy below.
static partial class AliasHelperHoist
{
    internal const string IdentitySuffix = "|alias-helper";
    internal static string DeclarationIdentity(string sourceIdentity) => sourceIdentity + IdentitySuffix;

    internal static bool IsNativeArrayOwner(string owner) =>
        owner != null && (owner == "kotlin.Array" || BirTypeLowering.PrimArrayElem.ContainsKey(owner));

    internal static bool UsesNativeArrayObjectSlot(string owner, bool objectSlot) =>
        objectSlot && IsNativeArrayOwner(owner);

    static TypeNode RemapTypeVariables(TypeNode type, IReadOnlyDictionary<(string Scope, int Index), int> frame) =>
        TypedExecutableFrames.RewriteType(type, variable => frame.TryGetValue((variable.Scope, variable.I), out var index)
            ? new TypeNode.Tv("method", index) : null);

    // The hoisted declaration and its call descriptor use the same lexical move.
    internal static TypeNode RebindRule3Type(TypeNode type, int ownerArity) =>
        TypedExecutableFrames.RewriteType(type, variable => variable.Scope switch {
            "type" => new TypeNode.Tv("method", variable.I),
            "method" => new TypeNode.Tv("method", ownerArity + variable.I),
            _ => null,
        });

    // Source frame roles, not arity or names, identify each ordinary/storage
    // counterpart. The declaration and the Rule-3 call descriptor use one rule.
    internal static TypeNode ReceiverType(string owner, NullableRepresentationFrame frame,
        GenericRepresentationPolicy representations) => ReceiverType(new TypeNode.Fqn(owner), frame, representations);

    // The receiver keeps the owner's declaration scope; only its application is rebuilt from the frame.
    internal static TypeNode ReceiverType(TypeNode.Fqn owner, NullableRepresentationFrame frame,
        GenericRepresentationPolicy representations)
    {
        if (owner.Name == "kotlin.Array" && owner.DeclarationAssembly == null) return new TypeNode.Array(new TypeNode.Tv("type", 0));
        if (frame.SourceArity == 0) return owner with { Args = null };
        var source = Enumerable.Range(0, frame.SourceArity).Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray();
        TypeNode Argument(TypeNode type, NullableRepresentationFrame.Role role) =>
            frame.Variable((TypeNode.Tv)type, representations.ApplicationRole(owner, role));
        return owner with { Args = frame.Close(source,
            type => Argument(type, NullableRepresentationFrame.Role.Ordinary),
            type => Argument(type, NullableRepresentationFrame.Role.Nullable),
            type => Argument(type, NullableRepresentationFrame.Role.Storage),
            type => Argument(type, NullableRepresentationFrame.Role.NullableStorage),
            type => Argument(type, NullableRepresentationFrame.Role.Element),
            type => Argument(type, NullableRepresentationFrame.Role.NullableElement),
            type => Argument(type, NullableRepresentationFrame.Role.NonNullElement),
            type => Argument(type, NullableRepresentationFrame.Role.NonNull)) };
    }
}
