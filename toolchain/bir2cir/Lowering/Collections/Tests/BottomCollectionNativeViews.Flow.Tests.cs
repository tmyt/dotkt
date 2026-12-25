using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class BottomCollectionNativeViews
{
    static void OpaqueFlowSelfTest(ReferenceMetadataIndex refs)
    {
        var native = Face(Collection, Face("System.Nullable`1", Int));
        var canonical = Face(Collection, Obj);
        // Reader-level declaration facts; actual native metadata, lowering and
        // runtime behavior are exercised by the interop fixture separately.
        BirNativeStatic Read() => new() { Type = Face("NativeBoundary"), Method = "Read", Ret = canonical,
            ResolvedMemberReturn = native, MemberRef = new BirMemberReference { DeclaringType = Face("NativeBoundary"),
                Name = "Read", ReturnType = native, ParameterTypes = Array.Empty<TypeNode>() } };
        static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException("Opaque collection result flow: " + message); }
        var unrelated = Read();
        PlanOpaqueCollectionOperand(refs, new BirCallStatic {
            Target = BirStaticTarget.Lowered(Face("Source")),
            Method = "Remember", Ret = Obj, Args = new IBirExpression[] { unrelated } });
        Require(unrelated.OpaqueCollectionResult == null && unrelated.Ret.Value == canonical,
            "an ordinary call argument acquired result-flow permission");

        var producer = Read();
        var slot = new BirVariable { Name = "value", Type = canonical, Init = producer };
        var checkedRead = new BirLocal { Binding = slot.Binding, Sty = canonical };
        var resultRead = new BirLocal { Binding = slot.Binding, Sty = canonical };
        var condition = new BirObjectEquals { Lhs = checkedRead, Rhs = new BirConstant { Type = Obj, Value = new BirLiteral.NullLiteral() } };
        var branch = new BirConditional { Type = canonical, Cond = condition, Then = resultRead,
            Else = new BirThrowExpression { Value = new BirConstant { Type = Obj, Value = new BirLiteral.NullLiteral() } } };
        var block = new BirValueBlock { Type = canonical, Stmts = new IBirStatement[] { slot }, Result = branch };
        PlanOpaqueCollectionOperand(refs, block);
        Require(slot.Type.Value == Obj && block.Type.Value == Obj && branch.Type.Value == Obj
            && producer.Ret.Value == native && producer.OpaqueCollectionResult == native
            && checkedRead.Sty.Value == Obj && resultRead.Sty.Value == Obj
            && ReferenceEquals(slot.Init.Value, producer) && ReferenceEquals(branch.Cond.Value, condition),
            "null-check/result staging lost its actual producer, storage or control flow");

        var blocked = Read();
        var escaped = new BirVariable { Name = "value", Type = canonical, Init = blocked };
        var escapingBlock = new BirValueBlock { Stmts = new IBirStatement[] { escaped,
            new BirExpressionStatement { Expr = new BirCallStatic { Method = "Remember", Ret = Obj,
                Args = new IBirExpression[] { new BirLocal { Binding = escaped.Binding } } } } }, Result = new BirLocal { Binding = escaped.Binding } };
        PlanOpaqueCollectionOperand(refs, escapingBlock);
        Require(blocked.OpaqueCollectionResult == null && escaped.Type.Value == canonical,
            "an escaping non-result use was silently rebound");

        var sharedProducer = Read();
        var sharedSlot = new BirVariable { Name = "shared", Type = canonical, Init = sharedProducer };
        var transparent = new BirValueBlock { TransparentScope = true, Type = canonical,
            Stmts = new IBirStatement[] { sharedSlot }, Result = new BirLocal { Binding = sharedSlot.Binding, Sty = canonical } };
        var outsideRead = new BirLocal { Binding = sharedSlot.Binding, Sty = canonical };
        var enclosing = new BirBlock { Body = new IBirStatement[] {
            new BirExpressionStatement { Expr = transparent },
            new BirExpressionStatement { Expr = new BirCallStatic { Method = "Consume", Ret = Obj,
                Args = new IBirExpression[] { outsideRead } } } } };
        PlanOpaqueCollectionOperand(refs, transparent);
        Require(sharedProducer.OpaqueCollectionResult == null && sharedSlot.Type.Value == canonical
            && outsideRead.Sty.Value == canonical
            && ReferenceEquals(((BirExpressionStatement)enclosing.Body.Value[0]).Expr.Value, transparent),
            "a transparent prefix storage escaped the operand's ownership boundary");

        // Transparency itself does not forbid the conversion. An actual outer
        // expression scope contains all reads and owns the original local.
        var ownedProducer = Read();
        var ownedSlot = new BirVariable { Name = "owned", Type = canonical, Init = ownedProducer };
        var ownedPrefix = new BirValueBlock { TransparentScope = true, Type = canonical,
            Stmts = new IBirStatement[] { ownedSlot }, Result = new BirLocal { Binding = ownedSlot.Binding, Sty = canonical } };
        var ownedBlock = new BirValueBlock { Type = canonical, Stmts = Array.Empty<IBirStatement>(), Result = ownedPrefix };
        PlanOpaqueCollectionOperand(refs, ownedBlock);
        Require(ownedProducer.OpaqueCollectionResult == native && ownedSlot.Type.Value == Obj
            && ownedBlock.Type.Value == Obj && ownedPrefix.Type.Value == Obj,
            "a transparent result prefix lost its actual enclosing expression scope");

        var outer = Read(); var inner = Read();
        var outerSlot = new BirVariable { Name = "same", Type = canonical, Init = outer };
        var innerSlot = new BirVariable { Name = "same", Type = canonical, Init = inner };
        var shadow = new BirValueBlock { Stmts = new IBirStatement[] { outerSlot,
            new BirExpressionStatement { Expr = new BirValueBlock { Stmts = new IBirStatement[] { innerSlot }, Result = new BirLocal { Binding = innerSlot.Binding } } } },
            Result = new BirLocal { Binding = outerSlot.Binding } };
        PlanOpaqueCollectionOperand(refs, shadow);
        Require(outer.OpaqueCollectionResult == native && outerSlot.Type.Value == Obj
            && inner.OpaqueCollectionResult == null && innerSlot.Type.Value == canonical,
            "shadowed expression-local declarations were conflated");

        var source = new BirParameter { Name = "input", Type = Obj };
        var exactCast = new BirCast { Type = canonical, ExactNativeCollectionTarget = native, E = new BirLocal { Binding = source.Binding } };
        var method = new BirFunctionDeclaration { Name = "NoStdlib", Ret = canonical,
            Params = new[] { source }, Body = new IBirStatement[] { new BirReturn { Value = exactCast } } };
        var root = new BirFileDeclaration { FileClass = "NoStdlib", Methods = new[] { method } };
        TypedPhysicalValueCoercion.ApplyAll(new HashSet<string>(), new PhysicalDelegateDeclarations(),
            new Dictionary<string, string>(), new[] { root }, () => new BirConstant { Type = Obj, Value = new BirLiteral.NullLiteral() },
            _ => false, references: ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location }));
        Require(!exactCast.ExactNativeCollectionTarget.IsPresent,
            "a native-only compilation retained an unconsumed optional view target");
    }
}
