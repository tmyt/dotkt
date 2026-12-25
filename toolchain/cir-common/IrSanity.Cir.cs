using DotKt.Cir;

namespace DotKt.Bir;

// Physical declarations and executable children are checked directly. Source-only
// suspension/stamp fields cannot inhabit this graph; the source checker owns them.
public static partial class IrSanity
{
    public static void Check(IEnumerable<CirFileDeclaration> files)
    {
        var definitions = new HashSet<string>(StringComparer.Ordinal);
        var module = files.ToArray();
        foreach (var type in module.SelectMany(file => file.Types))
            if (!definitions.Add(type.Name)) throw new IrSanityException(type.Name, "duplicate CIR type declaration");
        foreach (var file in module)
        {
            CheckCirContainer(file.FileClass, file, false);
            foreach (var type in file.Types)
            {
                CheckCollectionViewFaces(type.Name, type.Interfaces.OrEmpty(), definitions);
                CheckCirContainer(type.Name, type, type.Kind == CirTypeKind.Interface);
            }
        }
    }

    static string PosPrefix(OptionalField<CirSourcePosition> position)
    {
        if (!position.HasValue) return "";
        var pos = position.Value;
        return Path.GetFileName(pos.F) + (pos.L.HasValue && pos.L.Value >= 0 ? ":" + pos.L.Value : "") + ": ";
    }

    static void CheckCirContainer(string owner, ICirContainer container, bool isInterface)
    {
        foreach (var method in container.DeclaredMethods)
        {
            var label = PosPrefix(method.Pos) + owner + "." + method.Name;
            CheckSuspendDecl(label, method.Mods.OrDefault()?.Suspend.OrDefault() == true);
            if (method.Pinvoke.HasValue) CheckCirPInvoke(method, label);
            if (method.Abstract.OrDefault() || !method.Body.HasValue) continue;
            CheckCirScope(label, method.Params.Length, [method.Body.Value]);
        }
        foreach (var ctor in container.DeclaredConstructors)
        {
            if (ctor.ThisArgs.HasValue && (ctor.BaseArgs.HasValue || !ctor.LocalCtorIndex.HasValue)
                || ctor.BaseCtorRef.HasValue && (ctor.ThisArgs.HasValue || ctor.LocalCtorIndex.HasValue))
                throw new IrSanityException(owner + "..ctor", "inconsistent constructor delegation links");
            var roots = new List<ICirNode[]> { ctor.Body };
            if (ctor.PreStmts.HasValue) roots.Add(ctor.PreStmts.Value);
            if (ctor.ThisArgs.HasValue) roots.Add(ctor.ThisArgs.Value);
            if (ctor.BaseArgs.HasValue) roots.Add(ctor.BaseArgs.Value);
            CheckCirScope(PosPrefix(ctor.Pos) + owner + "..ctor", ctor.Params.Length, roots);
        }
        if (!isInterface)
        {
            foreach (var field in container.DeclaredFields)
                if (field.Static.OrDefault() && field.Init.HasValue)
                    CheckCirScope(PosPrefix(field.Pos.HasValue ? field.Pos : container.Pos) + owner + "..cctor", 0, [[field.Init.Value]]);
        }
    }

    static void CheckCirScope(string label, int argumentCount, IReadOnlyList<ICirNode[]> roots)
    {
        var slots = new HashSet<int>();
        var labels = new HashSet<int>();
        void Declare(int slot)
        {
            if (slot < 0 || !slots.Add(slot))
                throw new IrSanityException(label, $"invalid or repeated CIR local slot {slot}");
        }
        void CheckStorage(string kind, CirStorageOperand operand)
        {
            var defined = operand.Kind switch {
                CirStorageKind.Argument => (uint)operand.Index < (uint)argumentCount,
                CirStorageKind.Local => slots.Contains(operand.Index),
                _ => false,
            };
            if (!defined)
                throw new IrSanityException(label, $"'{kind}' references undeclared CIR {operand.Kind} storage index {operand.Index}");
        }
        foreach (var root in roots)
        {
            var seen = new HashSet<int>();
            foreach (var node in root.SelectMany(CirExecutableWalk.DescendantsAndSelf))
            {
                switch (node)
                {
                    case CirVariable variable: Declare(variable.Slot); break;
                    case CirFor loop: Declare(loop.Slot); break;
                    case CirForArray loop: Declare(loop.Slot); break;
                    case CirForRange loop: Declare(loop.Slot); break;
                    case CirTry attempt:
                        foreach (var clause in attempt.Catches)
                            if (clause.Slot.HasValue) Declare(clause.Slot.Value);
                        break;
                    case CirLabel anchor:
                        labels.Add(anchor.Id);
                        CheckDuplicateLabel(label, anchor.Id, seen);
                        break;
                }
            }
        }
        foreach (var root in roots)
            foreach (var node in root.SelectMany(CirExecutableWalk.DescendantsAndSelf))
            {
                switch (node)
                {
                    case CirLocal local: CheckStorage(local.Tag, local.Operand); break;
                    case CirSetLocal store: CheckStorage(store.Tag, store.Operand); break;
                    case CirGoto branch: CheckKnownLabel(label, branch.Tag, branch.Id, labels); break;
                    case CirBranchIf branch: CheckKnownLabel(label, branch.Tag, branch.Id, labels); break;
                    case CirFor loop: CheckLoopComparison(label, loop.Cmp); break;
                    case CirLateinitGet read when !read.Value.HasValue && !read.OwnerType.HasValue:
                        throw new IrSanityException(label, "'lateinitGet' is missing a non-null 'ownerType'");
                    case CirCallStatic call when call.Owner.IsNull && !call.CalleeOwner.HasValue:
                        throw new IrSanityException(label, "'callStatic' with owner:null is missing required 'calleeOwner'");
                }
                if (!HasSelectedOperand(node))
                    throw new IrSanityException(label, $"'{node.Tag}' must carry exactly one selected declaration link");
            }
    }

    // Check each executable link against its physical role, including
    // mandatory references and calls introduced after CLR binding.
    static bool HasSelectedOperand(ICirNode node) => node switch
    {
        CirCallStatic n => MethodLink(n.MemberRef, n.LocalMethodDefinitionSlot, true),
        CirCallInstance n => MethodLink(n.MemberRef, n.LocalMethodDefinitionSlot, false),
        CirConstrainedCall n => MethodLink(n.MemberRef, n.LocalMethodDefinitionSlot, false),
        CirDelegate n => MethodLink(n.MemberRef, n.LocalMethodDefinitionSlot, true) && OneLink(n.DelegateCtorRef, n.LocalDelegateCtorIndex, MemberRefNode.Kinds.Ctor),
        CirBoundDelegate n => MethodLink(n.MemberRef, n.LocalMethodDefinitionSlot, false) && OneLink(n.DelegateCtorRef, n.LocalDelegateCtorIndex, MemberRefNode.Kinds.Ctor),
        CirSpreadConcat n => n.CtorRef.Kind == MemberRefNode.Kinds.Ctor && MethodRef(n.AddRef, false)
            && MethodRef(n.AddRangeRef, false) && MethodRef(n.ToArrayRef, false),
        CirSafeCastValue n => n.CtorRef.Kind == MemberRefNode.Kinds.Ctor,
        CirNullableWrap n => n.CtorRef.Kind == MemberRefNode.Kinds.Ctor,
        CirNullableHasValue n => MethodRef(n.HasValueRef, false),
        CirNullableValue n => MethodRef(n.ValueRef, false),
        CirConstructedMethodInfo n => MethodRef(n.MemberRef, null) && MethodRef(n.FromHandleRef, true),
        CirMethodDefinition n => MethodLink(n.MemberRef, n.LocalMethodDefinitionSlot, null) && MethodRef(n.FromHandleRef, true),
        CirNew n => OneLink(n.MemberRef, n.LocalCtorIndex, MemberRefNode.Kinds.Ctor),
        CirConstructorDefinition n => OneLink(n.MemberRef, n.LocalCtorIndex, MemberRefNode.Kinds.Ctor) && MethodRef(n.FromHandleRef, true),
        CirFieldInfo n => OneLink(n.MemberRef, n.LocalFieldDefinitionSlot, MemberRefNode.Kinds.Field) && MethodRef(n.FromHandleRef, true),
        CirFieldRead n => StorageLink(n.Member, n.MemberRef, n.LocalFieldDefinitionSlot),
        CirFieldStore n => StorageLink(n.Member, n.MemberRef, n.LocalFieldDefinitionSlot),
        CirFieldStoreExpression n => StorageLink(n.Member, n.MemberRef, n.LocalFieldDefinitionSlot),
        CirStaticField n => OneLink(n.FieldRef, n.LocalFieldDefinitionSlot, MemberRefNode.Kinds.Field),
        CirStaticFieldSet n => OneLink(n.FieldRef, n.LocalFieldDefinitionSlot, MemberRefNode.Kinds.Field),
        CirNewClr n => n.MemberRef.Kind == MemberRefNode.Kinds.Ctor,
        CirClrStaticField n => n.FieldRef.Kind == MemberRefNode.Kinds.Field,
        CirNativeStatic n => MethodRef(n.MemberRef, true),
        CirGenericStatic n => MethodRef(n.MemberRef, true),
        CirGenericInstance n => MethodRef(n.MemberRef, false),
        CirNativeInstance n => MethodLink(n.MemberRef, default, false),
        CirPropertyGet n => StorageLink(n.Member, n.MemberRef, default, n.Static),
        CirPropertySet n => StorageLink(n.Member, n.MemberRef, default, n.Static),
        CirLateinitGet { Value.HasValue: true } n => !n.FieldRef.IsPresent && !n.LocalFieldDefinitionSlot.IsPresent,
        CirLateinitGet n => OneLink(n.FieldRef, n.LocalFieldDefinitionSlot, MemberRefNode.Kinds.Field),
        CirBoundClrDelegate n => MethodLink(n.MemberRef, default, false) && OneLink(n.DelegateCtorRef, n.LocalDelegateCtorIndex, MemberRefNode.Kinds.Ctor),
        CirClrStaticDelegate n => MethodLink(n.MemberRef, default, true) && OneLink(n.DelegateCtorRef, n.LocalDelegateCtorIndex, MemberRefNode.Kinds.Ctor),
        CirDelegateInvoke n => MethodLink(n.InvokeRef, n.LocalDelegateInvokeSlot, false),
        CirNewArrayInitialized n => MethodLink(n.InvokeRef, n.LocalDelegateInvokeSlot, false)
            && (!n.LocalDelegateInvokeSlot.HasValue || n.FuncType.HasValue),
        CirEventAccessorBody { Kind: "raise" } n => MethodLink(n.InvokeRef, n.LocalDelegateInvokeSlot, false),
        CirEventAccessorBody { Kind: "add" } n => MethodLink(n.CombineRef, default, true) && MethodLink(n.CompareExchangeRef, default, true),
        CirEventAccessorBody { Kind: "remove" } n => MethodLink(n.RemoveRef, default, true) && MethodLink(n.CompareExchangeRef, default, true),
        CirEventAdd n => MethodLink(n.MemberRef, default, n.Static),
        CirEventRemove n => MethodLink(n.MemberRef, default, n.Static),
        _ => true,
    };

    static bool MethodLink(OptionalField<MemberRefNode> external, OptionalField<int> local, bool? isStatic)
        => OneLink(external, local) && (!external.HasValue || MethodRef(external.Value, isStatic));

    static bool MethodRef(MemberRefNode reference, bool? isStatic)
        => reference.Kind is MemberRefNode.Kinds.Method or MemberRefNode.Kinds.PropertyAccessor or MemberRefNode.Kinds.EventAccessor
            && (isStatic == null || (isStatic.Value
                ? reference.CallingConvention is MemberRefNode.Static or MemberRefNode.VarargStatic
                : reference.CallingConvention is MemberRefNode.Instance or MemberRefNode.VarargInstance));

    static bool OneLink(OptionalField<MemberRefNode> external, OptionalField<int> local, string kind = null)
        => external.HasValue ? !local.IsPresent && (kind == null || external.Value.Kind == kind)
            : !external.IsPresent && local.HasValue;

    static bool StorageLink(OptionalField<string> form, OptionalField<MemberRefNode> external, OptionalField<int> local,
        bool isStatic = false) => form.OrDefault() == "accessor"
            ? !local.IsPresent && MethodLink(external, default, isStatic)
            : OneLink(external, local, MemberRefNode.Kinds.Field);

    static void CheckCirPInvoke(CirMethod method, string label)
    {
        var descriptor = method.Pinvoke.Value;
        CheckPInvokeOwner(label, !method.Extern.OrDefault() || !method.Static ||
            method.TypeParams.IsPresent && (!method.TypeParams.HasValue || method.TypeParams.Value.Length != 0) ||
            !method.Body.HasValue || method.Body.Value.Length != 0 || method.Mods.OrDefault()?.External.OrDefault() == true);
        CheckPInvokeComplete(label, !string.IsNullOrEmpty(descriptor.Module) && descriptor.EntryPoint != null &&
            !string.IsNullOrEmpty(descriptor.CallingConvention) && !string.IsNullOrEmpty(descriptor.CharSet));
        CheckPInvokeFields(label, method.Name, descriptor.PseudoFields.ToHashSet(StringComparer.Ordinal),
            descriptor.EntryPoint, descriptor.CharSet, descriptor.ExactSpelling, descriptor.SetLastError,
            descriptor.PreserveSig, descriptor.BestFitMapping, descriptor.ThrowOnUnmappableChar);
    }
}
