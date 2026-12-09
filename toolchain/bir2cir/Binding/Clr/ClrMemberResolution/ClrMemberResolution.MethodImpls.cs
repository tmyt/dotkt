using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// A clrBaseImpls entry is an ECMA-335 MethodImpl declaration operand. Local declarations can be linked directly to
// their MethodBuilder, but an external declaration must cross CIR as the same complete member identity as a call.
// KotlinOverrideSlotBridge authors the semantic wiring and its constructed slot descriptor; this final physical pass
// resolves that descriptor against the compile-reference universe and replaces selection with one scalar reference.
static partial class ClrMemberResolution
{
    static void ResolveExternalBaseMethodImpls(ReferenceMetadataIndex bindingReferences, BirGraphValue node, IReadOnlySet<string> localTypes)
    {
        if (node == null || node is IBirExecutablePayload) return;
        if (node is BirFunctionDeclaration method)
            foreach (var descriptor in method.ClrBaseImpls.OrEmpty())
                ResolveExternalBaseMethodImpl(bindingReferences, descriptor, localTypes);
        node.VisitChildren(child => ResolveExternalBaseMethodImpls(bindingReferences, child, localTypes));
    }

    static void ResolveExternalBaseMethodImpl(ReferenceMetadataIndex bindingReferences, BirMethodImpl descriptor, IReadOnlySet<string> localTypes)
    {
        if (descriptor.MemberRef.HasValue) return;
        if (descriptor.Owner.OrDefault() is not TypeNode.Fqn ownerSpec
            || (ownerSpec.DeclarationAssembly == null && localTypes.Contains(ownerSpec.Name))) return;
        var name = descriptor.Member.OrDefault();
        // A metadata-only Kotlin declaration can retain its source MethodDef
        // name while the runtime declaration adopts its selected CLR override
        // allocation. The slot pass carries both identities explicitly.
        var referenceName = descriptor.ReferenceMember.OrDefault() ?? name;
        var arity = descriptor.Arity.HasValue ? descriptor.Arity.Value : -1;
        var rawReturn = descriptor.Ret.OrDefault();
        var ret = rawReturn == null ? null : BirTypeLowering.CanonicalPhysicalSlotType(rawReturn);
        if (name == null || arity < 0 || ret == null || !descriptor.Params.HasValue)
            throw new InvalidOperationException(
                $"bir2cir: external base MethodImpl for '{ownerSpec.Name}' is missing its exact slot descriptor");
        var parameters = descriptor.Params.Value.Select((type, index) =>
                BirTypeLowering.CanonicalPhysicalSlotType(type
                    ?? throw new InvalidOperationException(
                        $"bir2cir: external base MethodImpl '{ownerSpec.Name}.{name}' parameter #{index} is malformed")))
            .ToList();
        var open = ResolveOwnerType(ownerSpec, refs: bindingReferences)
            ?? throw new InvalidOperationException(
                $"bir2cir: external base MethodImpl owner '{ownerSpec.Name}' does not resolve in the compile-reference universe");
        if (descriptor.SelectedReferenceMethod is { } exact)
        {
            if (!exact.IsVirtual || exact.DeclaringType.IsInterface || exact.GetGenericArguments().Length != arity
                || !ExternalMethodImplSlotMatches(localTypes, bindingReferences, exact, open, ownerSpec.Args, parameters, ret))
                throw new InvalidOperationException($"bir2cir: external base MethodImpl '{ownerSpec.Name}.{name}' disagrees with its selected declaration");
            Bind(exact);
            return;
        }
        // The bridge descriptor names the constructed supertype through which Kotlin reached the slot.  The actual
        // CLR declaration may live on any of that type's base classes.  Reflection's inherited method set preserves
        // that distinction, and MemberRefOf projects the winner's actual declaring type through `open`; restricting
        // this search to DeclaredOnly would reject a perfectly exact descriptor solely because it arrived through an
        // intermediate base.
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        var candidates = open.GetMethods(flags)
            .Where(method => method.Name == referenceName && method.IsVirtual
                && method.GetGenericArguments().Length == arity
                && method.GetParameters().Length == parameters.Count
                && (method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly))
            .ToList();
        // GetMethods returns declarations in their OPEN declaring-type frames.  Specialize each through the
        // constructed owner edge before comparing it with the already-constructed descriptor: a Base<T,U> that
        // declares M(T) and M(U) must become distinguishable when reached through Base<Int32,String>.
        var matches = ClrDeclarationMatching.MostDerived(candidates.Where(candidate =>
            ExternalMethodImplSlotMatches(localTypes, bindingReferences, candidate, open, ownerSpec.Args, parameters, ret)).ToList());
        var description = $"external base MethodImpl={ownerSpec.Name}.{name}({DescArgs(parameters)}):{ret}";
        if (matches.Count == 0) throw ClrDeclarationMatching.NoMatch(description, candidates);
        if (matches.Count > 1) throw ClrDeclarationMatching.Malformed(description, matches);
        Bind(matches[0]);

        void Bind(MethodInfo winner)
        {
            var reference = ClrMemberReferences.MemberRefOf(bindingReferences, localTypes, winner, MemberRefNode.Kinds.Method, open,
                ownerSpec.Args ?? Array.Empty<TypeNode>());
            descriptor.MemberRef = BirMemberReference.FromPhysical(reference with { Name = name });
            descriptor.ReferenceMember = default;
        }
    }

    static bool ExternalMethodImplSlotMatches(IReadOnlySet<string> bindingLocalTypes, ReferenceMetadataIndex bindingReferences, MethodInfo candidate, Type open, TypeNode[] ownerArgs,
        IReadOnlyList<TypeNode> parameters, TypeNode ret)
    {
        // Reflection may express an inherited member in the receiver's frame.
        // Substitute the declaration's own signature through the declaring edge once.
        candidate = (MethodInfo)ClrMemberReferences.OpenDeclarationOf(candidate);
        var declarer = ClrMemberReferences.DeclaringTypeRef(bindingReferences, bindingLocalTypes, candidate, open, ownerArgs ?? Array.Empty<TypeNode>()) as TypeNode.Fqn;
        var declaringArgs = declarer?.Args ?? Array.Empty<TypeNode>();
        // The descriptor is already physical. Compare the same shipped
        // declaration that MemberRefOf will reference, not its logical twin.
        var shipped = bindingReferences.PhysicalTwinOf(candidate) ?? candidate;
        if (bindingReferences.TryExactLinkMethodSignature(shipped) is not { } signature) return false;
        var candidateParameters = signature.Parameters
            .Select(type => MethodImplComparisonType(
                SupertypeGraph.SubstOwnerTvs(type, declaringArgs), bindingReferences)).ToArray();
        var candidateReturn = MethodImplComparisonType(
            SupertypeGraph.SubstOwnerTvs(signature.Return, declaringArgs),
            bindingReferences);
        var descriptorParameters = parameters.Select(type => MethodImplComparisonType(type, bindingReferences)).ToArray();
        var descriptorReturn = MethodImplComparisonType(ret, bindingReferences);
        return candidateParameters.Length == parameters.Count
            && candidateParameters.Where((type, index) => type != descriptorParameters[index]).Any() == false
            && candidateReturn == descriptorReturn;
    }

    // A memberRef keeps the target's exact metadata spelling (`List`1`, nested `+`) but the MethodImpl descriptor is
    // ordinary CIR type vocabulary (arity-free, dotted).  Selection compares those two vocabularies structurally;
    // MemberRefOf retains the exact reflected name. Comparing two physical hierarchy edges instead
    // resolves their classifiers through the reference index, since flattening can merge distinct TypeDefs.
    static TypeNode MethodImplComparisonType(TypeNode type) => MethodImplComparisonType(type, null);

    internal static TypeNode MethodImplComparisonType(TypeNode type, ReferenceMetadataIndex ownerIndex) =>
        PhysicalSlotIdentityKey(type, ownerIndex);

    internal static TypeNode SelectedPhysicalSlotKey(TypeNode type, ReferenceMetadataIndex ownerIndex, bool linkedDefinition = false,
        bool valueShape = false) =>
        PhysicalSlotIdentityKey(type, ownerIndex, preserveUnresolvedName: true, linkedDefinition: linkedDefinition, valueShape: valueShape);

    static TypeNode PhysicalSlotIdentityKey(TypeNode type, ReferenceMetadataIndex ownerIndex, bool eraseOblivious = false,
        bool preserveUnresolvedName = false, bool linkScopes = false, bool linkedDefinition = false, bool valueShape = false)
    {
        TypeNode Compare(TypeNode child) => PhysicalSlotIdentityKey(child, ownerIndex, eraseOblivious,
            preserveUnresolvedName, linkScopes, linkedDefinition, valueShape);

        TypeNode.Fqn Nominal(TypeNode.Fqn head)
        {
            var args = head.Args?.Select(Compare).ToArray();
            if ((linkedDefinition ? ownerIndex?.LinkedSlotDefinition(head) : ownerIndex?.CallerDefinition(head)) is { } definition)
            {
                var scope = definition.Assembly.GetName().Name;
                return new TypeNode.Fqn(ClrDeclarationMatching.PhysicalTypeName(definition), args) {
                    Assembly = ownerIndex.IsCoreSignaturePrimitive(definition) ? null
                        : linkScopes ? ownerIndex.LinkAssemblyName(scope) : scope,
                };
            }
            if (head.DeclarationAssembly != null || preserveUnresolvedName)
                return head with { Args = args, Classifier = null };
            return new TypeNode.Fqn(ownerIndex?.HierarchyComparisonName(head.Name, args?.Length ?? 0)
                ?? ReferenceMetadataIndex.BareOwnerFqn(head.Name).Replace('+', '.'), args);
        }
        // Comparison may normalize wrappers such as Nullable<T> and delegate shapes. Emission may only
        // attach the selected nominal TypeDefs: these arguments have already been physically lowered.
        if (!linkScopes) type = BirTypeLowering.CanonicalPhysicalSlotType(type);
        return type switch
        {
            TypeNode.Fqn f => Nominal(f),
            TypeNode.Array array => new TypeNode.Array(
                Compare(array.Elem), array.Rank, array.SzArray),
            // Compare the document's physical nullable wrapper with metadata's constructed Nullable`1<V>.
            TypeNode.Nullable nullable => linkScopes ? new TypeNode.Nullable(Compare(nullable.Of))
                : Nominal(new TypeNode.Fqn("System.Nullable", [nullable.Of])),
            TypeNode.Oblivious oblivious when eraseOblivious => Compare(oblivious.Of),
            TypeNode.Oblivious oblivious => new TypeNode.Oblivious(Compare(oblivious.Of)),
            TypeNode.ByRef byRef => new TypeNode.ByRef(Compare(byRef.Of)),
            TypeNode.Ptr pointer => new TypeNode.Ptr(Compare(pointer.Of)),
            TypeNode.Mod modifier => new TypeNode.Mod(modifier.Req,
                Compare(modifier.M), Compare(modifier.Of)),
            TypeNode.FnPtr pointer => pointer with {
                Ret = Compare(pointer.Ret),
                Params = pointer.Params.Select(Compare).ToArray(),
            },
            TypeNode.Fn { Clr: not null } fn when !linkScopes => Compare(BirTypeLowering.DelegateFqnOf(fn)),
            // A value descriptor can state a Kotlin function before delegate-family lowering.
            TypeNode.Fn { Suspend: false, Clr: null } fn when valueShape
                && fn.DelegateParams.Length <= BirTypeLowering.CanonicalDelegateMaxArity =>
                Compare(BirTypeLowering.PhysicalDelegate(BirTypeLowering.DelegateReturnSlot(fn), fn.DelegateParams)),
            TypeNode.Fn fn => new TypeNode.Fn(fn.Suspend,
                Compare(fn.Ret), fn.Params.Select(Compare).ToArray(),
                fn.Recv == null ? null : Compare(fn.Recv), fn.Clr,
                fn.Ctx?.Select(Compare).ToArray()),
            _ => type,
        };
    }
}
