using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    // The selected declaration supplies the slots; these writers neither search
    // again nor change the caller's owning argument occurrences.
    internal static void StampNativeDelegateArgumentTargets(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, IBirExpression[] arguments,
        TypeNode[] methodArguments, MethodBase target, TypeNode[] ownerArguments)
    {
        if (arguments == null || !CanCloseNativeDelegateArguments(target, methodArguments)) return;
        var parameters = target.GetParameters();
        if (arguments.Length != parameters.Length) return;
        for (var index = 0; index < arguments.Length; index++)
            if (arguments[index] is BirGraphValue argument)
                MarkDelegateSlot(argument, CloseDelegateArgumentSlot(ClrDeclarationMatching.RefTypeOf(bindingReferences, bindingLocalTypes, parameters[index].ParameterType, scoped: true),
                    ownerArguments, methodArguments), bindingReferences, bindingLocalTypes);
    }

    static bool CanCloseNativeDelegateArguments(MethodBase target, TypeNode[] arguments)
        // A leftover callee variable must never be read as a caller variable.
        => arguments != null && !arguments.Any(type => type == null)
            && (target is not MethodInfo { IsGenericMethodDefinition: true } method
                || arguments.Length == method.GetGenericArguments().Length);

    internal static OptionalField<BirTypeParameter[]> NativeResolvedMethodTypeParameters(
        MethodInfo target, int argumentCount, ReferenceMetadataIndex refs)
    {
        var parameters = ResolvedMethodTypeParameters(target, argumentCount);
        return parameters == null ? default : OptionalField<BirTypeParameter[]>.Of(
            parameters.Select(parameter => ReferenceMetadataReader.GenericParamSourceDeclaration(parameter, refs)).ToArray());
    }
}
