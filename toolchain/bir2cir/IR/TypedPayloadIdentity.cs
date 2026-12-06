using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class LexicalDeclarationIds
{
    static int _cloneCounter;
    static int FreshCloneIdentity() => System.Threading.Interlocked.Increment(ref _cloneCounter);

    internal static void Freshen(params BirGraphValue[] roots)
        => Freshen(null, null, roots);

    // Re-name declarations and re-point their selected uses in the same clone.
    // The destination is a physical placement, never an input to selection.
    internal static void RelocateLifts(BirGraphValue body, BirFunctionDeclaration[] methods, string destination,
        Func<string> allocateName)
    {
        var placement = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var method in methods)
        {
            var id = method.DeclarationId.OrDefault();
            if (id == null || !method.Generated.OrDefault() || !method.Static.OrDefault()
                || !method.Params.HasValue || !method.Ret.HasValue || !method.Body.HasValue || !placement.TryAdd(id, allocateName()))
                throw new InvalidOperationException("invalid lifted declaration identity in executable payload");
            method.Name = placement[id];
            method.SemanticOwner = default;
            method.PayloadLift = default;
        }
        Freshen(placement, new TypeNode.Fqn(destination), new[] { body }.Concat(methods).ToArray());
    }

    internal static string LocalLiftTarget(BirGraphValue node) => node switch {
        BirNewDelegate value when !value.MemberRef.HasValue && Local(value.CalleeOwner.OrDefault()) => value.DeclarationId.OrDefault(),
        BirCallStatic value when !value.MemberRef.HasValue && !value.ExternalMember.HasValue && !value.NativeMethodKey.HasValue
            && Local(value.CalleeOwner.OrDefault())
            && Local(value.Owner.OrDefault()) && Local(value.OwnerType.OrDefault()) => value.DeclarationId.OrDefault(),
        _ => null,
    };

    static bool Local(TypeNode owner) => owner is not TypeNode.Fqn { DeclarationAssembly: not null }
        and not TypeNode.Fqn { ProducerRelative: true };

    internal static void WalkBody(BirGraphValue node, Action<BirGraphValue> visit)
    {
        if (node is IBirExecutablePayload or BirDefaultCarrier) return;
        visit(node);
        node.VisitChildren(child => WalkBody(child, visit));
    }

    static void Freshen(IReadOnlyDictionary<string, string> placement, TypeNode.Fqn destination, BirGraphValue[] roots)
    {
        var clone = FreshCloneIdentity();
        var locals = new Dictionary<string, string>(StringComparer.Ordinal);
        var generated = new Dictionary<string, (string Id, bool Static)>(StringComparer.Ordinal);
        foreach (var root in roots)
            if (root != null) WalkBody(root, node => {
                if (node is BirFunctionDeclaration { Params.HasValue: true, Body.HasValue: true, DeclarationId.HasValue: true } method && method.Generated.OrDefault()
                    && !generated.TryAdd(method.DeclarationId.Value, (DeclarationIdentityBinding.PhysicalOnlyId(method.DeclarationId.Value, "clone:" + clone),
                        method.Static.OrDefault())))
                    throw new InvalidOperationException("duplicate generated declaration identity in cloned BIR payload");
                if (node is BirLocalFunction { Id.HasValue: true } local && !locals.TryAdd(local.Id.Value, local.Id.Value + "$clone" + clone))
                    throw new InvalidOperationException($"duplicate local function declaration id '{local.Id.Value}' in one cloned BIR payload");
            });
        if (locals.Count == 0 && generated.Count == 0) return;
        string Rename(string id, bool isStatic) => id != null && generated.TryGetValue(id, out var next) && next.Static == isStatic ? next.Id : id;
        foreach (var root in roots)
            if (root != null) WalkBody(root, node => {
                var lift = LocalLiftTarget(node);
                if (lift != null && placement != null && placement.TryGetValue(lift, out var name))
                {
                    switch (node)
                    {
                        case BirNewDelegate call: call.Method = name; call.CalleeOwner = destination; break;
                        case BirCallStatic call:
                            call.Method = name;
                            call.CalleeOwner = destination;
                            if (call.Owner.HasValue) call.Owner = destination;
                            if (call.OwnerType.HasValue) call.OwnerType = destination;
                            break;
                    }
                }
                switch (node)
                {
                    case BirFunctionDeclaration { Params.HasValue: true, Body.HasValue: true, DeclarationId.HasValue: true } value
                        when value.Generated.OrDefault():
                        value.DeclarationId = Rename(value.DeclarationId.Value, value.Static.OrDefault()); break;
                    case BirCallStatic value when lift != null: value.DeclarationId = Rename(lift, isStatic: true); break;
                    case BirNewDelegate value when lift != null: value.DeclarationId = Rename(lift, isStatic: true); break;
                    case BirNewBoundDelegate value when value.DeclarationId.HasValue && !value.MemberRef.HasValue
                        && Local(value.CalleeOwner.OrDefault()) && Local(value.OwnerType.OrDefault()):
                        value.DeclarationId = Rename(value.DeclarationId.Value, isStatic: false); break;
                    case BirCallInstance value when value.DeclarationId.HasValue && !value.MemberRef.HasValue && !value.ExternalMember.HasValue
                        && !value.NativeMethodKey.HasValue && Local(value.OwnerType.OrDefault()):
                        value.DeclarationId = Rename(value.DeclarationId.Value, isStatic: false); break;
                    case BirCallInline value when value.DeclarationId.HasValue && Local(value.Owner.OrDefault()) && Local(value.Callee.OrDefault()):
                        value.DeclarationId = Rename(value.DeclarationId.Value, isStatic: value.Recvs.OrDefault()?.Dispatch.HasValue != true); break;
                    case BirConstrainedCall value when value.DeclarationId.HasValue && !value.MemberRef.HasValue
                        && !value.NativeMethodKey.HasValue && Local(value.Iface.OrDefault()):
                        value.DeclarationId = Rename(value.DeclarationId.Value, isStatic: false); break;
                    case BirOverride value when value.DeclarationId.HasValue && Local(value.Owner.OrDefault()):
                        value.DeclarationId = Rename(value.DeclarationId.Value, isStatic: false); break;
                    case BirEventAdd value when value.DeclarationId.HasValue && !value.MemberRef.HasValue
                        && Local(value.AccessorOwner.OrDefault()) && Local(value.Type.OrDefault()):
                        value.DeclarationId = Rename(value.DeclarationId.Value, value.Static.OrDefault()); break;
                    case BirEventRemove value when value.DeclarationId.HasValue && !value.MemberRef.HasValue
                        && Local(value.AccessorOwner.OrDefault()) && Local(value.Type.OrDefault()):
                        value.DeclarationId = Rename(value.DeclarationId.Value, value.Static.OrDefault()); break;
                    case BirPropertyGet value when value.DeclarationId.HasValue && !value.MemberRef.HasValue
                        && Local(value.AccessorOwner.OrDefault()) && Local(value.Type.OrDefault()):
                        value.DeclarationId = Rename(value.DeclarationId.Value, value.Static.OrDefault()); break;
                    case BirPropertySet value when value.DeclarationId.HasValue && !value.MemberRef.HasValue
                        && Local(value.AccessorOwner.OrDefault()) && Local(value.Type.OrDefault()):
                        value.DeclarationId = Rename(value.DeclarationId.Value, value.Static.OrDefault()); break;
                }
                switch (node)
                {
                    case BirLocalFunction value when value.Id.HasValue && locals.TryGetValue(value.Id.Value, out var id): value.Id = id; break;
                    case BirCallLocal value when value.Id.HasValue && locals.TryGetValue(value.Id.Value, out var id): value.Id = id; break;
                    case BirLocalFunctionReference value when value.Id.HasValue && locals.TryGetValue(value.Id.Value, out var id): value.Id = id; break;
                }
            });
    }
}

static partial class CallEvalLowering
{
    internal static void FreshenPlanIds(BirGraphValue root)
    {
        void Walk(BirGraphValue node)
        {
            var bindings = node switch {
                BirCallEvaluation plan => plan.Bindings.OrEmpty(), BirConstructor constructor => constructor.DelegationBindings.OrEmpty(),
                _ => Array.Empty<BirCallBinding>(),
            };
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var binding in bindings)
                if (binding.Id.HasValue)
                {
                    var old = binding.Id.Value;
                    var fresh = FreshBindingId();
                    names[old] = fresh;
                    binding.Id = fresh;
                }
            if (names.Count != 0)
                node.Visit(child => {
                    if (child is BirBindingReference { Id.HasValue: true } read && names.TryGetValue(read.Id.Value, out var fresh)) read.Id = fresh;
                });
            node.VisitChildren(Walk);
        }
        Walk(root);
    }
}
