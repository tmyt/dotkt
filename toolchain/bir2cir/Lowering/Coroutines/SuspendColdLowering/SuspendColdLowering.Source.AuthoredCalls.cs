using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class SuspendColdLowering
{
    internal sealed partial class SourceFunGen
    {
        BirCallStatic CreateAuthoredStatic(SourceHelperCall request)
        {
            var selected = SelectAuthoredCall(request, isStatic: true);
            return new BirCallStatic {
                Target = BirStaticTarget.Kotlin(selected.Identity, owner: selected.Owner),
                Method = request.Method,
                TypeArgs = selected.Arguments, Sig = selected.Parameters,
                Args = request.Arguments, Ret = request.Result };
        }

        (TypeNode.Fqn Owner, string Identity, TypeNode[] Arguments, TypeNode[] Parameters) SelectAuthoredCall(
            SourceHelperCall request, bool isStatic)
        {
            var owner = request.Owner;
            var name = request.Method;
            var sourceParameters = request.Signature;
            var sourceArguments = request.TypeArguments ?? [];
            var sourceArity = sourceArguments.Length;
            NullableRepresentationFrame frame;
            TypeNode[] parameters;
            TypeNode.Fqn declaringOwner;
            string identity;
            if (_refs.OwnsStdlibRuntimeDeclaration(owner))
            {
                var matches = _module.HelperDeclarations.Where(entry => entry.Owner == owner
                    && entry.Method.Static.OrDefault() == isStatic
                    && (entry.Method.DeclarationSourceName.OrDefault() ?? entry.Method.Name.OrDefault()) == name
                    && (entry.Method.NullableRepresentationFrame.OrDefault()?.SourceArity
                        ?? entry.Method.TypeParams.OrEmpty().Length) == sourceArity
                    && entry.Signature.Parameters is { } declared && declared.Count == sourceParameters.Length
                    && declared.Select((parameter, index) => ReferenceMetadataIndex.SourceDeclarationDescribesCall(
                        parameter, sourceParameters[index])).All(match => match)).ToArray();
                if (matches.Length != 1)
                    throw new InvalidOperationException($"Compiler-authored helper '{owner}.{name}' has {matches.Length} exact local source declarations");
                declaringOwner = new TypeNode.Fqn(owner);
                var method = matches[0].Method;
                identity = method.DeclarationId.OrDefault();
                frame = method.NullableRepresentationFrame.OrDefault();
                parameters = method.Params.OrEmpty().Select(parameter => parameter.Type.OrDefault()).ToArray();
            }
            else
            {
                var helper = _refs.AuthoredKotlinHelper(owner, name, sourceArity, sourceParameters, isStatic);
                declaringOwner = new TypeNode.Fqn(owner) { KotlinAssembly = helper.DeclaringReference.AssemblyName };
                identity = helper.DeclarationId; frame = helper.NullableFrame; parameters = helper.ParamTypeNodes;
            }
            var arguments = frame == null ? sourceArguments : frame.Close(sourceArguments, type => type,
                type => NullableGenericErasure.EraseArgument(new TypeNode.Nullable(type), _isValueFqn),
                type => type, type => NullableGenericErasure.EraseArgument(new TypeNode.Nullable(type), _isValueFqn));
            return (declaringOwner, identity ?? throw new InvalidOperationException($"Helper '{owner}.{name}' has no declaration identity"),
                arguments.Select(BirGraphValue.CopyType).ToArray(),
                parameters.Select(BirTypeLowering.CanonicalPhysicalSlotType).Select(BirGraphValue.CopyType).ToArray());
        }

        IBirExpression CompanionFactoryCall(string semanticOwner, string method, TypeNode[] typeArgs,
            TypeNode[] signature, IBirExpression[] arguments, TypeNode result)
        {
            var request = new SourceHelperCall(semanticOwner, method, signature, arguments, result, typeArgs);
            if (!_refs.TryCompilerStdlibCompanionSingleton(semanticOwner, out var type, out var singleton))
                return CreateAuthoredStatic(request);

            var selected = SelectAuthoredCall(request with { Owner = type.Name }, isStatic: false);
            var target = new SelectedKotlinInstance(selected.Owner with { Args = type.Args }, selected.Identity, method);
            var receiver = new BirStaticFieldGet { OwnerType = ClrMemberResolution.ExactDeclaringOwner(singleton),
                Name = singleton.Name, Sty = type, FieldRef = singleton };
            return target.Call(receiver, selected.Parameters, arguments, result, virtualDispatch: false)
                with { TypeArgs = selected.Arguments };
        }
    }
}
