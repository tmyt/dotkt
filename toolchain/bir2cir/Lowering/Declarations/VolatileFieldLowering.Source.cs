using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// IsVolatile is a CLR field/access fact. State the access prefix here, including
// constructed local generic fields; ilemit must not rediscover it from FieldInfo.
static partial class VolatileFieldLowering
{
    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs)
    {
        var localOwners = new HashSet<string>(StringComparer.Ordinal);
        var volatileFields = new HashSet<FieldDefinitionIdentity>();
        foreach (var root in roots)
        {
            Collect(root.Fields.OrEmpty(), root.FileClass.OrDefault());
            foreach (var type in root.Types.OrEmpty()) Collect(type.Fields.OrEmpty(), type.Name.OrDefault());
        }
        foreach (var root in roots) Visit(root, Stamp, postorder: true);
        foreach (var root in roots) Visit(root, PropagatePointers);

        void Collect(IEnumerable<BirFieldDeclaration> declarations, string owner)
        {
            if (owner != null) localOwners.Add(owner);
            foreach (var field in declarations)
                if (field.Volatile.OrDefault() && field.LocalFieldDefinition is { } selected)
                    volatileFields.Add(selected);
        }
        void Set(BirGraphValue operation, BirMemberReference reference, TypeNode type, string name, Action stamp)
        {
            if (operation.LocalFieldDefinition is { } selected)
            {
                if (volatileFields.Contains(selected)) stamp();
                return;
            }
            if (reference != null)
            {
                if (reference.Kind.OrDefault() == "field" && IsVolatileSignature(reference.ReturnType.OrDefault())) stamp();
                return;
            }
            // Unbound native storage can still require selection here. A local
            // owner without a field edge is not a query into the reference set.
            if (type is TypeNode.Fqn owner && name != null
                && (owner.DeclarationAssembly != null || !localOwners.Contains(owner.Name))
                && refs.TryResolveVolatileField(owner, name)) stamp();
        }
        void Stamp(BirGraphValue node)
        {
            switch (node)
            {
                case BirFieldGet value: Set(value, value.MemberRef.OrDefault(), value.OwnerType.OrDefault(), value.Name.OrDefault(), () => value.Volatile = true); break;
                case BirSetField value: Set(value, value.MemberRef.OrDefault(), value.OwnerType.OrDefault(), value.Name.OrDefault(), () => value.Volatile = true); break;
                case BirFieldSetExpression value: Set(value, value.MemberRef.OrDefault(), value.OwnerType.OrDefault(), value.Name.OrDefault(), () => value.Volatile = true); break;
                case BirStaticFieldGet value: Set(value, value.FieldRef.OrDefault(), value.OwnerType.OrDefault(), value.Name.OrDefault(), () => value.Volatile = true); break;
                case BirStaticFieldSet value: Set(value, value.FieldRef.OrDefault(), value.OwnerType.OrDefault(), value.Name.OrDefault(), () => value.Volatile = true); break;
                case BirLateinitGet value: Set(value, value.FieldRef.OrDefault(), value.OwnerType.OrDefault(), value.Name.OrDefault(), () => value.Volatile = true); break;
                case BirPropertyGet value: Set(value, value.MemberRef.OrDefault(), value.Type.OrDefault(), value.Name.OrDefault(), () => value.Volatile = true); break;
                case BirPropertySet value: Set(value, value.MemberRef.OrDefault(), value.Type.OrDefault(), value.Name.OrDefault(), () => value.Volatile = true); break;
            }
        }
    }

    static bool IsVolatileSignature(TypeNode type)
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

    // Preserve the existing per-body name collection/marking rule. This is not
    // a stronger alias analysis or a replay of managed-pointer allocation.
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
        var pointers = new HashSet<string>(StringComparer.Ordinal);
        foreach (var statement in body) Visit((BirGraphValue)statement, child => {
            if (child is BirVariable { Name.HasValue: true, Init.HasValue: true } variable
                && variable.Init.Value is BirByRefOf { Inner.HasValue: true } address
                && Volatile((BirGraphValue)address.Inner.Value)) pointers.Add(variable.Name.Value);
        });
        if (pointers.Count == 0) return;
        foreach (var statement in body) Visit((BirGraphValue)statement, child => {
            if (child is BirByRefLoad load && load.Local.OrDefault() is string readName && pointers.Contains(readName)) load.Volatile = true;
            else if (child is BirByRefStore store && store.Local.OrDefault() is string writeName && pointers.Contains(writeName)) store.Volatile = true;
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
