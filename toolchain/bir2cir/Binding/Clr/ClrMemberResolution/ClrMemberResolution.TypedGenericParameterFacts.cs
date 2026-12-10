using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    // Echo<T>(T) can carry the opaque projected object unchanged. A slot such
    // as List<T> instead commits the invocation to the exact material T.
    internal static bool HasInvariantGenericUse(BirGraphValue call, int index, ReferenceMetadataIndex refs)
    {
        var selected = call switch {
            BirGenericStatic { MemberRef.HasValue: true } s => ReadLinkedGenericDeclaration(refs, s.MemberRef.Value),
            BirGenericInstance { MemberRef.HasValue: true } s => ReadLinkedGenericDeclaration(refs, s.MemberRef.Value),
            BirGenericStatic s when s.Type.OrDefault() is TypeNode.Fqn owner && s.ResolvedMemberParams.HasValue =>
                SelectedGenericProofDeclaration(null, owner, s.Method.Value, s.TypeArgs.Value.Length, false,
                    s.ResolvedMemberParams.Value, refs, nativeMethodKey: s.NativeMethodKey.OrDefault()),
            BirGenericInstance s when s.Type.OrDefault() is TypeNode.Fqn owner && s.ResolvedMemberParams.HasValue =>
                SelectedGenericProofDeclaration(null, owner, s.Method.Value, s.TypeArgs.Value.Length, true,
                    s.ResolvedMemberParams.Value, refs, nativeMethodKey: s.NativeMethodKey.OrDefault()),
            _ => null,
        };
        return selected != null && RequiresMaterialMethodArgument(selected, index);
    }

    internal static bool RequiresMaterialMethodArgument(System.Reflection.MethodInfo selected, int index)
    {
        var variables = selected.GetGenericArguments();
        bool Uses(Type type, Type variable, int direction, bool nested = false)
        {
            if (type == variable) return nested && direction <= 0;
            if (type.HasElementType) return Uses(type.GetElementType(), variable, 0, true);
            if (!type.IsGenericType) return false;
            var arguments = type.GetGenericArguments();
            var parameters = type.GetGenericTypeDefinition().GetGenericArguments();
            for (int i = 0; i < arguments.Length; i++)
            {
                var variance = parameters[i].GenericParameterAttributes & System.Reflection.GenericParameterAttributes.VarianceMask;
                var sign = variance switch {
                    System.Reflection.GenericParameterAttributes.Covariant => direction,
                    System.Reflection.GenericParameterAttributes.Contravariant => -direction,
                    _ => 0,
                };
                if (Uses(arguments[i], variable, sign, true)) return true;
            }
            return false;
        }
        // An argument can widen M to object under covariance. At a return the
        // conversion runs the other way. Invariance is absorbing at any depth.
        var seen = new HashSet<Type>();
        bool RequiresMaterial(Type v) => seen.Add(v) &&
            (Uses(selected.ReturnType, v, -1) || selected.GetParameters().Any(p => Uses(p.ParameterType, v, 1))
            || v.GetGenericParameterConstraints().Any(bound => bound.IsGenericParameter && variables.Contains(bound) && RequiresMaterial(bound)));
        return RequiresMaterial(variables[index]);
    }

    // These are the selected native MethodDef's physical CLR parameter facts,
    // not a Kotlin signature or a source-frame re-projection. The existing
    // metadata builder preserves declaration-relative owner/method variables,
    // all CLR special flags and absent unconstrained/variance fields.
    internal static BirTypeParameter[] SelectedMethodTypeParametersInPhysicalFrame(
        IReadOnlySet<string> bindingLocalTypes, TypeNode.Fqn owner, string name, int arity, bool instance, IReadOnlyList<TypeNode> parameters,
        ReferenceMetadataIndex refs, TypeNode[] parameterOwnerArguments = null, string nativeMethodKey = null)
        => SelectedGenericProofDeclaration(bindingLocalTypes, owner, name, arity, instance, parameters, refs, parameterOwnerArguments, nativeMethodKey)
            .GetGenericArguments().Select(refs.SelectedNativeTypeParameter).ToArray();

    internal static BirTypeParameter[] SelectedMethodTypeParametersInPhysicalFrame(IReadOnlySet<string> bindingLocalTypes, BirGenericStatic call, ReferenceMetadataIndex refs)
        => call.MemberRef.HasValue ? call._resolvedMethodTypeParams.OrDefault() ?? LinkedGenericParameters(refs, call.MemberRef.Value)
        : SelectedMethodTypeParametersInPhysicalFrame(bindingLocalTypes, call.Type.OrDefault(), call.Method.OrDefault(),
            call.TypeArgs.OrEmpty().Length, false, call.ResolvedMemberParams.OrDefault(), refs, call.NativeMethodKey.OrDefault());

    internal static BirTypeParameter[] SelectedMethodTypeParametersInPhysicalFrame(IReadOnlySet<string> bindingLocalTypes, BirGenericInstance call, ReferenceMetadataIndex refs)
        => call.MemberRef.HasValue ? call._resolvedMethodTypeParams.OrDefault() ?? LinkedGenericParameters(refs, call.MemberRef.Value)
        : SelectedMethodTypeParametersInPhysicalFrame(bindingLocalTypes, call.Type.OrDefault(), call.Method.OrDefault(),
            call.TypeArgs.OrEmpty().Length, true, call.ResolvedMemberParams.OrDefault(), refs, call.NativeMethodKey.OrDefault());

    static System.Reflection.MethodInfo ReadLinkedGenericDeclaration(ReferenceMetadataIndex refs, BirMemberReference selected)
        => refs.ResolveSelectedMethod(selected)
            ?? throw new InvalidOperationException($"Native generic proof cannot link selected method '{selected.Name.OrDefault()}' in '{selected.Assembly.OrDefault()}'");

    static BirTypeParameter[] LinkedGenericParameters(ReferenceMetadataIndex refs, BirMemberReference selected)
        => ReadLinkedGenericDeclaration(refs, selected).GetGenericArguments().Select(refs.SelectedNativeTypeParameter).ToArray();

    // Presence is an authored selection fact: [] selects a zero-parameter
    // MethodDef; absent/null never falls back to a unique name or generic arity.
    static BirTypeParameter[] SelectedMethodTypeParametersInPhysicalFrame(
        IReadOnlySet<string> bindingLocalTypes, TypeNode owner, string name, int arity, bool instance, IReadOnlyList<TypeNode> parameters, ReferenceMetadataIndex refs, string nativeMethodKey)
    {
        if (owner is not TypeNode.Fqn selected || parameters == null || parameters.Any(type => type == null))
            throw new InvalidOperationException("Native generic proof demand lacks its selected declaration descriptor");
        return SelectedMethodTypeParametersInPhysicalFrame(bindingLocalTypes, selected, name, arity, instance, parameters, refs, nativeMethodKey: nativeMethodKey);
    }
}
