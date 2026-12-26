using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CollectionBclSlotSynthesis
{
    internal static void ApplyAll(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs, CurrentDeclarationBindings bindings,
        Func<TypeNode, TypeNode> physicalType,
        Action<BirFileDeclaration, IBirTypeDeclaration, IReadOnlyList<BirFunctionDeclaration>> publishMethods)
    {
        ArgumentNullException.ThrowIfNull(physicalType);
        ArgumentNullException.ThrowIfNull(publishMethods);
        // Freeze the whole current module before adding slots. A base/interface
        // in a later file participates in exactly the same constructed closure.
        var definitions = SupertypeGraph.CollectSource(roots);
        var declarations = new Dictionary<string, (BirFileDeclaration File, IBirTypeDeclaration Owner)>(StringComparer.Ordinal);
        foreach (var file in roots)
        foreach (var owner in file.Types.OrEmpty())
            if (owner.Name.HasValue) declarations[owner.Name.Value] = (file, owner);

        foreach (var definition in definitions.Values)
        {
            var (file, owner) = declarations[definition.Name];
            var contracts = owner is BirClassDefinition cls && cls.DotktKotlinMutableCollectionContract.HasValue
                ? cls.DotktKotlinMutableCollectionContract.Value.Types.Select(physicalType)
                    .OfType<TypeNode.Fqn>().Select(CollectionFace).OfType<TypeNode.Fqn>().ToList()
                : new List<TypeNode.Fqn>();
            if (owner is BirClassDefinition contractOwner) contractOwner.DotktKotlinMutableCollectionContract = default;
            if (definition.Kind != "class" || contracts.Count == 0 || !owner.Interfaces.HasValue) continue;
            var owned = contracts.Select(FaceKey).ToHashSet();
            foreach (var list in contracts.Where(contract => contract.Name == IList))
                owned.Add(FaceKey(new TypeNode.Fqn(ICollection, list.Args)));
            var faces = SupertypeGraph.Reachable(new SupertypeGraph.Def { Interfaces = definition.Interfaces }, definitions, refs)
                .Where(edge => edge.isInterface).Select(edge => CollectionFace(edge.spec))
                .OfType<TypeNode.Fqn>().Where(face => owned.Contains(FaceKey(face))).ToList();
            if (faces.Count == 0) continue;
            // This closure starts only at the interfaces stated on this class.
            // Restating a face remaps its CLR slots even if a base also implements it.
            var interfaces = owner.Interfaces.Value.ToList();
            var stated = interfaces.OfType<TypeNode.Fqn>().Select(CollectionFace).OfType<TypeNode.Fqn>().Select(FaceKey).ToHashSet();
            TypeNode collectionElement = null, listElement = null;
            foreach (var face in faces)
            {
                if (face.Name == IList) listElement ??= face.Args[0];
                else collectionElement ??= face.Args[0];
                if (stated.Add(FaceKey(face))) interfaces.Add(BirGraphValue.CopyType(face));
            }
            owner.Interfaces = interfaces.ToArray();
            if (collectionElement == null && listElement == null) continue;
            var methods = owner.Methods.OrEmpty().ToList();
            var appended = new List<BirFunctionDeclaration>();
            void AddSlot(BirFunctionDeclaration slot, string slotOwner, TypeNode element, Func<BirCallInstance> query = null)
            {
                var name = slot.Name.Value;
                var target = ClrMemberResolution.CompilerCoreInterfaceSlot(refs, new TypeNode.Fqn(slotOwner, [element]),
                    name, slot.Params.Value.Select(FunctionSignatureIdentity.SignatureType).ToArray(), slot.Ret.Value);
                // An authored override can use implicit dispatch. Its selected slot,
                // not the existence of a public namesake, discharges this obligation.
                if (methods.SelectMany(method => method.ClrInterfaceImpls.OrEmpty()
                    .Concat(DeclarationSignatureIdentity.SelectedInterfaceSlots(method))).Any(impl =>
                    impl.SelectedReferenceMethod == target.SelectedReferenceMethod &&
                    impl.Owner.OrDefault() is TypeNode.Fqn face && FaceKey(face) == FaceKey((TypeNode.Fqn)target.Owner.Value))) return;
                if (methods.Any(method => method.Name.OrDefault() == name))
                {
                    var fresh = "dotkt$native$" + name;
                    while (methods.Any(method => method.Name.OrDefault() == fresh)) fresh += "$";
                    slot.Name = fresh; slot.Vis = "private"; slot.ClrFinal = true;
                }
                slot.ClrInterfaceImpls = new[] { target };
                if (query != null) slot.Body = new IBirStatement[] { new BirReturn { Value = query() } };
                methods.Add(slot); appended.Add(slot);
            }
            void AddQuery(string name, TypeNode element, string result, string face, string provider, string role)
            {
                var input = new BirParameter { Name = "element", Type = BirGraphValue.CopyType(element) };
                var slot = SourceMethod(name, [input], new TypeNode.Fqn(result), []);
                AddSlot(slot, face, element, () => CollectionSlotCall(refs, bindings, provider, role,
                    new BirThis(), new TypeNode.Fqn(result), [new TypeNode.Fqn("System.Object")],
                    [new BirCast { Type = new TypeNode.Fqn("System.Object"), E = new BirLocal { Binding = input.Binding } }]));
            }
            if (collectionElement != null)
            {
                AddQuery("Contains", collectionElement, "System.Boolean", ICollection, KotlinCollectionSlotSynthesis.CollectionDefaultSlots, "dotktContains");
                AddSlot(ConstBoolGetterSource("get_IsReadOnly"), ICollection, collectionElement);
                AddSlot(CopyToSource(refs, collectionElement), ICollection, collectionElement);
            }
            if (listElement != null)
                AddQuery("IndexOf", listElement, "System.Int32", IList, KotlinCollectionSlotSynthesis.ListDefaultSlots, "dotktIndexOf");
            owner.Methods = methods.ToArray();
            if (appended.Count != 0) publishMethods(file, owner, appended);
        }
    }

    static BirFunctionDeclaration SourceMethod(string name, BirParameter[] parameters, TypeNode result, IBirStatement[] body) => new() {
        Name = name, Static = false, Override = false, Virtual = true, Abstract = false,
        Vis = "public", Params = parameters, Ret = result, Body = body,
    };

    // These bodies are born after physical name allocation and ordinary call binding.
    // Consume the original protocol selection even when its declaration has moved.
    internal static BirCallInstance CollectionSlotCall(ReferenceMetadataIndex refs, CurrentDeclarationBindings bindings,
        string provider, string role, IBirExpression receiver, TypeNode result, TypeNode[] signature, IBirExpression[] arguments)
    {
        var slot = refs.CompilerRuntimeInstanceSlot(provider, role, arguments.Length);
        if (slot.Reference is { } method)
        {
            var reference = ClrMemberReferences.MemberRefOf(refs, null, method, MemberRefNode.Kinds.Method,
                method.DeclaringType, []);
            return ClrMemberResolution.SelectedPhysicalInstanceCall(reference, receiver, arguments, result);
        }
        var local = bindings.RequireLocalMethod(slot.Owner.Name, slot.Identity);
        return ClrMemberResolution.SelectedPhysicalInstanceCall(slot.Owner, local, receiver, arguments, signature, result);
    }

    static BirFunctionDeclaration ConstBoolGetterSource(string name)
        => SourceMethod(name, Array.Empty<BirParameter>(), new TypeNode.Fqn("System.Boolean"),
            new IBirStatement[] { new BirReturn { Value = OptionalField<IBirExpression>.Of(new BirConstant {
                Type = new TypeNode.Fqn("System.Boolean"), Value = new BirLiteral.BooleanLiteral(false),
            }) } });

    internal static BirFunctionDeclaration CopyToSource(ReferenceMetadataIndex refs, TypeNode element)
    {
        var parameters = CopyToParameters(element);
        return SourceMethod("CopyTo", parameters, new TypeNode.Fqn("void"), CopyToBody(refs, element, parameters));
    }

    internal static BirParameter[] CopyToParameters(TypeNode element) => [
        new BirParameter { Name = "array", Type = new TypeNode.Array(BirGraphValue.CopyType(element)) },
        new BirParameter { Name = "arrayIndex", Type = new TypeNode.Fqn("System.Int32") },
    ];

    // E is already physical. Preserve the selected interface slots and
    // dispose the original cursor even if the array write throws.
    internal static IBirStatement[] CopyToBody(ReferenceMetadataIndex refs, TypeNode element, BirParameter[] parameters)
    {
        static BirLocal Local(OptionalField<BirLocalBinding> binding) => new() { Binding = binding };
        BirCallInstance Call(TypeNode.Fqn owner, string name, IBirExpression receiver) =>
            ClrMemberResolution.CompilerCoreInstanceCall(refs, owner, name, receiver, [], []);
        var factory = Call(new TypeNode.Fqn("System.Collections.Generic.IEnumerable`1", [element]), "GetEnumerator", new BirThis());
        var iterator = (TypeNode.Fqn)factory.Ret.Value;
        var cursor = new BirVariable { Type = BirGraphValue.CopyType(iterator), Init = OptionalField<IBirExpression>.Of(factory) };
        var index = new BirVariable { Type = new TypeNode.Fqn("System.Int32"), Init = Local(parameters[1].Binding) };
        var loop = new BirWhile {
            Cond = OptionalField<IBirExpression>.Of(Call(new TypeNode.Fqn("System.Collections.IEnumerator"), "MoveNext", Local(cursor.Binding))),
            Body = new IBirStatement[] {
                new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(new BirArraySet {
                    Array = Local(parameters[0].Binding), Index = Local(index.Binding), Elem = BirGraphValue.CopyType(element),
                    Value = OptionalField<IBirExpression>.Of(Call(iterator, "get_Current", Local(cursor.Binding))),
                }) },
                new BirSetLocal { Binding = index.Binding, Value = OptionalField<IBirExpression>.Of(new BirBinaryOperation {
                    Op = "+", Lhs = Local(index.Binding), Rhs = new BirConstant { Type = new TypeNode.Fqn("System.Int32"), Value = new BirLiteral.IntegerLiteral(1) },
                }) },
            },
        };
        return [
                cursor, index,
                new BirTry { Body = new IBirStatement[] { loop }, Catches = Array.Empty<BirCatch>(), Finally = new IBirStatement[] {
                    new BirExpressionStatement { Expr = OptionalField<IBirExpression>.Of(Call(new TypeNode.Fqn("System.IDisposable"), "Dispose", Local(cursor.Binding))) },
                } },
            ];
    }
}
