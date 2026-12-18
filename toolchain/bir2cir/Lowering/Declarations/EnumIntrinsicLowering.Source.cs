using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class EnumIntrinsicLowering
{
    internal static void Apply(BirFileDeclaration file, IReadOnlyDictionary<string, LocalRichEnumApis> richEnums,
        Func<string, SourceModuleIndex.Declaration?> select,
        ReferenceMetadataIndex refs, IReadOnlyDictionary<string, NullableRepresentationFrame> methodFrames)
    {
        Walk(file);
        BirGraphValue Walk(BirGraphValue node)
        {
            if (node == null || node is IBirExecutablePayload) return node;
            node = Rewrite(node);
            node.VisitChildSlots(slot => slot.Replace(Walk(slot.Value)));
            return node;
        }
        BirGraphValue Rewrite(BirGraphValue node)
        {
            if (node is BirCallStatic { TypeArgs.HasValue: true } call)
            {
                var intrinsic = SelectedOperation(call, select);
                if (intrinsic is Operation.Values or Operation.Parse)
                {
                    var id = call.DeclarationId.Value;
                    var frame = methodFrames.GetValueOrDefault(id) ?? refs.NullableMethodFrame(id);
                    var argument = SourceArgument(call.TypeArgs.Value, frame);
                    var valueOf = intrinsic == Operation.Parse;
                    var arguments = call.Args.OrEmpty();
                    if (argument == null || arguments.Length != (valueOf ? 1 : 0)) return node;
                    node = valueOf
                        ? new BirEnumParse { Type = BirGraphValue.CopyType(argument),
                            Arg = OptionalField<IBirExpression>.Of((IBirExpression)((BirGraphValue)arguments[0]).DeepClone()) }
                        : new BirEnumValues { Type = BirGraphValue.CopyType(argument) };
                }
            }
            var semantic = node switch {
                BirEnumValues values => values.Type.OrDefault() as TypeNode.Fqn,
                BirEnumParse parse => parse.Type.OrDefault() as TypeNode.Fqn,
                _ => null,
            };
            if (semantic != null)
            {
                var parse = node as BirEnumParse;
                var argumentValue = parse?.Arg.OrDefault();
                var operation = parse is null ? "values" : "valueOf";
                if (semantic.DeclarationAssembly == null && richEnums.TryGetValue(semantic.Name, out var local))
                    return RichEnumCall(semantic, parse == null ? local.Values : local.Parse, argumentValue);
                if (ReferencedRichEnumCall(semantic, operation, argumentValue, refs) is { } selected) return selected;
            }
            return node;
        }
    }

    static BirCallStatic ReferencedRichEnumCall(TypeNode.Fqn owner, string operation, IBirExpression argument,
        ReferenceMetadataIndex refs)
    {
        IBirExpression[] operands = argument is null ? [] : [argument];
        return refs.KotlinRichEnumStaticApi(owner, operation, operands.Length) is { } selected
            ? ClrMemberResolution.ExactStaticCall(null, refs, selected, owner, operands)
            : null;
    }

    // The selected declaration frame, not a use-site physical index, identifies the single source argument.
    static TypeNode SourceArgument(TypeNode[] arguments, NullableRepresentationFrame frame)
        => frame == null ? arguments.Length == 1 ? arguments[0] : null
            : frame.SourceArity == 1 && arguments.Length == frame.PhysicalArity
                ? arguments[frame.Variable(new TypeNode.Tv("method", 0), NullableRepresentationFrame.Role.Ordinary).I]
                : null;

    static BirCallStatic RichEnumCall(TypeNode owner, BirFunctionDeclaration method, IBirExpression valueOfArgument)
    {
        IBirExpression[] operands = valueOfArgument is null ? [] : [(IBirExpression)((BirGraphValue)valueOfArgument).DeepClone()];
        return new BirCallStatic {
            Target = BirStaticTarget.Kotlin(method.DeclarationId, owner: BirGraphValue.CopyType(owner)), Method = method.Name,
            Ret = BirGraphValue.CopyType(method.Ret.Value),
            Args = operands,
            Sig = method.Params.OrEmpty().Select(FunctionSignatureIdentity.SignatureType).Select(BirGraphValue.CopyType).ToArray(),
        };
    }
}
