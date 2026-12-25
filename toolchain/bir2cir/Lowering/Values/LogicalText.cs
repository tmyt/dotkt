using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static class LogicalText
{
    internal static BirFileDeclaration ProjectGenericBounds(BirFileDeclaration file) =>
        (BirFileDeclaration)SourceConstraintErasure.Apply(file, ProjectBounds, includeEmptyBounds: false);

    static (TypeNode[] Retained, bool Changed) ProjectBounds(TypeNode[] bounds)
    {
        var physical = bounds.Where(bound => !IsLogical(bound)).ToArray();
        return (physical, physical.Length != bounds.Length);
    }

    internal static bool IsLogical(TypeNode bound) => bound switch {
        TypeNode.Fqn named => TypedCharSequenceIdentity.IsKotlinCharSequence(named)
            || TypedCharSequenceIdentity.IsPhysicalCharSequence(named) || IsAppendable(named),
        TypeNode.Nullable optional => IsLogical(optional.Of),
        _ => false,
    };

    internal static bool HasTextComponent(TypeNode type) => type switch {
        TypeNode.Array { SzArray: true, Rank: 1 } a => HasTextComponent(a.Elem),
        TypeNode.Projection p when p.Variance != "in" => HasTextComponent(p.Of),
        TypeNode.Nullable n => HasTextComponent(n.Of),
        TypeNode.Oblivious o => HasTextComponent(o.Of),
        _ => IsLogical(type),
    };

    static bool IsAppendable(TypeNode.Fqn type) => type.Name == "kotlin.text.Appendable"
        && type.Assembly == null && TypedCharSequenceIdentity.IsStdlibScope(type.KotlinAssembly);

    static readonly TypeNode.Fqn Object = new("System.Object");
    static readonly TypeNode.Fqn Int = new("System.Int32");
    static readonly TypeNode.Fqn Char = new("System.Char");

    // Native bindings that explicitly require a string own the conversion.
    internal static BirCallStatic NativeString(IBirExpression value) =>
        LocalRuntimeStaticCalls.KotlinCall("kotlin.LibraryKt", "toString",
            new TypeNode.Fn(false, new TypeNode.Fqn("kotlin.String"), [new TypeNode.Fqn("kotlin.Any")]),
            new TypeNode.Fqn("System.String"), [Object], value);

    internal static TypeNode Storage(TypeNode type) => SourceDeclarationSignature.RewriteType(type,
        named => IsLogical(named) ? Object : named);

    internal static void Lower(BirFileDeclaration file, ReferenceMetadataIndex refs, SupertypeGraph.NullableEdgeProjections edges)
    {
        var names = new BirTemporaryNames(file);
        BirGraphValue Walk(BirGraphValue node)
        {
            if (node is IBirExecutablePayload) return node;
            node.VisitOwnChildSlots((_, _, slot) => {
                var current = slot.Value;
                var rewritten = Walk(current);
                if (!ReferenceEquals(current, rewritten)) slot.Replace(rewritten);
            });
            var operation = node is BirCallInstance member && IsLogical(member.OwnerType.OrDefault());
            var check = node switch {
                BirIsInstance t => t.Type.OrDefault(),
                BirInstanceOrNull t => t.Type.OrDefault(),
                BirCast t => t.Type.OrDefault(),
                _ => null
            };
            var component = node switch {
                BirNewArray a => a.Elem.OrDefault(), BirNewArraySized a => a.Elem.OrDefault(),
                BirNewArrayInit a => a.Elem.OrDefault(), BirSpreadConcat a => a.Elem.OrDefault(),
                _ => null
            };
            node.RewriteOwnTypeFieldsInPlace((field, role, type) => {
                if (node is BirClassReference && type is TypeNode.Array) return type;
                // The array cast pass must see the same component as a reified test.
                if (check != null && field == "type" && HasTextComponent(check)) return type;
                if (role is BirGenericFrameRole.FrozenSourceFact or BirGenericFrameRole.StorageSourceType)
                    return type;
                if (IsLogical(type) && (field is "ownerType" or "interfaces" or "owner" ||
                    node is BirClassReference || field == "erasedTypeOperand")) return type;
                var storage = Storage(type);
                if (type is TypeNode.Fqn source && storage is TypeNode.Fqn physical
                    && !TypeNodeDataEquality.Equal(type, storage))
                {
                    // Keep the selected source application through this physical
                    // projection, including a nested text argument on an otherwise
                    // unrelated generic interface.
                    if (node is IBirTypeDeclaration owner && field is "base" or "interfaces")
                        edges.Record(owner.Name.Value, source, physical);
                    if (node is BirOverride edge && field == "owner")
                        edge.SourceOverrideApplication ??= source;
                }
                return storage;
            });
            if (HasTextComponent(component))
                return new BirValueBlock {
                    FreshArrayWitness = true, Type = new TypeNode.Array(Storage(component)),
                    Stmts = new IBirStatement[] { new BirExpressionStatement { Expr = new BirClassReference {
                        Type = component is TypeNode.Nullable n ? n.Of : component } } },
                    Result = E((IBirExpression)node)
                };
            if (operation) return Dispatch((BirCallInstance)node, refs, names);
            if (IsLogical(check)) return Check(node, check, refs, names);
            return node;
        }
        Walk(file);
    }

    static OptionalField<IBirExpression> E(IBirExpression value) => OptionalField<IBirExpression>.Of(value);

    internal enum CharacterSlot { Length, Get, SubSequence }

    internal static CharacterSlot? SelectedCharacterSlot(string identity) => identity switch {
        var id when id == SharedSyntheticSynthesis.CharSequenceSlotId("length") => CharacterSlot.Length,
        var id when id == SharedSyntheticSynthesis.CharSequenceSlotId("get") => CharacterSlot.Get,
        var id when id == SharedSyntheticSynthesis.CharSequenceSlotId("subSequence") => CharacterSlot.SubSequence,
        _ => null,
    };

    static BirGraphValue Dispatch(BirCallInstance call, ReferenceMetadataIndex refs, BirTemporaryNames names)
    {
        var owner = (TypeNode.Fqn)call.OwnerType.Value;
        var args = call.Args.OrEmpty();
        var selected = SelectedCharacterSlot(call.Target.TextSlot);
        (string helper, TypeNode result, TypeNode[] parameters) = selected switch {
            CharacterSlot.Length =>
                ("nativeLength", Int, new TypeNode[] { Object }),
            CharacterSlot.Get =>
                ("nativeChar", Char, [Object, Int]),
            CharacterSlot.SubSequence =>
                ("nativeSlice", Object, [Object, Int, Int]),
            _ => (null, null, null)
        };
        if (helper == null && IsAppendable(owner) && call.DeclarationId.OrDefault() is { } declaration
            && refs.SelectedSourceMemberName(declaration, owner.Name) == "append")
        {
            // Read the selected contract, never the shape of the operands.
            (helper, result, parameters) = refs.SelectedInstanceParameterSlots(declaration, owner.Name) switch {
                [TypeNode.Fqn { Name: "kotlin.Char" or "System.Char" }] => ("nativeAppendChar", Object, new TypeNode[] { Object, Char }),
                [_] => ("nativeAppendText", Object, [Object, Object]),
                [_, _, _] => ("nativeAppendRange", Object, [Object, Object, Int, Int]),
                _ => throw new InvalidOperationException("Missing selected Appendable declaration parameters")
            };
        }
        if (helper == null) return call;
        var name = names.Next("$textReceiver$");
        var argNames = args.Select(_ => names.Next("$textArgument$")).ToArray();
        BirLocal Read() => new() { Name = name, Sty = Object };
        var saves = new IBirStatement[args.Length + 1];
        saves[0] = new BirVariable { Name = name, Type = Object, Init = call.Recv };
        BirLocal ReadArg(int i) => new() { Name = argNames[i], Sty = parameters[i + 1] };
        var nativeArgs = new IBirExpression[args.Length + 1];
        nativeArgs[0] = Read();
        for (int i = 0; i < args.Length; i++)
        {
            saves[i + 1] = new BirVariable { Name = argNames[i], Type = parameters[i + 1], Init = E(args[i]) };
            args[i] = ReadArg(i);
            nativeArgs[i + 1] = ReadArg(i);
        }
        call.Recv = E(new BirCast { Type = owner, E = Read() });
        var native = LocalRuntimeStaticCalls.Call("DotKt.Runtime.CompilerServices.LogicalTextKt", helper, result,
            parameters, null, nativeArgs);
        return new BirValueBlock {
            Type = result, Stmts = saves, Result = new BirConditional {
                Type = result, Cond = new BirIsInstance { Type = owner, E = Read() },
                Then = call, Else = native
            }
        };
    }

    internal static BirGraphValue Check(BirGraphValue node, TypeNode type, ReferenceMetadataIndex refs, BirTemporaryNames names)
    {
        var input = node switch {
            BirIsInstance test => test.E,
            BirInstanceOrNull safe => safe.E,
            BirCast cast => cast.E,
            _ => throw new InvalidOperationException()
        };
        var owner = type is TypeNode.Nullable nullable ? nullable.Of : type;
        if (owner is TypeNode.Fqn item && TypedCharSequenceIdentity.IsKotlinCharSequence(item))
            owner = refs.CharSequenceRepresentation;
        var name = names.Next("$textCheck$");
        BirLocal Read() => new() { Name = name, Sty = Object };
        var boolean = new TypeNode.Fqn("System.Boolean");
        var result = node is BirIsInstance ? boolean : Object;
        IBirExpression Yes() => node is BirIsInstance ? new BirConstant { Type = boolean,
            Value = new BirLiteral.BooleanLiteral(true) } : Read();
        IBirExpression no = node switch {
            BirIsInstance => new BirConstant { Type = boolean, Value = new BirLiteral.BooleanLiteral(false) },
            BirInstanceOrNull => new BirConstant { Type = Object, Value = new BirLiteral.NullLiteral() },
            _ => new BirCast { Type = owner, E = Read() }
        };
        var types = new List<TypeNode> { owner, refs.PlatformTypeNode("System.Text.StringBuilder") };
        if (owner is TypeNode.Fqn nominal && !IsAppendable(nominal)) types.Add(new TypeNode.Fqn("System.String"));
        foreach (var classifier in types)
            no = new BirConditional { Type = result, Cond = new BirIsInstance { Type = classifier, E = Read() },
                Then = E(Yes()), Else = E(no) };
        if (node is BirIsInstance testNull && (testNull.NullMatches.OrDefault() || type is TypeNode.Nullable))
            no = new BirConditional { Type = boolean, Cond = new BirBinaryOperation { Op = "===", Lhs = Read(),
                Rhs = new BirConstant { Type = Object, Value = new BirLiteral.NullLiteral() } }, Then = E(Yes()), Else = E(no) };
        return new BirValueBlock { Type = result, Stmts = new IBirStatement[] {
            new BirVariable { Name = name, Type = Object, Init = input } }, Result = E(no) };
    }
}
