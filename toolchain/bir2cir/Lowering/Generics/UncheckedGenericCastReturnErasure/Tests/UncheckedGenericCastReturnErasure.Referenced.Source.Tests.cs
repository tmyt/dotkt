using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class UncheckedGenericCastReturnErasure
{
    static void SelfTestReferencedUses()
    {
        static void Require(bool condition, string reason)
        { if (!condition) throw new InvalidOperationException("Typed referenced unchecked return: " + reason); }
        var text = new TypeNode.Fqn("kotlin.String");
        var erased = new TypeNode.Fqn("object");
        var methodVariable = new TypeNode.Tv("method", 0);
        var ownerVariable = new TypeNode.Tv("type", 0);
        var metadata = new ReferenceDotKtMetadata();
        metadata.Member("Producer", new("Producer", "read", 0, null, false, true,
            ReturnType: erased, MethodArity: 1, KotlinReturnType: methodVariable, DeclarationId: "read-id"));
        metadata.Member("Producer", new("Producer", "read", 0, null, false, true,
            ReturnType: text, MethodArity: 1, KotlinReturnType: text, DeclarationId: "sibling-id"));
        metadata.Member("Owner", new("Owner", "readOwner", 0, null, false, false,
            ReturnType: erased, KotlinReturnType: ownerVariable, DeclarationId: "owner-id"));
        metadata.Member("Owner", new("Owner", "getItem", 0, null, false, false,
            KotlinReturnType: ownerVariable, ReturnTypeNode: erased, AccessorKind: "get", DeclarationId: "item-id"));
        var references = ReferenceMetadataIndex.DefaultDemandTestIndex(metadata);
        // Both owners are declarations of the referenced "default-demand" assembly, so they carry its scope.
        static TypeNode.Fqn Referenced(string name, TypeNode[] args = null) => new(name, args) { KotlinAssembly = "default-demand" };
        BirCallStatic Read() => new() { Method = "read", Target = BirStaticTarget.Kotlin("read-id", owner: Referenced("Producer")),
            TypeArgs = new TypeNode[] { text }, Args = Array.Empty<IBirExpression>(), Sty = text };
        var nested = Read();
        var outer = new BirCallStatic { Method = "consume", Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Other")),
            Args = new IBirExpression[] { nested }, Ret = erased };
        var ordinary = Read(); ordinary.Ret = OptionalField<TypeNode>.Null;
        var existing = Read(); existing.Ret = erased;
        var noSelection = Read(); noSelection.Target = noSelection.Target.ConsumeDeclaration();
        var sibling = Read(); sibling.Target = sibling.Target.WithDeclarationId("sibling-id");
        var selectedOwner = Read(); selectedOwner.Target = selectedOwner.Target.WithOwnerType(new TypeNode.Fqn("Other"));
        selectedOwner.Target = selectedOwner.Target.WithCalleeOwner(Referenced("Producer"));
        var unit = Read(); unit.Sty = new TypeNode.Fqn("kotlin.Unit");
        var owner = Referenced("Owner", new TypeNode[] { text });
        var member = new BirCallInstance { Method = "readOwner", Target = BirInstanceTarget.Kotlin(owner, "owner-id"),
            Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = owner }, Args = Array.Empty<IBirExpression>(), Sty = text };
        var getter = new BirCallInstance { Method = "getItem", Target = BirInstanceTarget.Kotlin(owner, "item-id"),
            PropertyName = "item", PropertyAccessor = "get", Args = Array.Empty<IBirExpression>(),
            Recv = new BirLocal { Binding = new BirLocalBinding(), Sty = owner }, Sty = text, Ret = ownerVariable };
        var wrongGetter = (BirCallInstance)getter.DeepClone(); wrongGetter.Target = wrongGetter.Target.WithDeclarationId("other-id");
        IBirExpression[] expressions = { outer, ordinary, existing, noSelection, sibling, selectedOwner, unit, member, getter, wrongGetter };
        var body = expressions.Select(expression => (IBirStatement)new BirExpressionStatement {
            Expr = OptionalField<IBirExpression>.Of(expression) }).ToArray();
        var method = new BirFunctionDeclaration { Name = "use", Body = body };
        var file = new BirFileDeclaration { Methods = new[] { method } };
        ApplyReferenced(file, references);
        Require(ReferenceEquals(file.Methods.Value[0], method) && ReferenceEquals(method.Body.Value, body)
            && ReferenceEquals(outer.Args.Value[0], nested) && nested.Ret.Value == text && ordinary.Ret.Value == text,
            "nested actual calls/null return did not receive the producing declaration's result");
        Require(existing.Ret.Value == erased && !selectedOwner.Ret.IsPresent && !unit.Ret.IsPresent
            && !noSelection.Ret.IsPresent && !sibling.Ret.IsPresent,
            "an existing result, higher-priority owner or ignored Unit result was overwritten");
        Require(member.Ret.Value == text && getter.Ret.Value == text && wrongGetter.Ret.Value == ownerVariable
            && getter.Sty.Value == text && getter.OwnerType.Value == owner,
            "selected method/owner frame or exact getter identity changed");
        ApplyReferenced(file, references);
        Require(nested.Ret.Value == text && getter.Ret.Value == text && ReferenceEquals(method.Body.Value, body),
            "reapplying the referenced capability changed continuing occurrences");
    }
}
