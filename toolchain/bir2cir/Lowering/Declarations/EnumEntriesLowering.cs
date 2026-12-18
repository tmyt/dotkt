using System.Threading;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Author ordinary, declaration-bound stdlib calls before representation demand analysis.
// Keep the cold enumValues operation semantic until inline specialization has selected its enum type.
static class EnumEntriesLowering
{
    const string Owner = "kotlin.enums.EnumEntriesCacheKt";
    static int counter;

    public static BirGraphValue Apply(BirGraphValue node, Func<string, SourceModuleIndex.Declaration?> select,
        Func<SourceHelperCall, BirCallStatic> author, ReferenceMetadataIndex refs = null)
    {
        if (node is IBirExecutablePayload) return node;
        node.VisitChildSlots(child => child.Replace(Apply(child.Value, select, author, refs)));
        var enumType = node switch {
            BirEnumEntries access => access.Type.Value,
            BirCallStatic call when call.Args.OrDefault() is { Length: 0 }
                && call.TypeArgs.OrDefault() is [var selected]
                && EnumIntrinsicLowering.SelectedOperation(call, select) == EnumIntrinsicLowering.Operation.Entries => selected,
            _ => null,
        };
        if (enumType == null) return node;

        const string entries = "kotlin.enums.EnumEntries";
        var entriesType = refs?.CompileStdlibName != null && !refs.OwnsStdlibRuntimeDeclaration(entries)
            ? refs.SelectedStdlibKotlinType(entries, [enumType])
            : new TypeNode.Fqn(entries, [enumType]);
        var any = new TypeNode.Fqn("kotlin.Any");
        var anyN = new TypeNode.Nullable(any);
        var read = author(new(Owner, "cachedEnumEntries", [any], [new BirClassReference { Type = enumType }], anyN));
        var create = author(new(Owner, "getOrCreateEnumEntries", [any, new TypeNode.Array(new TypeNode.Tv("method", 0))],
            [new BirClassReference { Type = enumType }, new BirEnumValues { Type = enumType }], entriesType, [enumType]));
        var name = "__enumEntries$" + Interlocked.Increment(ref counter);
        return new BirValueBlock {
            Type = entriesType,
            Stmts = new IBirStatement[] { new BirVariable { Name = name, Type = anyN, Init = read } },
            Result = new BirConditional {
                Cond = new BirObjectEquals {
                    Lhs = new BirLocal { Name = name },
                    Rhs = new BirConstant { Type = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Nothing")),
                        Value = OptionalField<BirLiteral>.Null },
                },
                Then = create,
                Else = new BirCast { Type = entriesType, E = new BirLocal { Name = name } },
            },
        };
    }

    internal static void SelfTest()
    {
        var parameter = new TypeNode.Tv("method", 0);
        BirCallStatic Call(string id) => new() {
            Target = BirStaticTarget.Kotlin(id, owner: OptionalField<TypeNode>.Null, calleeOwner: new TypeNode.Fqn("kotlin.enums.EnumEntriesKt")),
            Method = "enumEntries", Sig = Array.Empty<TypeNode>(),
            TypeArgs = new TypeNode[] { parameter }, Args = Array.Empty<IBirExpression>(),
        };
        SourceModuleIndex.Declaration? Select(string id) => id switch {
            "selected" => new("kotlin.enums.EnumEntriesKt", "enumEntries", 0, true),
            "provider" => new("kotlin.enums.EnumEntriesKt", "enumEntries", 1, true),
            _ => null,
        };
        var bound = new List<BirCallStatic>();
        BirCallStatic Bind(SourceHelperCall request)
        {
            var call = new SourceHelperBinder.Selected(new TypeNode.Fqn(request.Owner), request.Method, request.Method, request.Result)
                .Call(request.Signature, request.Arguments, request.Result, request.TypeArguments);
            bound.Add(call);
            return call;
        }
        var intrinsic = Apply(Call("selected"), Select, Bind);
        if (intrinsic is not BirValueBlock block || bound.Count != 2
            || bound[0].Method.OrDefault() != "cachedEnumEntries"
            || bound[1].Method.OrDefault() != "getOrCreateEnumEntries"
            || bound[1].TypeArgs.Value[0] != parameter
            || bound[1].Args.Value[1] is not BirEnumValues values || values.Type.OrDefault() != parameter
            || block.Result.OrDefault() is not BirConditional conditional
            || conditional.Then.OrDefault() is not BirCallStatic then || then.Args.Value[1] is not BirEnumValues)
            throw new InvalidOperationException("Enum entries lost its lazy cache or source-generic helper binding");
        var shadow = Call("namesake");
        if (!ReferenceEquals(Apply(shadow, Select, _ => throw new InvalidOperationException("A user enumEntries function became an intrinsic")), shadow))
            throw new InvalidOperationException("A user enumEntries function was rewritten");
        var overload = Call("provider");
        if (!ReferenceEquals(Apply(overload, Select, _ => throw new InvalidOperationException("The enumEntries provider overload was rewritten")), overload))
            throw new InvalidOperationException("The selected enum entries provider was replaced");
        var enumType = new TypeNode.Fqn("probe.Enum") { Assembly = "Probe" };
        var property = new BirCallStatic {
            Target = BirStaticTarget.Kotlin("ordinary-property", ownerType: enumType),
            Method = "entries", Prop = "get",
            Args = Array.Empty<IBirExpression>(), Ret = new TypeNode.Fqn("kotlin.enums.EnumEntries", [enumType]) };
        if (!ReferenceEquals(Apply(property, Select, Bind), property)
            || Apply(new BirEnumEntries { Type = enumType }, Select, Bind) is not BirValueBlock)
            throw new InvalidOperationException("Enum entries must follow the selected synthetic declaration, not the call shape");
        Console.WriteLine("[enum entries] self-test OK (lazy cache, source frame, intrinsic identity, provider overload)");
    }
}
