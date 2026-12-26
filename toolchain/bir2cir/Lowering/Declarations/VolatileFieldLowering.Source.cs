using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// IsVolatile is a CLR field/access fact. State the access prefix here, including
// constructed local generic fields; ilemit must not rediscover it from FieldInfo.
static partial class VolatileFieldLowering
{
    internal static void ApplyAll(IEnumerable<BirFileDeclaration> roots)
    {
        var volatileFields = new HashSet<FieldDefinitionIdentity>();
        foreach (var root in roots)
        {
            Collect(root.Fields.OrEmpty());
            foreach (var type in root.Types.OrEmpty()) Collect(type.Fields.OrEmpty());
        }
        foreach (var root in roots) Visit(root, Stamp, postorder: true);
        foreach (var root in roots) Visit(root, PropagatePointers);

        void Collect(IEnumerable<BirFieldDeclaration> declarations)
        {
            foreach (var field in declarations)
                if (field.Volatile.OrDefault() && field.LocalFieldDefinition is { } selected)
                    volatileFields.Add(selected);
        }
        void Set(BirGraphValue operation, BirMemberReference reference, Action stamp)
        {
            if (operation.LocalFieldDefinition is { } selected
                ? volatileFields.Contains(selected)
                : reference?.Kind.OrDefault() == MemberRefNode.Kinds.Field && IsVolatileSignature(reference.ReturnType.OrDefault()))
                stamp();
        }
        void Stamp(BirGraphValue node)
        {
            switch (node)
            {
                case BirFieldGet value: Set(value, value.MemberRef.OrDefault(), () => value.Volatile = true); break;
                case BirSetField value: Set(value, value.MemberRef.OrDefault(), () => value.Volatile = true); break;
                case BirFieldSetExpression value: Set(value, value.MemberRef.OrDefault(), () => value.Volatile = true); break;
                case BirStaticFieldGet value: Set(value, value.FieldRef.OrDefault(), () => value.Volatile = true); break;
                case BirStaticFieldSet value: Set(value, value.FieldRef.OrDefault(), () => value.Volatile = true); break;
                case BirLateinitGet value: Set(value, value.FieldRef.OrDefault(), () => value.Volatile = true); break;
                case BirPropertyGet value: Set(value, value.MemberRef.OrDefault(), () => value.Volatile = true); break;
                case BirPropertySet value: Set(value, value.MemberRef.OrDefault(), () => value.Volatile = true); break;
            }
        }
    }

    internal static bool IsVolatileSignature(TypeNode type)
    {
        while (type is TypeNode.Mod modifier)
        {
            if (modifier is { Req: true, M: TypeNode.Fqn { Name: "System.Runtime.CompilerServices.IsVolatile" } })
                return true;
            type = modifier.Of;
        }
        return false;
    }

    static void Visit(BirGraphValue node, Action<BirGraphValue> visit, bool postorder = false)
    {
        if (node == null || node is IBirExecutablePayload) return;
        if (!postorder) visit(node);
        node.VisitChildren(child => Visit(child, visit, postorder));
        if (postorder) visit(node);
    }

    // Preserve volatility through a local initialized from a selected field address.
    // The local identifies the pointer storage, not a transitive alias set.
    static void PropagatePointers(BirGraphValue node)
    {
        var body = node switch {
            BirFunctionDeclaration value when value.Params.HasValue && value.Body.HasValue => value.Body.Value,
            BirConstructor value when value.Params.HasValue && value.Body.HasValue => value.Body.Value,
            BirClosureDefinition value when value.Params.HasValue && value.Body.HasValue => value.Body.Value,
            BirNewSuspendLambda value when value.Params.HasValue && value.Body.HasValue => value.Body.Value,
            BirInlineLambda value when value.Params.HasValue && value.Body.HasValue => value.Body.Value,
            _ => null,
        };
        if (body == null) return;
        var pointers = new HashSet<BirLocalBinding>();
        foreach (var statement in body) Visit((BirGraphValue)statement, child => {
            if (child is BirVariable { Binding.HasValue: true, Init.HasValue: true } variable
                && variable.Init.Value is BirByRefOf { Inner.HasValue: true } address
                && Volatile((BirGraphValue)address.Inner.Value)) pointers.Add(variable.Binding.Value);
        });
        if (pointers.Count == 0) return;
        foreach (var statement in body) Visit((BirGraphValue)statement, child => {
            if (child is BirByRefLoad { Ptr.Value: BirLocal { Binding.HasValue: true } read } load && pointers.Contains(read.Binding.Value))
                load.Volatile = true;
            else if (child is BirByRefStore { Ptr.Value: BirLocal { Binding.HasValue: true } write } store && pointers.Contains(write.Binding.Value))
                store.Volatile = true;
        });
    }

    static bool Volatile(BirGraphValue value) => value switch {
        BirFieldGet node => node.Volatile.OrDefault(), BirSetField node => node.Volatile.OrDefault(),
        BirFieldSetExpression node => node.Volatile.OrDefault(), BirStaticFieldGet node => node.Volatile.OrDefault(),
        BirStaticFieldSet node => node.Volatile.OrDefault(), BirLateinitGet node => node.Volatile.OrDefault(),
        BirPropertyGet node => node.Volatile.OrDefault(), BirPropertySet node => node.Volatile.OrDefault(),
        BirByRefLoad node => node.Volatile.OrDefault(), BirByRefStore node => node.Volatile.OrDefault(),
        _ => false,
    };
}
