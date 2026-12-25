using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Check selections where bir2cir changes their scope or representation.
// The frontend owns the original selection; a spelled owner and member name
// never substitute for it.
//
//   Materialized an inline or default payload materialized into the module.
//   Outgoing     a payload encoded for consumers. Its operands lose every
//                in-memory, module-local carrier, so even a local declaration
//                must carry a portable selection.
//   Binder       the continuing graph at the entry of CLR member resolution,
//                including every operand a bir2cir lowering authored or rewrote.
static partial class DeclarationSelectionCustody
{
    internal enum Boundary { Materialized, Outgoing, Binder }

    // A lifted declaration may be serialized through more than one source root.
    // Share only equivalent generated declarations, before binding attaches local handles.
    internal static void CanonicalizeInputTypes(IEnumerable<BirFileDeclaration> files)
    {
        var definitions = new Dictionary<string, IBirTypeDeclaration>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var types = file.Types.OrEmpty();
            List<IBirTypeDeclaration> kept = null;
            for (var i = 0; i < types.Length; i++)
            {
                var type = types[i];
                if (TryAddType(definitions, type)) { kept?.Add(type); continue; }
                kept ??= [.. types[..i]];
            }
            if (kept != null) file.Types = kept.ToArray();
        }
    }

    internal static bool TryAddType(Dictionary<string, IBirTypeDeclaration> definitions, IBirTypeDeclaration type)
    {
        var name = type.Name.Value;
        if (definitions.TryAdd(name, type)) return true;
        if (!type.Generated.OrDefault() || !Equivalent((BirGraphValue)type, (BirGraphValue)definitions[name]))
            throw new InvalidOperationException($"bir2cir: conflicting type declarations for '{name}'");
        return false;
    }

    // Independently expanded copies allocate fresh locals. Compare their binding
    // slots on detached graphs; captures, free names and declaration keys stay exact.
    static bool Equivalent(BirGraphValue left, BirGraphValue right)
    {
        if (left.StructurallyEquals(right)) return true;
        if (left is not BirClassDefinition a || right is not BirClassDefinition b) return false;
        return Normalized(a).StructurallyEquals(Normalized(b));

        static BirClassDefinition Normalized(BirClassDefinition definition)
        {
            var copy = (BirClassDefinition)definition.DeepClone();
            var empty = System.Collections.Immutable.ImmutableDictionary<string, string>.Empty;
            var targets = new Dictionary<string, string>(StringComparer.Ordinal);
            int next = 0;
            foreach (var method in copy.Methods.OrEmpty()) Visit(method, empty);
            return copy;

            void Visit(BirGraphValue node, System.Collections.Immutable.ImmutableDictionary<string, string> scope)
            {
                if (node == null || node is IBirExecutablePayload) return;
                if (node is IBirTypeDeclaration or BirClosureDefinition) scope = empty;
                string Read(string name) => scope.GetValueOrDefault(name) ?? "free:" + name;
                string Target(string label) => targets[label] = "loop:" + next++;
                switch (node)
                {
                    case BirForIn { Label.HasValue: true } loop: loop.Label = Target(loop.Label.Value); break;
                    case BirForArray { Label.HasValue: true } loop: loop.Label = Target(loop.Label.Value); break;
                    case BirBreak { Label.HasValue: true } jump when targets.TryGetValue(jump.Label.Value, out var id): jump.Label = id; break;
                    case BirContinue { Label.HasValue: true } jump when targets.TryGetValue(jump.Label.Value, out var id): jump.Label = id; break;
                    case BirLocal { Name.HasValue: true } n when !n.Outer.OrDefault(): n.Name = Read(n.Name.Value); break;
                    case BirSetLocal { Name.HasValue: true } n: n.Name = Read(n.Name.Value); break;
                    case BirInlineCapture { Name.HasValue: true } n when !n.Outer.OrDefault(): n.Name = Read(n.Name.Value); break;
                    case BirCaptureDescriptor { Name.HasValue: true } n when !n.Outer.OrDefault(): n.Name = Read(n.Name.Value); break;
                }

                // The cursor is in scope after its initializer, including in
                // hasNext and next. Only the body binds the element.
                node.VisitSourceChildren(child => {
                    Visit(child.Value, scope);
                    if (node is BirForIn && child.Value is BirVariable cursor)
                    {
                        var slot = "slot:" + next++;
                        scope = scope.SetItem(cursor.Name.Value, slot);
                        cursor.Name = slot;
                    }
                }, region => {
                    var current = scope;
                    string Bind(string name)
                    {
                        var slot = "slot:" + next++;
                        current = current.SetItem(name, slot);
                        return slot;
                    }
                    node.VisitSourceParameters((name, _) => current = current.Remove(name));
                    switch (node)
                    {
                        case BirForArray { Var.HasValue: true } n: n.Var = Bind(n.Var.Value); break;
                        case BirForIn { Var.HasValue: true } n: n.Var = Bind(n.Var.Value); break;
                        case BirCatch { Var.HasValue: true } n: n.Var = Bind(n.Var.Value); break;
                    }
                    foreach (var statement in region.Statements)
                    {
                        Visit((BirGraphValue)statement, current);
                        if (statement is BirVariable { Name.HasValue: true } local) local.Name = Bind(local.Name.Value);
                    }
                    if (region.Result is { } result) Visit(result.Value, current);
                });
            }
        }
    }

    // A local ordinal can witness an ID (checked by SelectedLocalConstructorIndex).
    // A physical external link instead replaces its source selection.
    static bool Conflicting(OptionalField<string> id, OptionalField<string> key,
        OptionalField<BirMemberReference> link, OptionalField<int> ordinal) =>
        link.HasValue && (id.HasValue || key.HasValue || ordinal.HasValue)
        || key.HasValue && (id.HasValue || ordinal.HasValue);

    // An imported body does not acquire any of the consumer's local declarations.
    internal static void Admit(BirGraphValue payload, string path, LocalOwners sourceOwners = null) =>
        Validate(payload, Boundary.Materialized, path, sourceOwners);

    // A payload about to be encoded for consumers.
    internal static void Publish(BirGraphValue payload, string path) =>
        Validate(payload, Boundary.Outgoing, path, null);

    // The owners a module declares itself. Their operands are bound by local
    // definition identity, which this module allocates and checks on its own.
    internal sealed class LocalOwners
    {
        readonly HashSet<string> _names;
        LocalOwners(HashSet<string> names) => _names = names;

        internal static LocalOwners Of(IEnumerable<string> names) => new(new HashSet<string>(names, StringComparer.Ordinal));

        internal static LocalOwners OfModule(IEnumerable<BirFileDeclaration> files)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            void AddType(IBirTypeDeclaration type)
            {
                if (type.Name.OrDefault() is string name) names.Add(name);
            }
            foreach (var file in files)
            {
                if (file.FileClass.OrDefault() is string facade) names.Add(facade);
                foreach (var type in file.Types.OrEmpty()) AddType(type);
                foreach (var cell in file.RefTypes.OrEmpty())
                    if (cell.Name.OrDefault() is string name) names.Add(name);
            }
            return new(names);
        }

        internal bool Contains(TypeNode.Fqn owner) => owner.DeclarationAssembly == null && _names.Contains(owner.Name);
    }

    internal static void Validate(BirGraphValue root, Boundary boundary, string path, LocalOwners local)
    {
        if (root == null) return;
        var portable = boundary == Boundary.Outgoing;
        // A type the graph itself declares (a closure or class a payload
        // carries) travels with it; its members are the graph's own.
        var declared = new HashSet<string>(StringComparer.Ordinal);
        void Declarations(BirGraphValue node)
        {
            var name = node switch {
                IBirTypeDeclaration type => type.Name.OrDefault(),
                BirClosureDefinition closure => closure.Name.OrDefault(),
                _ => null,
            };
            if (name != null) declared.Add(name);
            node.VisitChildren(Declarations);
        }
        Declarations(root);
        bool Own(TypeNode.Fqn owner) => owner.DeclarationAssembly == null && declared.Contains(owner.Name)
            || !portable && local?.Contains(owner) == true;
        void Visit(BirGraphValue node)
        {
            // Nested payloads are checked where they are materialized or encoded.
            if (node is IBirExecutablePayload && !ReferenceEquals(node, root)) return;
            Check(node);
            node.VisitChildren(Visit);
        }
        Visit(root);

        void Check(BirGraphValue node)
        {
            switch (node)
            {
                case BirCallStatic call:
                    RequireCall("call", StaticOwner(call), call.Method.OrDefault(), call.Args.OrEmpty().Length,
                        call.DeclarationId.HasValue || call.NativeMethodKey.HasValue || call.MemberRef.HasValue
                            || LocalCarrier(node) || call.RuntimeStaticSlot != null && !portable,
                        StaticRole(call));
                    break;
                case BirIrOperation intrinsic:
                    int arity = intrinsic.Op.OrDefault() switch {
                        "noWhenBranchMatchedException" => 0,
                        "dataClassArrayMemberToString" or "dataClassArrayMemberHashCode" => 1,
                        "EQEQ" or "EQEQEQ" or "ieee754equals" or "less" or "lessOrEqual" or "greater" or "greaterOrEqual" => 2,
                        _ => -1,
                    };
                    if (!intrinsic.Args.HasValue || intrinsic.Args.Value.Length != arity)
                        throw new InvalidOperationException($"bir2cir: invalid IR operation at {Describe(boundary)}");
                    break;
                case BirPrimitiveOperation op:
                    if (!op.Recv.HasValue || !op.Ret.HasValue || !op.Args.HasValue || !op.Sig.HasValue
                        || op.Sig.Value.Length != op.Args.Value.Length || !IsPrimitiveRecipe(op))
                        throw new InvalidOperationException($"bir2cir: invalid primitive operation at {Describe(boundary)}");
                    break;
                case BirFunctionInvoke call:
                    if (call.InvokedType.OrDefault() is not TypeNode.Fn function || !call.Recv.HasValue
                        || !call.Args.HasValue || call.Args.Value.Length != function.DelegateParams.Length)
                        throw new InvalidOperationException($"bir2cir: invalid function invocation at {Describe(boundary)}");
                    break;
                case BirCallInstance call:
                    if (portable) call.Target.Checked();
                    if (!(call.DeclarationId.HasValue || call.NativeMethodKey.HasValue || call.MemberRef.HasValue
                        || call.ExternalMember.HasValue || LocalCarrier(node) || CanDeferLineage(call, boundary)))
                        RequireCall("call", call.OwnerType.OrDefault(), call.Method.OrDefault(), call.Args.OrEmpty().Length,
                            false, InstanceRole(call));
                    break;
                case BirConstrainedCall call:
                    if (call.Target.LocalDefinition == null || portable)
                    {
                        try { call.Target.Checked(); }
                        catch (FormatException invalid)
                        {
                            throw new InvalidOperationException($"bir2cir: {path}: {invalid.Message} on constrained call '{call.Method.OrDefault()}'", invalid);
                        }
                    }
                    break;
                case BirNativeStatic call:
                    Require("CLR call", call.Type.OrDefault(), call.Method.OrDefault(), call.NativeMethodKey.HasValue || call.MemberRef.HasValue);
                    break;
                case BirNativeInstance call:
                    Require("CLR call", call.Type.OrDefault(), call.Method.OrDefault(), call.NativeMethodKey.HasValue || call.MemberRef.HasValue);
                    break;
                case BirGenericStatic call:
                    Require("CLR call", call.Type.OrDefault(), call.Method.OrDefault(), call.NativeMethodKey.HasValue || call.MemberRef.HasValue);
                    break;
                case BirGenericInstance call:
                    Require("CLR call", call.Type.OrDefault(), call.Method.OrDefault(), call.NativeMethodKey.HasValue || call.MemberRef.HasValue);
                    break;
                // Kotlin declaration IDs and CLR keys are alternative selections,
                // not an ordered list of candidates for the same constructor.
                case BirNew n when Conflicting(n.ConstructorDeclarationId, n.ConstructorNativeKey, n.MemberRef, n.LocalCtorIndex):
                case BirNewClr { MemberRef.HasValue: true, ConstructorNativeKey.HasValue: true }:
                case BirConstructor c when Conflicting(c.DelegationDeclarationId, c.DelegationNativeKey, c.BaseCtorRef, c.LocalCtorIndex)
                    || c.ThisArgs.HasValue && (c.BaseCtorRef.HasValue || c.BaseArgs.HasValue || c.DelegationNativeKey.HasValue):
                case BirAttribute a when Conflicting(a.ConstructorDeclarationId, a.ConstructorNativeKey, a.MemberRef, a.LocalCtorIndex):
                    throw new InvalidOperationException($"bir2cir: {path}: conflicting constructor selections");
                case BirNew construction:
                    Require("construction", construction.Type.OrDefault(), "<init>",
                        construction.ConstructorDeclarationId.HasValue || construction.ConstructorNativeKey.HasValue
                            || construction.MemberRef.HasValue || !portable && construction.LocalCtorIndex.HasValue);
                    break;
                case BirNewClr construction:
                    Require("construction", construction.Type.OrDefault(), "<init>",
                        construction.ConstructorNativeKey.HasValue || construction.MemberRef.HasValue);
                    break;
                case BirNewDelegate reference:
                    Require("function reference", reference.CalleeOwner.OrDefault(), reference.Method.OrDefault(),
                        reference.DeclarationId.HasValue || reference.MemberRef.HasValue || LocalCarrier(node));
                    break;
                case BirCallableReference reference:
                    var target = reference.Target.OrDefault();
                    var targetOwner = target?.Owner.OrDefault();
                    var selected = target?.Kind.OrDefault() switch {
                        "kotlinMethod" or "kotlinStaticMethod" => target.DeclarationId.OrDefault() is { Length: > 0 }
                            && !target.NativeKey.IsPresent && !target.Owner.IsNull,
                        "kotlinConstructor" => target.DeclarationId.OrDefault() is { Length: > 0 }
                            && !target.NativeKey.IsPresent && targetOwner is TypeNode.Fqn,
                        "nativeMethod" or "nativeConstructor" => target.NativeKey.OrDefault() is { Length: > 0 }
                            && !target.DeclarationId.IsPresent && targetOwner is TypeNode.Fqn { Assembly: not null },
                        "local" => target.DeclarationId.OrDefault() is { Length: > 0 }
                            && !target.NativeKey.IsPresent && !target.Owner.IsPresent,
                        "functionInvoke" => targetOwner is TypeNode.Fn { Clr: null }
                            && !target.DeclarationId.IsPresent && !target.NativeKey.IsPresent && !target.TypeArgs.IsPresent,
                        "flagsOperation" => targetOwner is TypeNode.Fqn { Assembly: not null }
                            && !target.DeclarationId.IsPresent && !target.NativeKey.IsPresent && !target.TypeArgs.IsPresent
                            && ClrFlagsOperationLowering.OperationIndex(target.FlagsRole.OrDefault()) != null,
                        _ => false,
                    };
                    if (!selected || reference.FuncType.OrDefault() is not TypeNode.Fn || !reference.Invocation.HasValue
                        || target.Kind.Value != "flagsOperation" && target.FlagsRole.IsPresent
                        || !reference.SourceName.HasValue || !reference.Bound.HasValue
                        || reference.Bound.Value.Any(bound => !bound.Position.HasValue || bound.Position.Value < 0 || !bound.Value.HasValue)
                        || reference.Bound.Value.Select(bound => bound.Position.Value).Distinct().Count() != reference.Bound.Value.Length)
                        throw new InvalidOperationException($"bir2cir: {path}: invalid callable reference selection");
                    break;
                case BirNewBoundDelegate reference:
                    RequireCall("bound function reference", reference.CalleeOwner.OrDefault() ?? reference.OwnerType.OrDefault(),
                        reference.Method.OrDefault(), 0,
                        reference.DeclarationId.HasValue || reference.MemberRef.HasValue || LocalCarrier(node),
                        reference.AnySlot.OrDefault() ? Role.ObjectSlot : Role.None);
                    break;
                case BirBoundClrDelegate reference:
                    Require("CLR function reference", reference.ClrType.OrDefault(), reference.Method.OrDefault(),
                        reference.NativeMethodKey.HasValue || reference.MemberRef.HasValue);
                    break;
                case BirClrStaticDelegate reference:
                    Require("CLR function reference", reference.ClrType.OrDefault(), reference.Method.OrDefault(),
                        reference.NativeMethodKey.HasValue || reference.MemberRef.HasValue);
                    break;
                case BirPropertyGet access:
                    var readStorage = ClrMemberResolution.SelectedPropertyStorage(access.MemberRef, access.SelectedStorage);
                    Require("property read", access.Type.OrDefault(), access.Name.OrDefault(),
                        access.DeclarationId.HasValue || readStorage != null);
                    break;
                case BirPropertySet access:
                    var writeStorage = ClrMemberResolution.SelectedPropertyStorage(access.MemberRef, access.SelectedStorage);
                    Require("property write", access.Type.OrDefault(), access.Name.OrDefault(),
                        access.DeclarationId.HasValue || writeStorage != null);
                    break;
                case BirFieldGet field:
                    RequireField(field.OwnerType.OrDefault(), field.Name.OrDefault(), field.SourceFieldId,
                        field.NativeFieldKey.HasValue || field.MemberRef.HasValue, node);
                    break;
                case BirFieldSetExpression field:
                    RequireField(field.OwnerType.OrDefault(), field.Name.OrDefault(), field.SourceFieldId,
                        field.NativeFieldKey.HasValue || field.MemberRef.HasValue, node);
                    break;
                case BirSetField field:
                    RequireField(field.OwnerType.OrDefault(), field.Name.OrDefault(), field.SourceFieldId,
                        field.NativeFieldKey.HasValue || field.MemberRef.HasValue, node);
                    break;
                // A pending standard-library singleton names its classifier; the
                // object's storage is the one declaration that classifier owns.
                case BirStaticFieldGet field when !field.ObjectValue.OrDefault():
                    RequireField(field.OwnerType.OrDefault(), field.Name.OrDefault(), field.SourceFieldId,
                        field.NativeFieldKey.HasValue || field.FieldRef.HasValue || field.PendingStdlibSingleton.HasValue, node);
                    break;
                case BirStaticFieldSet field:
                    RequireField(field.OwnerType.OrDefault(), field.Name.OrDefault(), field.SourceFieldId,
                        field.NativeFieldKey.HasValue || field.FieldRef.HasValue, node);
                    break;
                // A lateinit check around a lowered read (`value`) accesses no
                // field itself; the read it wraps is checked on its own.
                case BirLateinitGet field when !field.Value.HasValue:
                    RequireField(field.OwnerType.OrDefault(), field.Name.OrDefault(), field.SourceFieldId,
                        field.FieldRef.HasValue, node);
                    break;
                case BirEventGet read:
                    RequireEvent(read.Type.OrDefault(), read.Name.OrDefault(), read.EventDeclarationId, read.NativeEvent.HasValue);
                    break;
                case BirClrEventForwarder forwarder:
                    RequireEvent(forwarder.OwnerType.OrDefault(), forwarder.Name.OrDefault(),
                        forwarder.TargetEventDeclarationId, forwarder.NativeEvent.HasValue);
                    break;
            }
        }

        // A module-local definition carrier selects a declaration this module
        // emits; it does not survive encoding.
        bool LocalCarrier(BirGraphValue node) => !portable
            && (node.LocalMethodDefinition != null || node is BirCallStatic { LocalMethodDefinitionSlot.HasValue: true }
                or BirCallInstance { LocalMethodDefinitionSlot.HasValue: true }
                or BirNewDelegate { LocalMethodDefinitionSlot.HasValue: true }
                or BirNewBoundDelegate { LocalMethodDefinitionSlot.HasValue: true });

        void RequireCall(string kind, TypeNode owner, string member, int arguments, bool selected, Role role)
        {
            if (selected) return;
            switch (role)
            {
                case Role.ObjectSlot when ObjectSlot(member, arguments):
                    return;
                case Role.Await:
                    return;
            }
            Require(kind, owner, member, false, allowLocalOwner: boundary != Boundary.Binder);
        }

        void Require(string kind, TypeNode owner, string member, bool selected, bool allowLocalOwner = true)
        {
            if (selected) return;
            if (allowLocalOwner && owner is TypeNode.Fqn fqn && Own(fqn)) return;
            throw new InvalidOperationException(
                $"bir2cir: {path}: {Describe(boundary)} {kind} '{(owner as TypeNode.Fqn)?.Name ?? owner?.ToString() ?? "<no owner>"}.{member}' "
                + "carries no selected declaration; its producer must record the declaration it selected");
        }

        // A Kotlin field of another module is selected by its source field
        // identity on a Kotlin-scoped owner; a CLR field by its FieldDef key.
        void RequireField(TypeNode owner, string name, OptionalField<string> sourceField, bool native, BirGraphValue node)
        {
            if (native) return;
            if (owner is TypeNode.Fqn fqn)
            {
                if (sourceField.HasValue && (fqn.KotlinAssembly != null || fqn.DeclarationAssembly == null)) return;
                if (!portable && node.LocalFieldDefinition != null || Own(fqn)) return;
            }
            Require("field access", owner, name, false);
        }

        // A Kotlin event is selected by its declaration identity, on a module-
        // local or Kotlin-scoped owner; a CLR event by its native binding.
        void RequireEvent(TypeNode type, string name, OptionalField<string> declared, bool native)
        {
            if (type is not TypeNode.Fqn owner || declared.HasValue == native
                || declared.HasValue && (owner.Assembly != null || string.IsNullOrEmpty(declared.Value)))
                throw new InvalidOperationException(
                    $"bir2cir: {path}: {Describe(boundary)} event '{(type as TypeNode.Fqn)?.Name}.{name}' must have exactly one selected declaration");
        }
    }

    enum Role { None, ObjectSlot, Await }

    static Role StaticRole(BirCallStatic call) =>
        call.AwaitProtocol.HasValue ? Role.Await
        : call.AnySlot.OrDefault() ? Role.ObjectSlot
        : Role.None;

    static Role InstanceRole(BirCallInstance call) =>
        call.AwaitProtocol.HasValue ? Role.Await
        : call.AnySlot.OrDefault() ? Role.ObjectSlot
        : Role.None;

    static bool IsPrimitiveRecipe(BirPrimitiveOperation call)
    {
        if (call.OwnerType.OrDefault() is not TypeNode.Fqn { DeclarationAssembly: null,
            ProducerRelative: not true, Args: null } owner) return false;
        if (PrimitiveOperatorLowering.PrimitiveMemberOperator(owner.Name, call.Op.OrDefault(), call.Args.Value.Length).HasValue)
            return true;
        if (call.Args.Value.Length != 1 || call.Ret.Value is not TypeNode.Fqn { Args: null } result) return false;
        if (PrimitiveOperatorLowering.PrimitiveComparisonDomain(call) != null)
            return result is { Name: "kotlin.Int", DeclarationAssembly: null, ProducerRelative: not true };
        return RangeConstructionLowering.IntrinsicRange(call) is { } range && result.Name == range;
    }

    // An Object slot is the role itself: its Kotlin or CLR spelling and arity.
    static bool ObjectSlot(string member, int arguments) => member switch
    {
        "toString" or "hashCode" or "ToString" or "GetHashCode" => arguments == 0,
        "equals" or "Equals" => arguments == 1,
        _ => false,
    };

    static TypeNode StaticOwner(BirCallStatic call) =>
        call.Owner.OrDefault() ?? call.CalleeOwner.OrDefault() ?? call.OwnerType.OrDefault();

    // Payloads can carry inherited dispatch as a lineage. On
    // entry to the physical binder it must already be an exact operand.
    static bool CanDeferLineage(BirCallInstance call, Boundary boundary)
    {
        if (boundary == Boundary.Binder || call.OwnerType.OrDefault() is not TypeNode.Fqn owner) return false;
        if (owner.Assembly != null)
            return InheritedMemberOwnerBinding.NativeAncestorWitnesses(call)?.Any() == true;
        return call.Overrides.OrEmpty().Any(edge => edge.Owner.HasValue
            && (edge.DeclarationId.HasValue || edge.NativeMethodKey.HasValue
                || edge.InheritedTargets.OrEmpty().Any(target =>
                    target.Owner.HasValue && (target.DeclarationId.HasValue || target.NativeMethodKey.HasValue))));
    }

    static string Describe(Boundary boundary) => boundary switch
    {
        Boundary.Materialized => "materialized payload",
        Boundary.Outgoing => "outgoing payload",
        _ => "bound",
    };
}
