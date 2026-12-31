using System;
using System.Collections.Generic;
using System.Linq;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class InheritedMemberOwnerBinding
{
    // Interpret trusted projection metadata while the Kotlin owner frame is
    // intact. Defaults and inline bodies retain the closed selected application.
    internal static void CloseNativeOverrideOwners(BirGraphValue node)
    {
        static TypeNode Close(TypeNode owner, bool selected, SourceDeclarationType projected)
        {
            if (!selected)
                throw new InvalidOperationException("Projected CLR override has no selected MethodDef key");
            return NetInteropBinding.SelectedProjectedInstanceOwner(owner, projected);
        }
        if (node is BirOverride edge && edge.ProjectedDeclaringOwner.HasValue)
        {
            edge.Owner = Close(edge.Owner.OrDefault(), edge.NativeMethodKey.HasValue, edge.ProjectedDeclaringOwner.Value);
            edge.ProjectedDeclaringOwner = default;
        }
        else if (node is BirInheritedOverrideTarget target && target.ProjectedDeclaringOwner.HasValue)
        {
            target.Owner = Close(target.Owner.OrDefault(), target.NativeMethodKey.HasValue, target.ProjectedDeclaringOwner.Value);
            target.ProjectedDeclaringOwner = default;
        }
        node.VisitChildren(CloseNativeOverrideOwners);
    }

    // Project source owners, including the identity already selected by Kotlin.
    // Physical member signatures, dispatch and result closure are resolved later.
    internal static void ProjectOwners(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex references,
        Func<BirOverride, int, bool> isPublishedDeclaration)
    {
        var shapes = new Dictionary<string, TypeShape>(StringComparer.Ordinal);
        var declarations = new Dictionary<string, BirGraphValue>(StringComparer.Ordinal);
        foreach (var root in roots)
        foreach (var declaration in root.Types.OrEmpty())
        {
            var shape = SourceShape(declaration);
            if (shape == null || shape.Name == null) continue;
            shapes[shape.Name] = shape;
            declarations[shape.Name] = (BirGraphValue)declaration;
        }
        void Walk(BirGraphValue node, TypeNode.Fqn enclosing)
        {
            if (node == null || node is IBirExecutablePayload) return;
            var definition = node is IBirTypeDeclaration type ? SourceShape(type) : null;
            if (definition?.Name is string name && declarations.TryGetValue(name, out var selected)
                && ReferenceEquals(selected, node) && HasSourceMethods(node))
            {
                var arity = shapes[name].TypeParamCount;
                enclosing = new(name, arity == 0 ? null
                    : Enumerable.Range(0, arity).Select(index => (TypeNode)new TypeNode.Tv("type", index)).ToArray());
            }
            if (node is BirCallInstance call && !HasSelectedPhysicalOwner(call) && call.Overrides.HasValue
                && call.Overrides.Value.SingleOrDefault(edge => edge.SelectedPublicDeclaration.OrDefault()) is { } declaredEdge
                && (isPublishedDeclaration(declaredEdge, call.ApplicationTypeArguments.OrEmpty().Length)
                    || InheritsAliasContract(call, declaredEdge)))
            {
                // A Kotlin receiver inherits the selected declaration's ABI even
                // when that declaration redeclares an intrinsic on a parent.
                RequireDeclaredApplication(call, declaredEdge.Owner.Value, shapes, references);
                // Sig is declaration-relative: the inherited view can reorder
                // owner variables or wrap them in a constructed argument.
                if (call.Sig.HasValue && declaredEdge.DeclarationId.OrDefault() is { } id
                    && (references?.DeclarationOverrideParameters(id) ?? references?.KotlinValueSignature(id).Parameters) is { } signature)
                    call.Sig = signature.Select(BirGraphValue.CopyType).ToArray();
                call.Target = BirInstanceTarget.Kotlin(BirGraphValue.CopyType(declaredEdge.Owner.Value),
                    declaredEdge.DeclarationId, overrides: call.Overrides, anySlot: call.AnySlot);
                // Capture analysis precedes owner projection. Its construction
                // witness belongs to this same selected source declaration.
                if (call._capturedGenericArgument.HasValue)
                    call._capturedGenericTarget = declaredEdge.DeclarationId;
            }
            if (node is not BirCallInstance nativeCall || !ApplySelectedNativeAncestor(nativeCall, shapes, references))
                BindSource(node, shapes, references, enclosing);
            node.VisitChildSlots(slot => Walk(slot.Value, enclosing));
        }
        foreach (var root in roots) Walk(root, null);

        // An alias receiver already has a static dispatch view of its own.
        // A Kotlin subtype without one must use the selected interface application.
        bool InheritsAliasContract(BirCallInstance call, BirOverride edge) =>
            call.Target.Kind.OrDefault() == "inherited" && edge.DeclarationId.HasValue
            && call.OwnerType.OrDefault() is TypeNode.Fqn receiver
            && edge.Owner.OrDefault() is TypeNode.Fqn declaring
            && references != null && !references.TryResolveClrOwner(receiver, out _, out _)
            && references.TryResolveClrOwner(declaring, out _, out var kind) && kind == "interface";
    }

    // An inherited CLR view need not have its own MethodDef. The override
    // already identifies both the exact definition and how it is constructed
    // in the dispatch owner's frame. Project that edge, not the receiver value.
    static bool ApplySelectedNativeAncestor(BirCallInstance call, IReadOnlyDictionary<string, TypeShape> shapes,
        ReferenceMetadataIndex references)
    {
        if (NativeAncestorWitnesses(call) is not { } witnesses) return false;
        var targets = witnesses.Distinct().Take(2).ToArray();
        if (targets.Length == 0) return false;
        if (targets.Length != 1)
            throw new InvalidOperationException($"bir2cir: inherited CLR call '{((TypeNode.Fqn)call.OwnerType.Value).Name}.{call.Method.OrDefault()}' has multiple selected declaring applications");
        var (key, owner) = targets[0];
        RequireDeclaredApplication(call, owner, shapes, references);
        call.Target = BirInstanceTarget.Native(owner, key, overrides: call.Overrides);
        return true;
    }

    static void RequireDeclaredApplication(BirCallInstance call, TypeNode owner,
        IReadOnlyDictionary<string, TypeShape> shapes, ReferenceMetadataIndex references)
    {
        if (call.OwnerType.OrDefault() is not TypeNode.Fqn receiver || owner is not TypeNode.Fqn selected
            || !ConstructedOwners(receiver, selected, shapes, references, sourceFrames: true)
                .Any(reached => FitsSelectedFrame(selected, reached, references)))
            throw new InvalidOperationException($"bir2cir: inherited call '{call.Method.OrDefault()}' "
                + "selects a declaring application outside its receiver hierarchy");
    }

    internal static IEnumerable<(string Key, TypeNode Owner)> NativeAncestorWitnesses(BirCallInstance call)
    {
        if (HasSelectedPhysicalOwner(call) || call.DeclarationId.HasValue
            || call.ExternalMember.HasValue || call.AwaitProtocol.HasValue || call.AnySlot.OrDefault()
            || call.Prop.HasValue || call.PropertyAccessor.HasValue
            || call.OwnerType.OrDefault() is not TypeNode.Fqn receiver
            || call.Overrides.OrEmpty().Length == 0) return null;
        var selectedKey = call.NativeMethodKey.OrDefault();
        if (selectedKey == null && receiver.Assembly == null) return null;
        if (selectedKey != null && receiver.Assembly != null) return null;
        var edges = call.Overrides.OrEmpty();
        if (selectedKey == null)
        {
            var explicitEdges = edges.Where(edge => edge.SelectedPublicDeclaration.OrDefault()).ToArray();
            if (explicitEdges.Length != 0) edges = explicitEdges;
        }
        // A selected key on a Kotlin receiver can still name a CLR ancestor.
        // Its matching lineage supplies the declaring application, not a new selection.
        return edges
            .Where(edge => edge.Kind.OrDefault() == "method" && edge.NativeMethodKey.HasValue
                && (selectedKey == null || edge.NativeMethodKey.Value == selectedKey)
                && edge.Owner.OrDefault() is TypeNode.Fqn { Assembly: not null })
            .Select(edge => (Key: edge.NativeMethodKey.Value,
                Owner: SupertypeGraph.SubstOwnerTvs(edge.Owner.Value, receiver.Args ?? [])));
    }

    static TypeShape SourceShape(IBirTypeDeclaration declaration) => declaration switch {
        BirClassDefinition type => new() { Name = type.Name.OrDefault(), Kind = type.Kind.OrDefault(),
            TypeParamCount = type.CapturedTypeParams.OrEmpty().Length + type.TypeParams.OrEmpty().Length,
            Base = type.Base.OrDefault() as TypeNode.Fqn, Interfaces = type.Interfaces.OrEmpty().OfType<TypeNode.Fqn>().ToArray() },
        BirInterfaceDefinition type => new() { Name = type.Name.OrDefault(), Kind = type.Kind.OrDefault(),
            TypeParamCount = type.CapturedTypeParams.OrEmpty().Length + type.TypeParams.OrEmpty().Length,
            Base = type.Base.OrDefault() as TypeNode.Fqn, Interfaces = type.Interfaces.OrEmpty().OfType<TypeNode.Fqn>().ToArray() },
        BirEnumDefinition type => new() { Name = type.Name.OrDefault(), Kind = type.Kind.OrDefault(),
            TypeParamCount = type.CapturedTypeParams.OrEmpty().Length + type.TypeParams.OrEmpty().Length,
            Base = type.Base.OrDefault() as TypeNode.Fqn, Interfaces = type.Interfaces.OrEmpty().OfType<TypeNode.Fqn>().ToArray() },
        _ => null,
    };

    // Bind surviving abstract obligations before representation projects their
    // selected override applications. The source and physical applications
    // may have different argument vectors; neither is a search key for the other.
    internal static void BindAbstractObligations(IReadOnlyList<BirFileDeclaration> roots)
        => VisitAbstractObligationCalls(roots, (call, method) => {
            call.LocalMethodDefinition = RuntimeMethodDefinitions.IdentityOf(method);
            call.Virtual = true;
        });

    // A merged inherited call has no single source MethodDef. Preserve the
    // selected view occurrence for its frame, without publishing a Kotlin ID
    // or binding the runtime call before the ordinary obligation pass.
    internal static IReadOnlyDictionary<BirGraphValue, BirFunctionDeclaration> SelectMergedAbstractObligations(
        IReadOnlyList<BirFileDeclaration> roots)
    {
        var targets = new Dictionary<BirGraphValue, BirFunctionDeclaration>(ReferenceEqualityComparer.Instance);
        VisitAbstractObligationCalls(roots, (call, method) => targets.Add(call, method), mergedOnly: true);
        return targets;
    }

    static void VisitAbstractObligationCalls(IReadOnlyList<BirFileDeclaration> roots,
        Action<BirCallInstance, BirFunctionDeclaration> bind, bool mergedOnly = false)
    {
        var owners = new Dictionary<string, (int Arity, BirFunctionDeclaration[] Obligations)>(StringComparer.Ordinal);
        foreach (var root in roots)
        foreach (var type in root.Types.OrEmpty())
            if (SourceShape(type) is { Name: { } name } shape)
                owners[name] = (shape.TypeParamCount, type.Methods.OrEmpty().Where(method =>
                    method.FakeOverride.OrDefault() && method.Abstract.OrDefault() &&
                    (mergedOnly ? !method.PropertyAssociation.HasValue && method.TypeParams.OrEmpty().Length != 0
                        && method.Overrides.OrEmpty().Where(edge => edge.DeclarationId.HasValue).Take(2).Count() == 2
                        : method.Overrides.OrEmpty().Any(edge => edge.DeclarationId.HasValue))).ToArray());
        if (mergedOnly && owners.Values.All(owner => owner.Obligations.Length == 0)) return;
        foreach (var root in roots) Visit(root);

        void Visit(BirGraphValue node)
        {
            if (node is null or IBirExecutablePayload) return;
            if (node is BirCallInstance { DeclarationId.IsPresent: false, MemberRef.IsPresent: false,
                    LocalMethodDefinition: null, Overrides.HasValue: true } call && !call.Super.OrDefault()
                && (!mergedOnly || call.Target.Kind.OrDefault() == "inherited"
                    && call.ApplicationTypeArguments.OrEmpty().Length != 0)
                && call.OwnerType.OrDefault() is TypeNode.Fqn { DeclarationAssembly: null } owner
                && owners.TryGetValue(owner.Name, out var target) && target.Obligations.Length != 0
                && (owner.Args?.Length ?? 0) == target.Arity)
            {
                var args = owner.Args ?? [];
                var selected = Applications(call.Overrides.Value, args);
                if (selected.Count >= (mergedOnly ? 2 : 1))
                {
                    var matches = target.Obligations.Where(method =>
                        selected.SetEquals(Applications(method.Overrides.Value, args))).Take(2).ToArray();
                    if (matches is [var method]) bind(call, method);
                }
            }
            node.VisitChildren(Visit);
        }

        static HashSet<(string Id, TypeNode Owner)> Applications(IEnumerable<BirOverride> edges, TypeNode[] arguments)
            => edges.Where(edge => edge.DeclarationId.HasValue && edge.Owner.HasValue)
                .Select(edge => (edge.DeclarationId.Value, SubstOwnerTvs(edge.Owner.Value, arguments))).ToHashSet();
    }

    static bool HasSourceMethods(BirGraphValue node) => node switch {
        BirClassDefinition type => type.Methods.HasValue, BirInterfaceDefinition type => type.Methods.HasValue,
        BirEnumDefinition type => type.Methods.HasValue, _ => false,
    };

    static TypeNode.Fqn ReceiverStamp(IBirExpression expression) => (expression switch {
        BirCallStatic value => value.Sty.OrDefault(), BirCallInstance value => value.Sty.OrDefault(),
        BirCallLocal value => value.Sty.OrDefault(), BirFieldGet value => value.Sty.OrDefault(),
        BirStaticFieldGet value => value.Sty.OrDefault(), BirFieldSetExpression => null,
        BirConstrainedCall value => value.Sty.OrDefault(), BirGenericStatic value => value.Sty.OrDefault(),
        BirGenericInstance value => value.Sty.OrDefault(), BirNativeStatic value => value.Sty.OrDefault(),
        BirNativeInstance value => value.Sty.OrDefault(), BirPropertyGet value => value.Sty.OrDefault(),
        BirGraphValue value => value.ResultTypeStamp, _ => null,
    }) as TypeNode.Fqn;

    static void BindSource(BirGraphValue node, IReadOnlyDictionary<string, TypeShape> shapes,
        ReferenceMetadataIndex references, TypeNode.Fqn enclosing)
    {
        if (HasSelectedPhysicalOwner(node)) return;
        var facts = node switch {
            BirCallInstance call => (call.OwnerType.OrDefault(), call.Recv.OrDefault(), call.Super.OrDefault()),
            BirNewBoundDelegate call => (call.OwnerType.OrDefault(), call.Recv.OrDefault(), false),
            BirBoundClrDelegate call => (call.ClrType.OrDefault(), call.Recv.OrDefault(), false),
            BirNativeInstance call => (call.Type.OrDefault(), call.Recv.OrDefault(), call.Super.OrDefault()),
            BirPropertyGet call => (call.Type.OrDefault(), call.Recv.OrDefault(), call.Super.OrDefault()),
            BirPropertySet call => (call.Type.OrDefault(), call.Recv.OrDefault(), call.Super.OrDefault()),
            BirEventAdd call => (call.Type.OrDefault(), call.Recv.OrDefault(), false),
            BirEventRemove call => (call.Type.OrDefault(), call.Recv.OrDefault(), false),
            _ => ((TypeNode)null, (IBirExpression)null, false),
        };
        if (facts.Item1 is not TypeNode.Fqn owner) return;
        var projected = ProjectUseOwner(owner, ReceiverStamp(facts.Item2), facts.Item2 is BirThis, facts.Item3,
            enclosing, shapes, references, sourceFrames: true);
        if (projected == null) return;
        switch (node)
        {
            case BirCallInstance call: call.Target = call.Target.WithOwnerType(projected); break;
            case BirNewBoundDelegate call: call.OwnerType = projected; call.CalleeOwner = projected; break;
            case BirBoundClrDelegate call: call.ClrType = projected; break;
            case BirNativeInstance call: call.Type = projected; break;
            case BirPropertyGet call: call.Type = projected; break;
            case BirPropertySet call: call.Type = projected; break;
            case BirEventAdd call: call.Type = projected; break;
            case BirEventRemove call: call.Type = projected; break;
        }
    }
}
