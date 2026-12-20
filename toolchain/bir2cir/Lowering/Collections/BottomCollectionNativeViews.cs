using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Bottom-element read-only Kotlin declarations have one source identity, not
// one CLR instantiation for every possible consumer. These physical adapters
// expose a requested native face without copying or replacing that source.
static partial class BottomCollectionNativeViews
{
    const string Namespace = "DotKt.Runtime.CompilerServices.";
    internal const string Runtime = Namespace + "CollectionNativeViews";
    internal const string Capability = Namespace + "KotlinCollectionNativeView";
    internal const string BottomCollection = Namespace + "KotlinBottomCollectionClassifier";
    internal const string BottomList = Namespace + "KotlinBottomListClassifier";
    internal const string OutputName = "zzz-dotkt-collection-native-views.cir.json";
    const string CollectionView = Namespace + "BottomCollectionNativeView";
    const string ListView = Namespace + "BottomListNativeView";
    const string EnumeratorView = Namespace + "BottomCollectionEnumerator";
    const string CollectionStorage = Namespace + "BottomNullableCollectionNativeView";
    const string ListStorage = Namespace + "BottomNullableListNativeView";
    const string Collection = "System.Collections.Generic.IReadOnlyCollection`1";
    const string List = "System.Collections.Generic.IReadOnlyList`1";
    const string Enumerable = "System.Collections.Generic.IEnumerable`1";
    const string Enumerator = "System.Collections.Generic.IEnumerator`1";
    const string RawEnumerable = "System.Collections.IEnumerable";
    const string RawEnumerator = "System.Collections.IEnumerator";
    static readonly HashSet<string> Defined = [Runtime, Capability, CollectionView, ListView, EnumeratorView, CollectionStorage, ListStorage];
    static readonly TypeNode Obj = new TypeNode.Fqn("System.Object");
    static readonly TypeNode Void = new TypeNode.Fqn("System.Void");
    static readonly TypeNode Int = new TypeNode.Fqn("System.Int32");
    static readonly TypeNode Bool = new TypeNode.Fqn("System.Boolean");
    static TypeNode.Fqn Face(string name, TypeNode element = null) => new(name, element == null ? null : [element]);
    static CirLocal Read(string name) => new() { Name = name };
    static CirCast Cast(TypeNode type, ICirExpression value) => new() { Type = type, E = value };
    static CirReturn Return(ICirExpression value) => new() { Value = OptionalField<ICirExpression>.Of(value) };
    static CirIf When(ICirExpression condition, params ICirStatement[] statements) => new() {
        Branches = [new CirConditionalBranch { Cond = OptionalField<ICirExpression>.Of(condition), Body = statements }],
    };
    static CirParameter Parameter(string name, TypeNode type) => new() { Name = name, Type = type };

    static string ExportId(string role) => DeclarationIdentityBinding.PhysicalOnlyId(Runtime, "view-operation:" + role);

    static bool IsRuntimeExport(MemberRefNode reference) =>
        DotKt.Toolchain.ManagedReferenceCatalog.PhysicalAssemblyName(reference.Assembly) == "DotKt.Stdlib"
        && reference.DeclaringType is TypeNode.Fqn { Name: Runtime, Args: null };

    static bool TryTarget(ReferenceMetadataIndex refs, TypeNode target, out string helper, out TypeNode element)
    {
        while (target is TypeNode.Nullable or TypeNode.Oblivious)
            target = target is TypeNode.Nullable n ? n.Of : ((TypeNode.Oblivious)target).Of;
        helper = null; element = null;
        if (target is not TypeNode.Fqn { Args.Length: 1 } face) return false;
        helper = face.Name switch {
            List or "System.Collections.Generic.IReadOnlyList" => "AsList",
            Collection or "System.Collections.Generic.IReadOnlyCollection" => "AsCollection",
            Enumerable or "System.Collections.Generic.IEnumerable" => "AsEnumerable",
            _ => null,
        };
        if (helper == null) return false;
        // The spelling only identifies a possible adapter. A local or external
        // namesake cannot consume its result, even with identical arguments.
        var name = face.Name.Contains('`') ? face.Name : face.Name + "`1";
        if (refs.CoreType(name) is not { } core || refs.DefinitionOf(face) != core)
            return false;
        element = face.Args[0];
        return true;
    }

    // During the runtime twin build these definitions belong to this output,
    // even though selection used their reference-twin declarations. State that
    // ownership upstream; an external MemberRef cannot name this assembly.
    internal static void BindOwnedCalls(BirFileDeclaration root, IReadOnlyDictionary<MemberRefNode, int> referenceLinks)
    {
        void Walk(BirGraphSlot slot)
        {
            var node = slot.Value;
            if (node == null || node is IBirExecutablePayload) return;
            node.VisitChildSlots(Walk);
            var reference = node switch {
                BirCallStatic call => call.MemberRef.OrDefault(),
                BirNativeStatic call => call.MemberRef.OrDefault(),
                BirGenericStatic call => call.MemberRef.OrDefault(),
                _ => null,
            };
            if (reference == null) return;
            var selected = TypedCirProjection.ProjectMemberReference(reference);
            if (!IsRuntimeExport(selected)) return;
            if (!referenceLinks.TryGetValue(selected, out var methodSlot))
                throw new InvalidOperationException($"bir2cir: native collection view '{selected.Describe()}' has no paired local MethodDef");
            var owner = Face(Runtime);
            if (node is BirCallStatic local)
            {
                local.Target = BirStaticTarget.Lowered(owner);
                local.LocalMethodDefinitionSlot = methodSlot;
                return;
            }
            var (args, typeArgs, result) = node switch {
                BirNativeStatic call => (call.Args, call.TypeArgs, call.Ret),
                BirGenericStatic call => (call.Args, call.TypeArgs, call.Ret),
                _ => throw new InvalidOperationException("Unaccounted native-view call"),
            };
            slot.Replace(new BirCallStatic {
                Target = BirStaticTarget.Lowered(owner),
                Method = selected.Name, Args = args, TypeArgs = typeArgs,
                LocalMethodDefinitionSlot = methodSlot,
                Ret = result, Sig = reference.ParameterTypes, CalleeParams = reference.ParameterTypes,
                CalleeRet = reference.ReturnType });
        }
        root.VisitChildSlots(Walk);
    }

    internal sealed record Definitions(CirFileDeclaration File, IReadOnlyDictionary<MemberRefNode, int> ReferenceLinks, int NextMethodSlot);

    // First binding of a generated platform operation. Select on the
    // stated TypeDef with its constructed physical signature, then use
    // that same MethodDef for the call or MethodImpl.
    static MemberRefNode Bind(ReferenceMetadataIndex refs, TypeNode.Fqn owner, string method, TypeNode result, TypeNode[] parameters)
    {
        var definition = refs.DefinitionOf(owner);
        TypeNode Key(TypeNode type) => ClrMemberResolution.SelectedPhysicalSlotKey(type, refs, linkedDefinition: true);
        TypeNode Applied(TypeNode type) => Key(owner.Args == null ? type : SupertypeGraph.SubstOwnerTvs(type, owner.Args));
        return definition.GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.DeclaredOnly)
            .Where(m => m.Name == method && !m.IsGenericMethod && m.GetParameters().Length == parameters.Length)
            .Select(m => ClrMemberResolution.MemberRefOf(null, refs, m, "method", definition, owner.Args) with { DeclaringType = owner })
            .Single(m => Applied(m.ReturnType) == Key(result)
                && m.ParameterTypes.Select(Applied).SequenceEqual(parameters.Select(Key)));
    }

    internal static Definitions SynthDefsFile(ReferenceMetadataIndex refs, bool release, bool publishMetadata, int firstMethodSlot, Func<int> allocateFieldSlot)
    {
        var nextMethodSlot = firstMethodSlot;
        var sourceView = new CirMethod { Name = "get_Source", Static = false, Override = false, Virtual = true, Abstract = true,
            Vis = "public", Ret = Obj, Params = [], LocalMethodDefinitionSlot = nextMethodSlot++ };
        var links = new Dictionary<MemberRefNode, int>();
        var tv = new TypeNode.Tv("type", 0);
        // These declarations are physical CIR: a framework face carries its platform assembly here, and the runtime
        // declarations this file defines stay local. A compiler runtime classifier it only tests is local while the
        // stdlib's own source compiles, and otherwise names the compile stdlib's declaration.
        TypeNode.Fqn Face(string name, TypeNode element = null) =>
            name.StartsWith("System.", StringComparison.Ordinal) ? refs.PlatformTypeNode(name, element == null ? null : [element])
            : !Defined.Contains(name) && !refs.IsLocalEmittedTypeName(name)
                && refs.VocabularyDefinition(name, element == null ? 0 : 1) is { } definition
                ? refs.ScopedTypeNode(definition, element == null ? null : [element])
            : BottomCollectionNativeViews.Face(name, element);
        CirNativeInstance Call(TypeNode.Fqn owner, string method, TypeNode result, ICirExpression receiver,
            params (TypeNode Type, ICirExpression Value)[] args) => new() {
            Type = owner, Method = method, Ret = result, Recv = receiver, Args = args.Select(a => a.Value).ToArray(), Dispatch = "callvirt",
            MemberRef = Bind(refs, owner, method, result, args.Select(a => a.Type).ToArray()),
        };
        CirCallInstance SourceCall(ICirExpression value) => new() {
            OwnerType = Face(Capability), Method = sourceView.Name, Recv = Cast(Face(Capability), value),
            Args = [], Sig = Array.Empty<TypeNode>(), Ret = Obj, Virtual = true, LocalMethodDefinitionSlot = sourceView.LocalMethodDefinitionSlot,
        };
        CirMethod Method(string name, TypeNode result, CirParameter[] parameters, ICirStatement[] body,
            TypeNode.Fqn slot = null, string slotName = null)
        {
            var target = slot == null || slot.Name == Capability ? null : Bind(refs, slot, slotName ?? name, result, parameters.Select(p => p.Type).ToArray());
            return new() {
                Name = name, Static = slot == null, Override = false, Virtual = slot != null,
                Vis = "public", Generated = true, ClrFinal = slot != null, Ret = result, Params = parameters, Body = body,
                ClrInterfaceImpls = slot == null ? default(OptionalField<CirMethodImpl[]>) : new[] { new CirMethodImpl {
                    Owner = target == null ? slot : slot with { Assembly = target.Assembly }, Member = slotName ?? name, Arity = 0,
                    Params = parameters.Select(p => p.Type).ToArray(), Ret = result,
                    MemberRef = target == null ? default(OptionalField<MemberRefNode>) : target,
                    LocalMethodDefinitionSlot = target == null ? sourceView.LocalMethodDefinitionSlot : default,
                } },
            };
        }
        var baseCtor = ClrMemberResolution.ParameterlessBaseCtorRef(null, refs, "System.Object");
        CirField Storage(TypeNode type) => new() { Name = "source", Type = type, Vis = "private", ReadOnly = true,
            LocalFieldDefinitionSlot = allocateFieldSlot() };
        CirTypeDeclaration Carrier(string name, CirField field, TypeNode[] interfaces, CirMethod[] methods) => new() {
            Name = name, Kind = CirTypeKind.Class, Vis = "public", Generated = true, Final = true,
            Base = Obj, TypeParams = new[] { new CirTypeParameter { Name = "T" } }, Interfaces = interfaces,
            Fields = new[] { field },
            Ctors = new[] { new CirConstructor { Vis = "public", Params = [Parameter("source", field.Type)], BaseArgs = Array.Empty<ICirExpression>(), BaseCtorRef = baseCtor,
                Body = [new CirFieldStore { OwnerType = Face(name, tv), Name = field.Name, LocalFieldDefinitionSlot = field.LocalFieldDefinitionSlot,
                    Recv = new CirThis(), Value = Read("source") }] } },
            Methods = methods,
        };
        CirFieldRead Field(string owner, CirField field) => new() {
            OwnerType = Face(owner, tv), Name = field.Name, LocalFieldDefinitionSlot = field.LocalFieldDefinitionSlot, Recv = new CirThis(),
        };
        var types = new List<CirTypeDeclaration>();
        types.Add(new CirTypeDeclaration { Name = Capability, Kind = CirTypeKind.Interface, Vis = "public", Abstract = true, Generated = true,
            Methods = new[] { sourceView },
            Fields = Array.Empty<CirField>(), Ctors = Array.Empty<CirConstructor>(), Interfaces = Array.Empty<TypeNode>() });

        foreach (var list in new[] { false, true })
        {
            var owner = list ? ListView : CollectionView;
            var viewField = Storage(Obj);
            ICirExpression Source() => Field(owner, viewField);
            CirNew IteratorView() => new() {
                Type = Face(EnumeratorView, tv), Args = [Call(Face(Enumerable, Obj), "GetEnumerator", Face(Enumerator, Obj),
                    Cast(Face(Enumerable, Obj), Source()))],
                ArgTypes = new TypeNode[] { Face(Enumerator, Obj) }, LocalCtorIndex = 0,
            };
            var methods = new List<CirMethod> {
                Method("get_Source", Obj, [], [Return(Source())], Face(Capability)),
                Method("get_Count", Int, [], [Return(Call(Face(Collection, Obj), "get_Count", Int,
                    Cast(Face(Collection, Obj), Source())))], Face(Collection, tv)),
                Method("GetEnumerator", Face(Enumerator, tv), [], [Return(IteratorView())], Face(Enumerable, tv)),
                Method("rawEnumerator", Face(RawEnumerator), [], [Return(IteratorView())], Face(RawEnumerable), "GetEnumerator"),
            };
            if (list) methods.Add(Method("get_Item", tv, [Parameter("index", Int)], [Return(Cast(tv,
                Call(Face(List, Obj), "get_Item", Obj, Cast(Face(List, Obj), Source()), (Int, Read("index")))))], Face(List, tv)));
            types.Add(Carrier(owner, viewField, [Face(Capability), Face(list ? List : Collection, tv), Face(Enumerable, tv), Face(RawEnumerable)], methods.ToArray()));

            // A nullable value is never object, so these two closed faces
            // cannot unify. One actual view can implement both, preserving its
            // identity in canonical Kotlin storage AND at the exact CLR edge.
            var storage = list ? ListStorage : CollectionStorage;
            var nullable = Face("System.Nullable`1", tv);
            var storageField = Storage(Obj);
            ICirExpression StoredSource() => Field(storage, storageField);
            CirNew NullableIterator() => new() { Type = Face(EnumeratorView, nullable),
                Args = [Call(Face(Enumerable, Obj), "GetEnumerator", Face(Enumerator, Obj), Cast(Face(Enumerable, Obj), StoredSource()))],
                ArgTypes = new TypeNode[] { Face(Enumerator, Obj) }, LocalCtorIndex = 0 };
            var storageMethods = new List<CirMethod> {
                Method("get_Source", Obj, [], [Return(StoredSource())], Face(Capability)),
                Method("get_Count", Int, [], [Return(Call(Face(Collection, Obj), "get_Count", Int,
                    Cast(Face(Collection, Obj), StoredSource())))], Face(Collection, Obj)),
                Method("nativeCount", Int, [], [Return(Call(Face(Collection, Obj), "get_Count", Int,
                    Cast(Face(Collection, Obj), StoredSource())))], Face(Collection, nullable), "get_Count"),
                Method("GetEnumerator", Face(Enumerator, Obj), [], [Return(Call(Face(Enumerable, Obj), "GetEnumerator", Face(Enumerator, Obj),
                    Cast(Face(Enumerable, Obj), StoredSource())))], Face(Enumerable, Obj)),
                Method("nativeEnumerator", Face(Enumerator, nullable), [], [Return(NullableIterator())], Face(Enumerable, nullable), "GetEnumerator"),
                Method("rawEnumerator", Face(RawEnumerator), [], [Return(Call(Face(RawEnumerable), "GetEnumerator", Face(RawEnumerator),
                    Cast(Face(RawEnumerable), StoredSource())))], Face(RawEnumerable), "GetEnumerator"),
            };
            if (list)
            {
                storageMethods.Add(Method("get_Item", Obj, [Parameter("index", Int)], [Return(Call(Face(List, Obj), "get_Item", Obj,
                    Cast(Face(List, Obj), StoredSource()), (Int, Read("index"))))], Face(List, Obj)));
                storageMethods.Add(Method("nativeItem", nullable, [Parameter("index", Int)], [Return(Cast(nullable, Call(Face(List, Obj), "get_Item", Obj,
                    Cast(Face(List, Obj), StoredSource()), (Int, Read("index")))))], Face(List, nullable), "get_Item"));
            }
            types.Add(Carrier(storage, storageField, [Face(Capability), Face(list ? List : Collection, Obj), Face(Enumerable, Obj),
                Face(list ? List : Collection, nullable), Face(Enumerable, nullable), Face(RawEnumerable)], storageMethods.ToArray()) with {
                TypeParams = new[] { new CirTypeParameter { Name = "T", SpecialConstraints = new[] { "struct", "new" },
                    Constraints = new TypeNode[] { Face("System.ValueType") } } },
            });
        }
        var iteratorField = Storage(Face(Enumerator, Obj));
        ICirExpression Iterator() => Field(EnumeratorView, iteratorField);
        var disposable = Face("System.IDisposable");
        types.Add(Carrier(EnumeratorView, iteratorField, [Face(Enumerator, tv), Face(RawEnumerator), disposable], [
            Method("get_Current", tv, [], [Return(Cast(tv, Call(Face(Enumerator, Obj), "get_Current", Obj, Iterator())))], Face(Enumerator, tv)),
            Method("rawCurrent", Obj, [], [Return(Call(Face(Enumerator, Obj), "get_Current", Obj, Iterator()))], Face(RawEnumerator), "get_Current"),
            Method("MoveNext", Bool, [], [Return(Call(Face(RawEnumerator), "MoveNext", Bool, Iterator()))], Face(RawEnumerator)),
            Method("Reset", Void, [], [new CirExpressionStatement { Expr = Call(Face(RawEnumerator), "Reset", Void, Iterator()) }], Face(RawEnumerator)),
            Method("Dispose", Void, [], [new CirExpressionStatement { Expr = Call(disposable, "Dispose", Void, Iterator()) }], disposable),
        ]));

        var recovery = PublishExport(Method("Source", Obj, [Parameter("value", Obj)], [
                When(new CirIsInstance { Type = Face(Capability), E = Read("value") }, Return(SourceCall(Read("value")))),
                Return(Read("value")),
            ]));
        CirCallStatic Recover(ICirExpression value) => new() {
            Owner = Face(Runtime), Method = recovery.Name, Ret = recovery.Ret, Sig = new[] { Obj }, Args = [value],
            LocalMethodDefinitionSlot = recovery.LocalMethodDefinitionSlot,
        };
        var exports = new List<CirMethod>();
        foreach (var (faceName, helper, marker, adapter) in new[] {
            (List, "AsList", BottomList, ListView), (Collection, "AsCollection", BottomCollection, CollectionView),
            (Enumerable, "AsEnumerable", BottomCollection, CollectionView),
        })
        {
            var mtv = new TypeNode.Tv("method", 0);
            var target = Face(faceName, mtv);
            foreach (var safe in new[] { false, true })
            {
                exports.Add(Method(safe ? "Try" + helper : helper, target, [Parameter("value", Obj)], [
                    // Preserve compatible native objects verbatim, including a view
                    // already transported through object or another native module.
                    When(new CirIsInstance { Type = target, E = Read("value") }, Return(Cast(target, Read("value")))),
                    new CirVariable { Name = "source", Type = Obj, Init = OptionalField<ICirExpression>.Of(Recover(Read("value"))) },
                    // A CLR marker inherited from a readonly base cannot revoke
                    // a derived declaration's actual mutable source contract.
                    When(new CirIsInstance { Type = Face(KotlinCollectionIdentitySynthesis.MutableIterableIdentity), E = Read("source") },
                        Return(safe ? new CirDefault { Type = target } : Cast(target, Read("value")))),
                    When(new CirIsInstance { Type = Face(marker), E = Read("source") }, Return(new CirNew {
                        Type = Face(adapter, mtv), Args = [Read("source")], ArgTypes = new[] { Obj }, LocalCtorIndex = 0,
                    })),
                    Return(safe ? new CirDefault { Type = target } : Cast(target, Read("value"))),
                ]) with { TypeParams = new[] { new CirTypeParameter { Name = "T" } } });
            }
            var sourceTarget = Face(faceName, Obj);
            var storageType = Face(faceName == List ? ListStorage : CollectionStorage, mtv);
            var nullableTarget = Face(faceName, Face("System.Nullable`1", mtv));
            foreach (var sourceSafe in new[] { false, true })
            exports.Add(Method((sourceSafe ? "TrySource" : "Source") + helper, sourceTarget, [Parameter("value", Obj)], [
                When(new CirIsInstance { Type = nullableTarget, E = Read("value") },
                    When(new CirIsInstance { Type = sourceTarget, E = Read("value") }, Return(Cast(sourceTarget, Read("value"))))),
                new CirVariable { Name = "source", Type = Obj, Init = Recover(Read("value")) },
                When(new CirIsInstance { Type = Face(KotlinCollectionIdentitySynthesis.MutableIterableIdentity), E = Read("source") },
                    Return(sourceSafe ? new CirIsInstanceReference { Type = sourceTarget, E = Read("value") } : Cast(sourceTarget, Read("value")))),
                When(new CirIsInstance { Type = Face(marker), E = Read("source") }, Return(new CirNew {
                    Type = storageType, Args = [Read("source")], ArgTypes = new TypeNode[] { Obj }, LocalCtorIndex = 0,
                })),
                // Preserve canonical Kotlin source casts and their identity.
                // This is not proof of an exact native face: a later actual
                // CLR export still goes through AsX<Nullable<T>> above.
                Return(sourceSafe ? new CirIsInstanceReference { Type = sourceTarget, E = Read("value") } : Cast(sourceTarget, Read("value"))),
            ]) with { TypeParams = new[] { new CirTypeParameter { Name = "T", SpecialConstraints = new[] { "struct", "new" },
                Constraints = new TypeNode[] { Face("System.ValueType") } } } });
        }
        CirMethod PublishExport(CirMethod method)
        {
            var slot = nextMethodSlot++;
            var id = ExportId(method.Name);
            // The metadata twin is built first and may have no paired input.
            // In the runtime build, a referenced use must find its exact twin
            // in this table; it cannot fall back to matching an export name.
            if (refs.SelectedStdlibPublishedMethod(Runtime, id) is { } referenced)
            {
                var reference = ClrMemberResolution.MemberRefOf(null, refs, referenced, "method", referenced.DeclaringType, null);
                if (!IsRuntimeExport(reference))
                    throw new InvalidOperationException($"bir2cir: collection-view identity '{id}' is not owned by the compiler stdlib");
                links.Add(reference, slot);
            }
            return method with { LocalMethodDefinitionSlot = slot, DefinitionKey = id,
                Attrs = publishMetadata ? new[] { RoundtripMetadata.PhysicalDeclarationIdentity(id, release) } : method.Attrs };
        }
        types.Add(new CirTypeDeclaration { Name = Runtime, Kind = CirTypeKind.Class, Vis = "public", Generated = true,
            Abstract = true, Final = true, Base = Obj, Interfaces = Array.Empty<TypeNode>(), Fields = Array.Empty<CirField>(),
            Ctors = Array.Empty<CirConstructor>(), Methods = exports.Select(PublishExport).Prepend(recovery).ToArray() });
        return new(new CirFileDeclaration { FileClass = "", Fields = [], Methods = [], Types = types.ToArray() },
            links, nextMethodSlot);
    }
}
