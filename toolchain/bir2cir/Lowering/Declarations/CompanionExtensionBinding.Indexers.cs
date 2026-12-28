using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CompanionExtensionBinding
{
    // Kotlin declares two independent functions, not a property. Keep those
    // declarations in their facades. Only the C# view pairs compatible accessors.
    sealed record IndexerAccessor(BirFileDeclaration File, BirFunctionDeclaration Method, string Role,
        TypeNode Receiver, TypeNode[] Indexes, TypeNode Value, BirTypeParameter[] Parameters);

    static void MaterializeExtensionIndexers(IReadOnlyList<BirFileDeclaration> roots, ReferenceMetadataIndex refs,
        ref ExtensionMarker marker)
    {
        var accessors = new List<IndexerAccessor>();
        foreach (var file in roots)
        foreach (var method in file.Methods.OrEmpty())
        {
            var mods = method.Mods.OrDefault();
            if (mods?.Operator.OrDefault() != true || mods.Suspend.OrDefault() || mods.InlineOnly.OrDefault()
                || method.Generated.OrDefault() || method.RoundtripCallableVisibility.HasValue
                || method.Vis.OrDefault() is not (null or "public")
                || !method.DeclarationId.HasValue || method.Name.OrDefault() is not ("get" or "set")) continue;
            var args = method.Params.OrEmpty();
            if (args.FirstOrDefault()?.Mods.OrDefault()?.ExtensionReceiver.OrDefault() != true
                || args.Any(p => p.Mods.OrDefault()?.Context.OrDefault() == true)) continue;
            var setter = method.Name.Value == "set";
            if (setter != SignatureValueTypes.IsUnitOrVoid(method.Ret.Value)) continue;
            // Kotlin scalar slots may already be object. The native C# face
            // uses the selected method binder, not its erased storage type.
            TypeNode Slot(TypeNode type, TypeNode kotlin) => kotlin is TypeNode.Tv tv
                ? method.NullableRepresentationFrame.OrDefault()?.Variable(tv, NullableRepresentationFrame.Role.Ordinary) ?? tv
                : type;
            var receiver = Slot(args[0].Type.Value, args[0].KotlinType.OrDefault());
            var parameters = method.TypeParams.OrEmpty();
            // C# indexers cannot declare their own type parameters. A generic
            // extension block binds them all through its receiver instead.
            if (parameters.Length != 0)
            {
                var bound = new HashSet<int>();
                TypedExecutableFrames.RewriteType(receiver, tv => {
                    if (tv.Scope == "method") bound.Add(tv.I);
                    return null;
                });
                if (bound.Count != parameters.Length) continue;
            }
            var indexes = args[1..(setter ? ^1 : ^0)].Select(p => Slot(p.Type.Value, p.KotlinType.OrDefault())).ToArray();
            accessors.Add(new(file, method, method.Name.Value, receiver, indexes,
                setter ? Slot(args[^1].Type.Value, args[^1].KotlinType.OrDefault())
                    : Slot(method.Ret.Value, method.RetKotlinType.OrDefault()), parameters));
        }

        var sameIndexes = EqualityComparer<TypeNode[]>.Create((a, b) => a.SequenceEqual(b), a => a.Length);
        foreach (var block in accessors.GroupBy(a => (NamespaceOf(a.File.FileClass.Value), a.Receiver)))
        foreach (var group in block.GroupBy(a => a.Indexes, sameIndexes))
        {
            var members = group.OrderBy(a => a.Role, StringComparer.Ordinal).ToArray();
            var first = members[0];
            if (members.Length > 2 || members.Length == 2 &&
                (first.Role == members[1].Role || first.Value != members[1].Value
                    || !SameBounds(first.Parameters, members[1].Parameters))) continue;
            marker ??= new ExtensionMarker(refs.RuntimeCapabilities.ExtensionMarkerConstructor());
            PublishIndexer(first, members, refs, marker);
        }

        static string NamespaceOf(string owner) => owner[..(owner.LastIndexOf('.') + 1)];

        static bool SameBounds(BirTypeParameter[] left, BirTypeParameter[] right) =>
            left.Length == right.Length && left.Zip(right).All(pair =>
                pair.First.SpecialConstraints.OrEmpty().SequenceEqual(pair.Second.SpecialConstraints.OrEmpty())
                && pair.First.Constraints.OrEmpty().SequenceEqual(pair.Second.Constraints.OrEmpty()));
    }

    static void PublishIndexer(IndexerAccessor first, IndexerAccessor[] members, ReferenceMetadataIndex refs,
        ExtensionMarker marker)
    {
        var key = StableId(first.Method.DeclarationId.Value);
        var container = first.File.FileClass.Value + "$indexers$" + key;
        var markerName = "<M>$" + key;
        var implementations = new List<BirFunctionDeclaration>();
        var signatures = new List<BirFunctionDeclaration>();
        var parameters = PhysicalReceiverTypeParameters(first.Parameters);
        foreach (var parameter in parameters) parameter.RewriteTypeFieldsInPlace(InGroup);
        foreach (var accessor in members)
        {
            var source = accessor.Method;
            var name = accessor.Role + "_Item";
            var owner = accessor.File.FileClass.Value;
            TypeNode[] arguments = accessor.Role == "get" ? [accessor.Receiver, .. accessor.Indexes]
                : [accessor.Receiver, .. accessor.Indexes, accessor.Value];
            var result = accessor.Role == "get" ? accessor.Value : source.Ret.Value;
            var implementation = new BirFunctionDeclaration {
                Name = name, Vis = "public", Static = true, Generated = true, _physicalDeclarationSignature = true,
                Params = source.Params.Value.Select((p, i) => new BirParameter { Name = p.Name, Type = arguments[i] }).ToArray(),
                Ret = result, TypeParams = accessor.Parameters.Select(p => (BirTypeParameter)p.DeepClone()).ToArray(),
            };
            SetPhysicalOnlyIdentity(implementation, source, "indexer-implementation");
            var call = new BirCallStatic {
                Target = BirStaticTarget.Kotlin(source.DeclarationId.Value, owner: new TypeNode.Fqn(owner)),
                Method = source.Name, Ret = source.Ret,
                Sig = source.Params.Value.Select(p => p.Type.Value).ToArray(),
                Args = implementation.Params.Value.Select(p => (IBirExpression)new BirLocal { Binding = p.Binding }).ToArray(),
            };
            if (parameters.Length != 0)
                call.TypeArgs = Enumerable.Range(0, parameters.Length).Select(i => (TypeNode)new TypeNode.Tv("method", i)).ToArray();
            implementation.Body = accessor.Role == "get"
                ? new IBirStatement[] { new BirReturn { Value = call } }
                : new IBirStatement[] { new BirExpressionStatement { Expr = call }, new BirReturn() };
            implementations.Add(implementation);

            var signature = new BirFunctionDeclaration {
                Name = name, Vis = "public", Static = false, SpecialName = true, Virtual = false, Override = false,
                PropertyName = "Item", PropertyAccessor = accessor.Role, PropertyAssociation = key, _physicalDeclarationSignature = true,
                Params = implementation.Params.Value.Skip(1).Select(p => new BirParameter { Name = p.Name, Type = InGroup(p.Type.Value) }).ToArray(),
                Ret = InGroup(result), Body = ThrowStubBody(refs), BodyTerminates = true,
                Attrs = new[] { marker.Apply(markerName) },
            };
            SetPhysicalOnlyIdentity(signature, source, "indexer-signature");
            signatures.Add(signature);
        }
        var property = new BirPropertyDeclaration {
            Name = "Item", Type = InGroup(first.Value), PropertyAssociation = key,
            KotlinAccessors = members.Select(a => a.Role).ToArray(), Attrs = new[] { marker.Apply(markerName) },
        };
        PublishExtensionGroup(first.File, container, "<G>$" + key, markerName, InGroup(first.Receiver), parameters,
            implementations, signatures, [property], defaultMember: "Item");

        static TypeNode InGroup(TypeNode type) => TypedExecutableFrames.RewriteType(type, tv =>
            tv.Scope == "method" ? tv with { Scope = "type" } : null);
    }
}
