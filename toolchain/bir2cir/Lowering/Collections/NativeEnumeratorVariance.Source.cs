using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ReverseEnumeratorBridgeSynthesis
{
    const string NativeCursorName = "dotkt$EnumeratorOverNativeCursor";

    // Variant Kotlin enumerators can retain a CLR value-type element behind an object slot.
    // Preserve the cursor (including its position) when its exact CLR view already exists.
    internal static IBirExpression AdaptNativeCursor(IBirExpression input, TypeNode.Fqn target, Action demand,
        ReferenceMetadataIndex refs)
    {
        demand();
        var capture = new BirVariable { Type = new TypeNode.Fqn("System.Object"), Init = E(input) };
        BirLocal Local() => new() { Binding = capture.Binding };
        var raw = ClrMemberResolution.CompilerCoreInterfaceOwner(refs, new TypeNode.Fqn(IEnumerator));
        var obj = new TypeNode.Fqn("System.Object");
        var typed = BirGraphValue.CopyType(target);
        return new BirValueBlock {
            Stmts = new IBirStatement[] { capture },
            Type = typed, Result = new BirConditional {
                Type = typed, Cond = new BirObjectEquals { Lhs = Local(), Rhs = new BirConstant { Type = obj, Value = new BirLiteral.NullLiteral() } },
                Then = new BirConstant { Type = typed, Value = new BirLiteral.NullLiteral() },
                Else = new BirConditional {
                    Type = typed, Cond = new BirIsInstance { Type = typed, E = E(Local()) },
                    Then = new BirCast { Type = typed, E = E(Local()) },
                    Else = new BirNew { Type = Constructed(NativeCursorName, BirGraphValue.CopyType(target.Args[0])),
                        ArgTypes = new TypeNode[] { raw }, Args = new IBirExpression[] { new BirCast { Type = raw, E = E(Local()) } }, LocalCtorIndex = 0 },
                },
            },
        };
    }

    internal static BirClassDefinition NativeCursorType(ReferenceMetadataIndex refs)
    {
        TypeNode.Fqn CoreFace(TypeNode.Fqn owner) => ClrMemberResolution.CompilerCoreInterfaceOwner(refs, owner);
        var raw = CoreFace(new TypeNode.Fqn(IEnumerator));
        var generic = CoreFace(Constructed(IEnumeratorT, Tv0));
        var obj = new TypeNode.Fqn("System.Object");
        var boolean = new TypeNode.Fqn("System.Boolean");
        var none = new TypeNode.Fqn("void");
        var disposable = CoreFace(new TypeNode.Fqn(IDisposable));
        var source = new BirFieldDeclaration { Name = "_source", Type = raw, Vis = "private", InitOnly = true };
        var sourceInput = new BirParameter { Name = "source", Type = raw };
        TypeNode Self() => Constructed(NativeCursorName, Tv0);
        IBirExpression Cursor() => LocalFieldDefinitions.Select(new BirFieldGet {
            OwnerType = Self(), Recv = E(new BirThis()), Name = source.Name,
        }, source);
        BirCallInstance Call(TypeNode.Fqn owner, string name)
        {
            var call = ClrMemberResolution.CompilerCoreInstanceCall(refs, owner, name, Cursor(), [], []);
            if (owner != raw) call.Recv = E(new BirCast { Type = call.OwnerType.Value, E = call.Recv });
            return call;
        }
        BirFunctionDeclaration Slot(string name, BirMethodImpl slot, IBirExpression value)
        {
            var member = slot.Member.Value;
            var result = slot.Ret.Value;
            var method = SourceMethod(name, name == member ? "public" : "private", BirGraphValue.CopyType(result),
                result == none ? [new BirExpressionStatement { Expr = E(value) }] : [SourceReturn(value)], result != none);
            method.Generated = true;
            if (member == "get_Current") method.SpecialName = true;
            method.ClrInterfaceImpls = new[] { slot };
            return method;
        }
        BirFunctionDeclaration Forward(TypeNode.Fqn owner, string name, string member, TypeNode result)
        {
            var selected = Call(owner, member);
            return Slot(name, SelectedCallSlot(selected, result), selected);
        }
        return new BirClassDefinition {
            Name = NativeCursorName, Kind = "class", Generated = true, Abstract = false, Final = true,
            BeforeFieldInit = true, Vis = "internal", TypeParams = new[] { new BirTypeParameter { Name = "T" } },
            Base = OptionalField<TypeNode>.Null, Interfaces = new TypeNode[] { generic, raw, disposable },
            Fields = new[] { source },
            Ctors = new[] { new BirConstructor { Params = new[] { sourceInput }, Vis = "public",
                BaseArgs = OptionalField<IBirExpression[]>.Null, ThisArgs = OptionalField<IBirExpression[]>.Null,
                Body = new IBirStatement[] { LocalFieldDefinitions.Select(new BirSetField {
                    OwnerType = Self(), Recv = E(new BirThis()), Name = source.Name,
                    Value = E(new BirLocal { Binding = sourceInput.Binding }),
                }, source) } } },
            Methods = new[] {
                Forward(raw, "MoveNext", "MoveNext", boolean),
                Slot("get_Current", ClrMemberResolution.CompilerCoreNullaryInterfaceSlot(refs, generic, "get_Current", Tv0),
                    new BirCast { Type = Tv0, E = E(Call(raw, "get_Current")) }),
                Forward(raw, NonGenericCurrentName, "get_Current", obj),
                Forward(raw, "Reset", "Reset", none),
                Forward(disposable, "Dispose", "Dispose", none),
            },
        };
    }
}
