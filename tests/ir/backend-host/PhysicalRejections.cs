using DotKt.Bir;

// These consumers must compile against the real projected declarations. Each
// file is an independent application of the *same* reference snapshot; a
// failure in kotc, input decoding or an unrelated binding is not a pass.
internal static class PhysicalRejections
{
    public static void Verify(string directory, string references)
    {
        using var session = Bir2Cir.CreateSession(new BirLoweringOptions {
            CompileReferences = references.Split(';', StringSplitOptions.RemoveEmptyEntries),
        });

        void Reject(string source, string diagnostic, string? owner = null)
        {
            var input = BirBuffer.Read(Path.Combine(directory, source + ".bir.json"));
            try {
                session.Lower([input]);
            }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException) {
                if (ex.Message.Contains(diagnostic, StringComparison.Ordinal) &&
                    (owner == null ||
                     ex.Message.StartsWith("bir2cir: CLR generic constraint violation:", StringComparison.Ordinal) &&
                     ex.Message.Contains(owner, StringComparison.Ordinal)))
                    return;
                throw new InvalidOperationException($"Unexpected lowering diagnostic for {source}: {ex.Message}", ex);
            }
            throw new InvalidOperationException($"{source} reached CIR instead of reporting {diagnostic}");
        }

        void Constraint(string name, string owner, string requirement) =>
            Reject($"invalid-{name}-constraint", requirement, owner);

        Reject("invalid-structural-iterator", "yields a value that cannot be boxed by a Kotlin Iterator");
        Reject("invalid-open-structural-iterator", "yields a value that cannot be boxed by a Kotlin Iterator");
        Reject("invalid-abstract-super-iterator", "has no concrete selected CLR factory");
        Reject("invalid-pointer-generic", "cannot occupy a CLR generic argument");
        Reject("invalid-pointer-star", "has no exact CLR pointee signature");
        Reject("invalid-pointer-function", "cannot occupy a CLR generic argument");
        Reject("invalid-pointer-safe-cast", "native data-pointer value requires its exact signature");
        Reject("invalid-pointer-safe-value", "native data-pointer value requires its exact signature");
        Reject("invalid-pointer-runtime-class", "native data-pointer value requires its exact signature");
        Constraint("class", "ReferenceConstraintBox", "reference type");
        Constraint("struct", "StructConstraintBox", "value type");
        Constraint("enum", "EnumConstraintBox", "enum type");
        Constraint("new", "FreshConstraintBox", "parameterless constructor");
        Constraint("new-alias", "FreshConstraintBox", "parameterless constructor");
        Constraint("nested-class", "ReferenceConstraintBox", "reference type");
        Constraint("member-class", "MemberConstraintApi.Reference", "reference type");
        Constraint("member-struct", "MemberConstraintApi.Struct", "value type");
        Constraint("member-enum", "MemberConstraintApi.Enum", "enum type");
        Constraint("member-new", "MemberConstraintApi.Fresh", "parameterless constructor");
        Constraint("member-open-class", "MemberConstraintApi.Reference", "reference type");
        Constraint("member-extension-struct", "WidgetExtensions.ConstrainedValue", "value type");
        Constraint("member-unmanaged", "MemberConstraintApi.Unmanaged", "value type");
        Constraint("member-static-delegate", "MemberConstraintApi.Struct", "value type");
        Constraint("member-bound-delegate", "MemberConstraintHost.Struct", "value type");
        Constraint("member-inherited-class", "IMemberConstraintSlot.Reference", "reference type");
        Constraint("member-constrained-class", "IMemberConstraintSlot.Reference", "reference type");
    }
}
