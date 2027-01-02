using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CompanionExtensionBinding
{
    // Kotlin declares two independent functions, not a property. Keep those
    // declarations in their facades. Only the C# view pairs compatible accessors.
    sealed record IndexerAccessor(BirFileDeclaration File, BirFunctionDeclaration Method, string Role,
        TypeNode Receiver, TypeNode[] Indexes, TypeNode Value, BirTypeParameter[] Parameters, TypeNode[] Forward);

    static void MaterializeExtensionIndexers(IReadOnlyList<BirFileDeclaration> roots,
        IReadOnlyDictionary<string, IBirTypeDeclaration> localTypes, ReferenceMetadataIndex refs,
        SourceDeclarationSignatures signatures, NullableWitnessDemand witnesses, ref ExtensionMarker marker)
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
            var id = method.DeclarationId.Value;
            // A C# property cannot supply Kotlin runtime type witnesses.
            if (witnesses.Indices(id).Length != 0 || !signatures.TryGetValue(id, out var signature)) continue;

            var parameters = method.TypeParams.OrEmpty();
            var frame = method.NullableRepresentationFrame.OrDefault();
            int Ordinary(int source) => frame?.SourcePosition(source) ?? source;
            // Don't publish a less constrained API after value-bound erasure.
            if (method.MethodTypeParameterBoundsPre.OrDefault() is { } bounds && bounds.Bounds.Any(pair =>
                !pair.Value.SequenceEqual(parameters[Ordinary(pair.Key)].Constraints.OrEmpty()))) continue;

            TypeNode Slot(TypeNode source, TypeNode physical)
            {
                if (!ExactConstruction(source)) return null;
                // Preserve the original binder even when the Kotlin scalar ABI
                // uses object. T? needs a reference proof to share T's CLR slot.
                if (source is TypeNode.Nullable { Of: TypeNode.Tv variable })
                {
                    var index = Ordinary(variable.I);
                    return parameters[index].Constraints.OrEmpty().OfType<TypeNode.Fqn>().Any(IsClass)
                        ? new TypeNode.Nullable(variable with { I = index }) : null;
                }
                return source is TypeNode.Tv tv ? tv with { I = Ordinary(tv.I) } : physical;
            }
            var slots = args.Select((p, index) => Slot(signature.Parameters[index], p.Type.Value)).ToArray();
            var result = setter ? slots[^1] : Slot(signature.Return, method.Ret.Value);
            if (result == null || slots.Contains(null)) continue;
            if (!BindReceiver(slots[0], parameters, frame, out var block, out var forward)) continue;
            TypeNode InBlock(TypeNode type) => TypedExecutableFrames.RewriteType(type, tv =>
                tv.Scope == "method" ? forward[tv.I] : null);
            accessors.Add(new(file, method, method.Name.Value, InBlock(slots[0]),
                slots[1..(setter ? ^1 : ^0)].Select(InBlock).ToArray(), InBlock(result), block, forward));
        }

        // The indexer is a CLR view. In particular, an ordinary function and
        // a reflective function can have exactly the same delegate slot.
        TypeNode View(TypeNode type) => FunctionValueRepresentation.RepresentType(type, refs.IsByRefLikeFqn);

        // The published slot key is also the grouping key: constraints and
        // scoped types must discriminate consistently at both steps.
        foreach (var group in accessors.GroupBy(a => (Namespace: NamespaceOf(a.File.FileClass.Value),
            Slot: PublishedCallableShape.ExtensionIndexerKey(View(a.Receiver), a.Indexes.Select(View).ToArray(), a.Parameters))))
        {
            var getters = group.Where(a => a.Role == "get").ToArray();
            var getter = UniquePreferred(getters);
            var setters = group.Where(a => a.Role == "set");
            if (getter != null)
            {
                // An incompatible or ambiguous setter must not hide a getter.
                var valueKey = PublishedCallableShape.SignatureTypeKey(getter.Value);
                setters = setters.Where(a => PublishedCallableShape.SignatureTypeKey(a.Value) == valueKey);
            }
            var setter = getter == null && getters.Length != 0 ? null : UniquePreferred(setters);
            marker ??= new ExtensionMarker(refs.RuntimeCapabilities.ExtensionMarkerConstructor());
            PublishIndexer(group.Key.Namespace, group.Key.Slot, group, getter, setter, signatures.Overloads, refs, marker);
        }

        bool IsClass(TypeNode.Fqn type) => type.DeclarationAssembly == null && localTypes.TryGetValue(type.Name, out var local)
            ? local.Kind.OrDefault() == "class" : refs.IsClassType(type);

        // A projected or variant slot may contain a different construction.
        // A concrete extension signature would narrow the Kotlin carrier.
        bool ExactConstruction(TypeNode type) => type switch {
            TypeNode.Star or TypeNode.Projection => false,
            TypeNode.Nullable n => ExactConstruction(n.Of),
            TypeNode.Oblivious o => ExactConstruction(o.Of),
            TypeNode.Array a => ExactConstruction(a.Elem),
            TypeNode.Fqn { Args.Length: > 0 } f => f.Args.All(ExactConstruction) &&
                !(f.DeclarationAssembly == null && localTypes.TryGetValue(f.Name, out var local)
                    ? local.TypeParams.OrEmpty().Any(p => p.Variance.OrDefault() is "in" or "out")
                    : AliasVarianceRepresentation.HasSourceVariance(f, refs)),
            _ => !FBoundStarProjectionErasure.ContainsExistentialProjection(type),
        };

        static string NamespaceOf(string owner) => owner[..(owner.LastIndexOf('.') + 1)];

        // A historical forwarder can fill a role but not displace an authored
        // accessor. Equal best candidates remain ambiguous.
        static IndexerAccessor UniquePreferred(IEnumerable<IndexerAccessor> candidates) =>
            candidates.GroupBy(a => a.Method.VersionOverload.HasValue).MinBy(rank => rank.Key)?.Take(2).ToArray()
                is [var only] ? only : null;
    }

    // Only receiver variables can bind the extension block. A storage
    // companion absent from a native receiver can use its exact CLR type;
    // never invent a type argument or discard a separate constraint.
    static bool BindReceiver(TypeNode receiver, BirTypeParameter[] parameters, NullableRepresentationFrame frame,
        out BirTypeParameter[] block, out TypeNode[] forward)
    {
        var used = new SortedSet<int>();
        TypedExecutableFrames.RewriteType(receiver, tv => {
            if (tv.Scope == "method") used.Add(tv.I);
            return null;
        });
        var arguments = new TypeNode[parameters.Length];
        forward = arguments;
        block = null;
        var index = 0;
        foreach (var slot in used) arguments[slot] = new TypeNode.Tv("method", index++);
        for (var i = 0; i < arguments.Length; i++)
        {
            if (arguments[i] != null) continue;
            if (frame?.PhysicalSlot(i) is not { Representation: NullableRepresentationFrame.Role.Storage } storage
                || parameters[i].Constraints.OrEmpty().Length != 0 || parameters[i].SpecialConstraints.OrEmpty().Length != 0
                || arguments[frame.SourcePosition(storage.SourceIndex)] is not { } ordinary) return false;
            arguments[i] = ordinary;
        }
        block = used.Select(i => {
            var row = (BirTypeParameter)parameters[i].DeepClone();
            row.RewriteTypeFieldsInPlace(type => TypedExecutableFrames.RewriteType(type, tv =>
                tv.Scope == "method" ? arguments[tv.I] : null));
            return row;
        }).ToArray();
        return true;
    }

    static void PublishIndexer(string ns, string key, IEnumerable<IndexerAccessor> candidates, IndexerAccessor getter,
        IndexerAccessor setter, PublishedCallableShapes shapes, ReferenceMetadataIndex refs, ExtensionMarker marker)
    {
        var first = getter ?? setter ?? candidates.First();
        var container = ns + "<>dotkt$Indexers$" + key;
        var markerName = "<M>$" + key;
        var implementations = new List<BirFunctionDeclaration>();
        var signatures = new List<BirFunctionDeclaration>();
        var parameters = PhysicalReceiverTypeParameters(first.Parameters);
        foreach (var parameter in parameters) parameter.RewriteTypeFieldsInPlace(InGroup);
        // A compiled C# access names the static implementation, not the
        // property. Publish each source slot independently of which accessor
        // a new C# caller selects through the current property.
        foreach (var accessor in candidates)
        {
            var source = accessor.Method;
            var owner = accessor.File.FileClass.Value;
            var name = accessor.Role + "_Item$" + shapes.Method(source).Suffix("extension-indexer", owner);
            TypeNode[] arguments = accessor.Role == "get" ? [accessor.Receiver, .. accessor.Indexes]
                : [accessor.Receiver, .. accessor.Indexes, accessor.Value];
            var result = accessor.Role == "get" ? accessor.Value : source.Ret.Value;
            var implementation = new BirFunctionDeclaration {
                Name = name, Vis = "public", Static = true, Generated = true, _physicalDeclarationSignature = true,
                Params = source.Params.Value.Select((p, i) => SurfaceParameter(p, arguments[i])).ToArray(),
                Ret = Physical(result), RetNullableFlags = Annotations(result),
                TypeParams = accessor.Parameters.Select(p => (BirTypeParameter)p.DeepClone()).ToArray(),
            };
            implementation.DeclarationSourceName = source.Name;
            SetPhysicalOnlyIdentity(implementation, source, "indexer-implementation");
            var call = new BirCallStatic {
                Target = BirStaticTarget.Kotlin(source.DeclarationId.Value, owner: new TypeNode.Fqn(owner)),
                Method = source.Name, Ret = source.Ret,
                Sig = source.Params.Value.Select(p => p.Type.Value).ToArray(),
                Args = implementation.Params.Value.Select(p => (IBirExpression)new BirLocal { Binding = p.Binding }).ToArray(),
            };
            if (accessor.Forward.Length != 0) call.TypeArgs = accessor.Forward;
            implementation.Body = accessor.Role == "get"
                ? new IBirStatement[] { new BirReturn { Value = call } }
                : new IBirStatement[] { new BirExpressionStatement { Expr = call }, new BirReturn() };
            implementations.Add(implementation);

            if (accessor != getter && accessor != setter) continue;
            var signature = new BirFunctionDeclaration {
                Name = name, Vis = "public", Static = false, SpecialName = true, Virtual = false, Override = false,
                PropertyName = "Item", PropertyAccessor = accessor.Role, PropertyAssociation = key, _physicalDeclarationSignature = true,
                Params = source.Params.Value.Skip(1).Select((p, i) => SurfaceParameter(p, InGroup(arguments[i + 1]))).ToArray(),
                Ret = InGroup(Physical(result)), RetNullableFlags = Annotations(result),
                Body = ThrowStubBody(refs), BodyTerminates = true,
                Attrs = new[] { marker.Apply(markerName) },
            };
            signature.DeclarationSourceName = source.Name;
            SetPhysicalOnlyIdentity(signature, source, "indexer-signature");
            signatures.Add(signature);
        }
        var property = new BirPropertyDeclaration {
            Name = "Item", Type = InGroup(Physical(first.Value)), NullableFlags = Annotations(first.Value), PropertyAssociation = key,
            KotlinAccessors = signatures.Select(m => m.PropertyAccessor.Value).ToArray(), Attrs = new[] { marker.Apply(markerName) },
        };
        PublishExtensionGroup(first.File, container, "<G>$" + key, markerName, InGroup(Physical(first.Receiver)), parameters,
            implementations, signatures, signatures.Count == 0 ? [] : [property], refs,
            defaultMember: signatures.Count == 0 ? null : "Item");

        // A reference-bound T? is a CLR variable with a nullable annotation,
        // not the erased object slot used for Kotlin's unconstrained T?.
        static TypeNode Physical(TypeNode type) => type is TypeNode.Nullable { Of: TypeNode.Tv tv } ? tv : type;
        static OptionalField<int[]> Annotations(TypeNode type) => type is TypeNode.Nullable { Of: TypeNode.Tv }
            ? OptionalField<int[]>.Of([2]) : default;

        static BirParameter SurfaceParameter(BirParameter parameter, TypeNode type)
        {
            var result = new BirParameter { Name = parameter.Name, Type = Physical(type), NullableFlags = Annotations(type) };
            if (parameter.Mods.OrDefault()?.Vararg.OrDefault() == true) result.Mods = new BirModifiers { Vararg = true };
            if (parameter.Default.OrDefault() is BirConstant constant) result.Default = (BirConstant)constant.DeepClone();
            return result;
        }

        static TypeNode InGroup(TypeNode type) => TypedExecutableFrames.RewriteType(type, tv =>
            tv.Scope == "method" ? tv with { Scope = "type" } : null);
    }
}
