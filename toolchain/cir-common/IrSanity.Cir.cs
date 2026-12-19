using DotKt.Cir;

namespace DotKt.Bir;

// Physical declarations and executable children are checked directly. Source-only
// suspension/stamp fields cannot inhabit this graph; the source checker owns them.
public static partial class IrSanity
{
    public static void Check(IEnumerable<CirFileDeclaration> files)
    {
        var definitions = new HashSet<string>(StringComparer.Ordinal);
        string entry = null;
        foreach (var file in files)
        {
            foreach (var method in file.Methods)
                if (method.EntryPoint.OrDefault())
                {
                    var target = file.FileClass + "." + method.Name;
                    if (entry != null) throw new IrSanityException(target, $"multiple entry points: '{entry}' and '{target}'");
                    entry = target;
                }
            CheckCirContainer(file.FileClass, file, false);
            foreach (var type in file.Types)
            {
                if (!definitions.Add(type.Name)) throw new IrSanityException(type.Name, "duplicate CIR type declaration");
                CheckCollectionViewFaces(type.Name, type.Interfaces.OrEmpty());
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

    static HashSet<string> ParamNames(CirParameter[] parameters) => parameters.Select(p => p.Name.OrDefault())
        .Where(name => !string.IsNullOrEmpty(name)).ToHashSet(StringComparer.Ordinal);

    static void CheckCirContainer(string owner, ICirContainer container, bool isInterface)
    {
        foreach (var method in container.DeclaredMethods)
        {
            var label = PosPrefix(method.Pos) + owner + "." + method.Name;
            CheckSuspendDecl(label, method.Mods.OrDefault()?.Suspend.OrDefault() == true);
            if (method.Pinvoke.HasValue) CheckCirPInvoke(method, label);
            if (method.Abstract.OrDefault() || !method.Body.HasValue) continue;
            CheckCirScope(owner + "." + method.Name, ParamNames(method.Params), [method.Body.Value], PosPrefix(method.Pos));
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
            CheckCirScope(owner + "..ctor", ParamNames(ctor.Params), roots, PosPrefix(ctor.Pos));
        }
        if (!isInterface)
        {
            var inits = container.DeclaredFields.Where(field => field.Static.OrDefault() && field.Init.HasValue)
                .Select(field => new ICirNode[] { field.Init.Value }).ToList();
            if (inits.Count > 0) CheckCirScope(owner + "..cctor", null, inits, PosPrefix(container.Pos));
        }
    }

    static void CheckCirScope(string declaration, HashSet<string> parameters, List<ICirNode[]> roots,
        string position)
    {
        var label = position + declaration;
        var declared = parameters != null ? new HashSet<string>(parameters) : new HashSet<string>();
        var labels = new HashSet<int>();
        foreach (var root in roots)
        {
            var seen = new HashSet<int>();
            foreach (var node in root.SelectMany(CirExecutableWalk.DescendantsAndSelf))
            {
                switch (node)
                {
                    case CirVariable variable: declared.Add(variable.Name); break;
                    case CirFor loop: declared.Add(loop.Var); break;
                    case CirForArray loop: declared.Add(loop.Var); break;
                    case CirForRange loop: declared.Add(loop.Var); break;
                    case CirTry attempt:
                        foreach (var clause in attempt.Catches)
                            if (clause.Var.HasValue) declared.Add(clause.Var.Value);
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
                    case CirLocal local: CheckKnownLocal(label, local.Tag, local.Name, declared); break;
                    case CirSetLocal store: CheckKnownLocal(label, store.Tag, store.Name, declared); break;
                    case CirByRefLoad load when load.Local.HasValue:
                        CheckKnownLocal(label, load.Tag, load.Local.Value, declared); break;
                    case CirByRefStore store when store.Local.HasValue:
                        CheckKnownLocal(label, store.Tag, store.Local.Value, declared); break;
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
