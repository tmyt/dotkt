using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class EnumIntrinsicLowering
{
    internal static void Apply(BirFileDeclaration file, ISet<string> richEnums, Func<string, SourceModuleIndex.Declaration?> select,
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
                if (richEnums.Contains(semantic.Name)) return RichEnumCall(semantic, operation, argumentValue);
                if (ReferencedRichEnumCall(semantic, operation, argumentValue, refs) is { } selected) return selected;
            }
            if (node is not BirCallStatic call || !call.TypeArgs.HasValue) return node;
            var selectedOperation = SelectedOperation(call, select);
            if (selectedOperation is not (Operation.Values or Operation.Parse)) return node;
            var identity = call.DeclarationId.OrDefault();
            var frame = identity == null ? null : methodFrames.GetValueOrDefault(identity) ?? refs.NullableMethodFrame(identity);
            var argument = SourceArgument(call.TypeArgs.Value, frame);
            if (argument == null) return node;
            var valueOfCall = selectedOperation == Operation.Parse;
            var arguments = call.Args.OrEmpty();
            if (arguments.Length != (valueOfCall ? 1 : 0)) return node;
            if (argument is TypeNode.Fqn rich)
            {
                var operation = valueOfCall ? "valueOf" : "values";
                var argumentValue = valueOfCall ? arguments[0] : null;
                if (richEnums.Contains(rich.Name)) return RichEnumCall(rich, operation, argumentValue);
                if (ReferencedRichEnumCall(rich, operation, argumentValue, refs) is { } selected) return selected;
            }
            return valueOfCall
                ? new BirEnumParse { Type = BirGraphValue.CopyType(argument),
                    Arg = OptionalField<IBirExpression>.Of((IBirExpression)((BirGraphValue)arguments[0]).DeepClone()) }
                : new BirEnumValues { Type = BirGraphValue.CopyType(argument) };
        }
    }

    static BirCallStatic ReferencedRichEnumCall(TypeNode.Fqn owner, string operation, IBirExpression argument,
        ReferenceMetadataIndex refs)
    {
        IBirExpression[] operands = argument is null ? [] : [argument];
        return refs.TryKotlinRichEnumStaticApi(owner.Name, operation, operands.Length, out _, out var selected)
            ? ClrMemberResolution.ExactStaticCall(null, refs, selected, owner, operands)
            : null;
    }

    // The selected declaration frame, not a use-site physical index, identifies the single source argument.
    static TypeNode SourceArgument(TypeNode[] arguments, NullableRepresentationFrame frame)
        => frame == null ? arguments.Length == 1 ? arguments[0] : null
            : frame.SourceArity == 1 && arguments.Length == frame.PhysicalArity
                ? arguments[frame.Variable(new TypeNode.Tv("method", 0), NullableRepresentationFrame.Role.Ordinary).I]
                : null;

    static BirCallStatic RichEnumCall(TypeNode owner, string method, IBirExpression valueOfArgument)
    {
        var valueOf = valueOfArgument != null;
        return new BirCallStatic {
            Owner = BirGraphValue.CopyType(owner), Method = method,
            Ret = valueOf ? BirGraphValue.CopyType(owner) : new TypeNode.Array(BirGraphValue.CopyType(owner)),
            Args = valueOf ? new[] { (IBirExpression)((BirGraphValue)valueOfArgument).DeepClone() } : Array.Empty<IBirExpression>(),
            Sig = valueOf ? new TypeNode[] { new TypeNode.Fqn("System.String") } : Array.Empty<TypeNode>(),
        };
    }
}
