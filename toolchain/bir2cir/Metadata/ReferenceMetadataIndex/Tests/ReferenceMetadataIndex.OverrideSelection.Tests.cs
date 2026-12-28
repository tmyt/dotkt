using System;
using System.Collections.Generic;
using System.Reflection;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class ReferenceMetadataIndex
{
    internal static (ReferenceMetadataIndex Index, TypeNode.Fqn Alias, BirInheritedOverrideTarget[] Lineage) InheritedAliasSelectionFixture()
    {
        var list = typeof(IList<>);
        var core = list.Assembly;
        var index = Build([core.Location, System.Reflection.Assembly.Load("System.Runtime").Location]);
        var scope = core.GetName().Name;
        var metadata = index._snapshot.AssembliesByName[scope].DotKt;
        const string aliasName = "Probe.AliasedFace";
        var integer = new TypeNode.Fqn("System.Int32");
        metadata.KotlinAbiTypeDefs.Add(list.FullName);
        metadata.AddTypeSpelling(aliasName, list.FullName, semantic: true);
        metadata.PhysicalTypeKinds[list.FullName] = "interface";
        metadata.AliasesByTypeDef[list.FullName] = new(list.FullName);
        index.ReindexFixtureReference(scope);
        // A name-only requery would reach a different CLR interface. The local source owns "Contains"; a name-only
        // query against this reference view would use the equally-shaped "Remove" instead.
        index.WithFixtureReference("name-only-alias", new ReferenceDotKtMetadata()
            .Declare(aliasName, kind: "interface", kotlin: true, alias: typeof(ICollection<>).FullName)
            .Member(aliasName, new MemberBinding(aliasName, "testItem", 1, "Remove", true,
                false, ParamTypeNodes: [integer], DeclarationId: "ReferencedTestItem")));
        BirInheritedOverrideTarget Target(string id, string member)
        {
            var owner = new TypeNode.Fqn("Probe." + id);
            index._snapshot.DeclarationById[id] = new MemberBinding(owner.Name, "pick", 1, member, true, false,
                ParamTypeNodes: [integer], ReturnTypeNode: integer, IsVirtual: true, IsPublic: true, DeclarationId: id);
            return new BirInheritedOverrideTarget { Owner = owner, DeclarationId = id };
        }
        return (index, new TypeNode.Fqn(aliasName, [integer]) { KotlinAssembly = scope },
            [Target("ReadSource", "get_Item"), Target("SearchSource", "IndexOf"), Target("OtherReadSource", "get_Item")]);
    }

    static void SelectedReflectedDeclaringOwnerSelfTest()
    {
        var core = typeof(object).Assembly;
        var collection = typeof(System.Collections.ObjectModel.Collection<>);
        var keyed = typeof(System.Collections.ObjectModel.KeyedCollection<,>);
        var facade = System.Reflection.Assembly.Load("System.Runtime");
        using var index = Build([core.Location, collection.Assembly.Location, keyed.Assembly.Location, facade.Location]);
        var methodOwner = index.ResolveRefTypeIn(collection.FullName, collection.Assembly.GetName().Name);
        var receiver = index.ResolveRefTypeIn(keyed.FullName, keyed.Assembly.GetName().Name);
        var fieldOwner = index.ResolveRefTypeIn("System.DateTime", core.GetName().Name);
        // The source alias table may contain a spelling also present in a
        // foreign TypeDef. It must not affect already selected metadata rows.
        index.WithFixtureReference("source-aliases", new ReferenceDotKtMetadata()
            .Declare("System.Collections.ObjectModel.Collection", alias: "System.Collections.Generic.List")
            .Declare(fieldOwner.FullName, kind: "struct", alias: "System.Object"));
        // KeyedCollection<TKey,TItem> uses its second slot for Collection<TItem>.
        var method = ClrMemberReferences.MemberRefOf(index, null, methodOwner.GetMethod("get_Item"),
            MemberRefNode.Kinds.Method, receiver, [new TypeNode.Fqn("System.String"), new TypeNode.Fqn("System.Int32")]);
        var field = ClrMemberReferences.FieldRefOf(index, null, fieldOwner.GetField("MinValue"), fieldOwner, null);
        if (method.Assembly != collection.Assembly.GetName().Name || method.DeclaringType is not TypeNode.Fqn {
                Name: "System.Collections.ObjectModel.Collection`1", Args: [TypeNode.Fqn { Name: "System.Int32" }] }
            || field.Assembly != core.GetName().Name || field.DeclaringType is not TypeNode.Fqn { Name: "System.DateTime" })
            throw new InvalidOperationException("Selected reflected members lost their declaring TypeDefs to a source alias");
        var receiverArgs = new TypeNode[] { new TypeNode.Fqn("System.String"), new TypeNode.Fqn("System.Int32") };
        var receiverType = new TypeNode.Fqn(receiver.FullName, receiverArgs) { Assembly = keyed.Assembly.GetName().Name };
        var selectedCount = index.ResolveRefTypeIn(collection.FullName, collection.Assembly.GetName().Name)
            .GetProperty("Count")!.GetGetMethod()!;
        index._snapshot.DeclarationById["collection-count"] = index.BindingOfMethodDef(selectedCount) with { AssociatedPropertyName = "Count", AccessorKind = "get" };
        var found = index.TryDeclaredPropertyAccessor(receiverType, receiverArgs, ["collection-count"], "get",
            out var owner, out _, out var accessor);
        if (!found || owner.Assembly != collection.Assembly.GetName().Name
            || owner.Name != collection.FullName || accessor != selectedCount || !owner.Args.SequenceEqual([receiverArgs[1]]))
            throw new InvalidOperationException($"Selected inherited CLR property lost its declaring TypeDef: found={found}, "
                + $"selected=[{owner?.Assembly}]{owner?.Name}.{accessor}, expected=[{collection.Assembly.GetName().Name}]{collection.FullName}.get_Count");
    }

    // Real TypeDefs give the scoped CLR owners below a definition; their property associations are catalog rows.
    internal interface NativePropertyInterface { int P { get; } }
    internal class NativePropertyClass : NativePropertyInterface { public int P => 1; }
    internal class NativePropertyMiddle : NativePropertyClass { public new int P => 2; }
    internal class NativePropertyMiddle<T> { }
    internal interface AliasCollectionProbe<T> { }
    internal class AliasNativeBaseProbe { }
    internal class AliasNativeMiddleProbe : AliasNativeBaseProbe { }

    static void NativePropertyAssociationSelfTest()
    {
        const string scope = "bir2cir";
        using var index = Build([typeof(object).Assembly.Location, typeof(IReadOnlyCollection<>).Assembly.Location,
            Assembly.Load("System.Runtime").Location, typeof(ReferenceMetadataIndex).Assembly.Location]);
        var empty = Array.Empty<TypeNode>();
        string NativeClass = typeof(NativePropertyClass).FullName, NativeInterface = typeof(NativePropertyInterface).FullName,
            Middle = typeof(NativePropertyMiddle).FullName, GenericMiddle = typeof(NativePropertyMiddle<>).FullName;
        TypeNode.Fqn Scoped(string name) => new(name) { Assembly = scope };
        var native = index._snapshot.AssembliesByName[scope].DotKt
            .Declare(NativeClass, shape: new(0, "class", null, new[] { Scoped(NativeInterface) }))
            .Declare(NativeInterface, kind: "interface")
            .Declare(GenericMiddle, arity: 1)
            .Declare(Middle, shape: new(0, "class", Scoped(NativeClass), new[] { Scoped(NativeInterface) }));
        index.ReindexFixtureReference(scope);
        MethodInfo Getter(string owner, string id)
        {
            var definition = index.ResolveRefTypeIn(owner, scope);
            var method = definition.GetProperty("P", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)!.GetGetMethod()!;
            index._snapshot.DeclarationById[id] = new MemberBinding(owner, method.Name, 0, null, method.IsAbstract,
                false, ParamTypeNodes: [], MetadataToken: method.MetadataToken, DeclarationId: id,
                AccessorKind: "get", AssociatedPropertyName: "P") { DeclaringReference = DeclaringReference.Of(definition) };
            return method;
        }
        var classGetter = Getter(NativeClass, "class-p");
        var interfaceGetter = Getter(NativeInterface, "interface-p");
        var hiddenGetter = Getter(Middle, "hidden-p");
        foreach (var (receiver, id, owner, method) in new[] { (NativeClass, "class-p", NativeClass, classGetter),
                     (Middle, "class-p", NativeClass, classGetter), (NativeInterface, "interface-p", NativeInterface, interfaceGetter),
                     (Middle, "hidden-p", Middle, hiddenGetter) })
            if (!index.TryDeclaredPropertyAccessor(Scoped(receiver), null, [id], "get",
                    out var declaring, out _, out var getter) || declaring.Name != owner || getter != method)
                throw new InvalidOperationException($"Expected {receiver}.P to retain {owner}'s selected MethodDef");
        foreach (var chain in new[] { Array.Empty<string>(), new[] { "unknown-p" }, null })
            if (index.TryDeclaredPropertyAccessor(Scoped(NativeClass), null, chain, "get", out _, out _, out _))
                throw new InvalidOperationException("A property occurrence without a selected declaration was bound");
        if (index.TryDeclaredPropertyAccessor(Scoped(NativeClass), null, ["class-p"], "set", out _, out _, out _))
            throw new InvalidOperationException("A getter declaration bound a setter occurrence");

        var aliased = new TypeNode.Fqn("AliasCollection", [new TypeNode.Fqn("kotlin.String")]) { KotlinAssembly = scope };
        var aliasTypeDef = typeof(AliasCollectionProbe<>).FullName;
        var target = typeof(IReadOnlyCollection<>);
        var binding = new MemberBinding(aliased.Name, "get_size", 0, "Count", true, false,
            ParamTypeNodes: [], SourcePropertyName: "size", AccessorKind: "get");
        // A namesake with a different binding does not participate after selection.
        var aliasCatalog = native.Declare(aliasTypeDef, kind: "interface", arity: 1,
                kotlin: true, sourceName: aliased.Name, alias: ReferenceMetadataReader.StripGenericArity(target.FullName))
            .Member(aliasTypeDef, binding with { Intrinsic = "NotCount" })
            .Member(aliasTypeDef, binding);
        binding = aliasCatalog.MemberBindings[^1];
        index.ReindexFixtureReference(scope);
        if (index.SelectAliasedPropertyOverride(aliased, aliased, binding, out var declaration, out var property)
                is not { Name: "get_Count" } accessor
            || declaration.Name != target.FullName || declaration.DeclarationAssembly != target.Assembly.GetName().Name
            || property.GetMethod != accessor
            || index.SelectAliasedPropertyOverride(aliased, aliased, binding with { Intrinsic = null }, out _, out _) != null)
            throw new InvalidOperationException("Selected alias accessor did not use its explicit native property binding");

        // A Kotlin alias's own MethodSemantics row is its reference TypeDef's, not a CLR Property: only a stated
        // @ClrIntrinsic/@ClrProperty binds, and the nearest statement in the override closure wins.
        index._snapshot.DeclarationById["alias-size"] = binding with { DeclarationId = "alias-size" };
        index._snapshot.DeclarationById["alias-row"] = binding with { Intrinsic = null, AssociatedPropertyName = "size",
            DeclarationId = "alias-row" };
        index._snapshot.DeclarationById["alias-other"] = binding with { Intrinsic = "NotCount", DeclarationId = "alias-other" };
        if (!index.TryDeclaredPropertyAccessor(aliased, aliased.Args, ["alias-row", "alias-size", "alias-other"], "get",
                out var aliasOwner, out var aliasProperty, out var aliasAccessor)
            || aliasProperty != "Count" || aliasAccessor != null || aliasOwner.Name != target.FullName)
            throw new InvalidOperationException("A declared alias property did not bind its nearest stated CLR property");
        if (index.TryDeclaredPropertyAccessor(aliased, aliased.Args, ["alias-row"], "get", out _, out _, out _))
            throw new InvalidOperationException("A Kotlin alias's reference Property row was bound as a CLR property");
        var aliasBaseDef = typeof(AliasNativeBaseProbe);
        var aliasMiddleDef = typeof(AliasNativeMiddleProbe);
        var baseAlias = new TypeNode.Fqn(aliasBaseDef.FullName) { KotlinAssembly = scope };
        var middleAlias = new TypeNode.Fqn(aliasMiddleDef.FullName) { KotlinAssembly = scope };
        native.Declare(baseAlias.Name, kotlin: true)
            .Declare(middleAlias.Name, kotlin: true, shape: new(0, "class", baseAlias, []));
        native.AliasesByTypeDef[baseAlias.Name] = new(NativeClass, scope);
        native.AliasesByTypeDef[middleAlias.Name] = new(Middle, scope);
        const string baseMapping = "mapped-base-p";
        index._snapshot.DeclarationById[baseMapping] = new MemberBinding(baseAlias.Name, "get_size", 0, "P", true, false,
            ParamTypeNodes: [], SourcePropertyName: "size", AccessorKind: "get", DeclarationId: baseMapping,
            DeclarationPhysicalOwner: baseAlias.Name) { DeclaringReference = DeclaringReference.Of(aliasBaseDef) };
        index.ReindexFixtureReference(scope);
        if (!index.TryDeclaredPropertyAccessor(middleAlias, null, [baseMapping], "get",
                out var mappedOwner, out var mappedProperty, out _) || mappedOwner.Name != NativeClass || mappedProperty != "P")
            throw new InvalidOperationException("An inherited CLR property mapping was rebound on the alias hiding the selected owner's property");
    }

    static void SelectedSourceConstraintShapeSelfTest()
    {
        var nested = typeof(List<>).GetNestedType("Enumerator");
        using var index = Build([nested.Assembly.Location]);
        var definition = index.ResolveRefTypeIn(nested.FullName, nested.Assembly.GetName().Name);
        var shapeScope = nested.Assembly.GetName().Name;
        index._snapshot.AssembliesByName[shapeScope].DotKt.AddTypeSpelling("ShapeOwner", nested.FullName, semantic: false);
        index.ReindexFixtureReference(shapeScope);
        var shapeKey = index.TypeKeyOf(definition).Value;
        var bound = new TypeNode.Fqn("Bound");
        var ownerVariable = new TypeNode.Tv("type", 0);
        var result = new TypeNode.Fqn("object");
        var metadataParameters = new[] { new BirTypeParameter {
            Name = "T", Constraints = new TypeNode[] { ownerVariable },
        } };
        index.SetFixtureSemanticMembers(shapeKey, new List<MemberBinding> {
            new(nested.FullName, "get_physical", 0, null, false, false, MethodArity: 1,
                ParamTypeNodes: Array.Empty<TypeNode>(), ReturnTypeNode: result,
                KotlinReturnType: new TypeNode.Tv("method", 0),
                SourcePropertyName: "value", AccessorKind: "get", DeclarationId: "shape-selected",
                // A selected declaration always names a MethodDef of its declaring type.
                MetadataToken: definition.GetProperty("Current")!.GetGetMethod()!.MetadataToken,
                MethodTypeParams: metadataParameters, SemanticMethodTypeParams: metadataParameters) {
                DeclaringReference = DeclaringReference.Of(definition),
            },
        });
        var binding = index.SemanticMembersOf(shapeKey).Single();
        index._snapshot.DeclarationById.Add(binding.DeclarationId, binding);
        index.SemanticMembersOf(shapeKey).Add(binding with {
            Name = "get_namesake", DeclarationId = "shape-namesake",
        });
        var selected = new[] { new BirTypeParameter {
            Name = "T", Constraints = new TypeNode[] { new TypeNode.Tv("type", 1) },
        } };
        var declaringArgs = new TypeNode[] { bound };
        var implementationArgs = new TypeNode[] { new TypeNode.Fqn("Other"), bound };
        var selectedOwner = new TypeNode.Fqn(definition.FullName) { Assembly = definition.Assembly.GetName().Name };
        if (!index.TrySelectedSourceOverrideDeclaration(selectedOwner, "value", 1,
                declaringArgs, selected, implementationArgs, false, "shape-selected",
                out var declaration, accessorKind: "get")
            || declaration.PhysicalMember != "get_physical"
            || index.TrySelectedSourceOverrideDeclaration(selectedOwner, "value", 1,
                declaringArgs, selected, implementationArgs, false, "shape-selected",
                out _, accessorKind: "set")
            || index.TrySelectedSourceOverrideDeclaration(selectedOwner, "value", 1,
                declaringArgs, selected, implementationArgs, false, "not-selected",
                out _, accessorKind: "get")
            || !index.TrySelectedSourceOverrideDeclaration(new TypeNode.Fqn(ReferenceMetadataReader.DottedFqn(BareOwnerFqn(selectedOwner.Name))), "value", 1,
                declaringArgs, selected, implementationArgs, false, "shape-selected",
                out _, accessorKind: "get")
            || index.TrySelectedSourceOverrideDeclaration(new TypeNode.Fqn("Intermediate"), "value", 1,
                declaringArgs, selected, implementationArgs, false, "shape-selected",
                out _, accessorKind: "get"))
            throw new InvalidOperationException("Typed override selection lost accessor, exact identity, or separate owner constraint frames");

        var selectedShape = KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(selected, implementationArgs);
        if (!index.TrySelectedNullableGenericSlot(selectedOwner, false, 0, 1,
                declaringArgs, selectedShape,
                out var returned, out _, out _, out var physical, out var parameters, out _, out _, out _,
                semanticConstraints: true, selectedPhysicalMember: "get_physical", selectedDeclarationId: "shape-selected")
            || physical != "get_physical" || returned != result || parameters.Length != 1
            || parameters[0].Constraints.Value[0] != ownerVariable
            || !index.TrySelectedNullableGenericSlot(selectedOwner, false, 0, 1,
                declaringArgs, null,
                out _, out _, out _, out _, out _, out _, out _, out _, semanticConstraints: true,
                selectedPhysicalMember: "get_physical", selectedDeclarationId: "shape-selected")
            || index.TrySelectedNullableGenericSlot(selectedOwner, false, 0, 1,
                declaringArgs, "0",
                out _, out _, out _, out _, out _, out _, out _, out _, semanticConstraints: true,
                selectedPhysicalMember: "get_physical", selectedDeclarationId: "shape-selected"))
            throw new InvalidOperationException("Typed nullable slot selection bypassed selected constraints or changed the referenced declaration frame");
        var carrier = new TypeNode.Nullable(ownerVariable);
        index._snapshot.DeclarationById["shape-selected"] = binding with { NullableGenericRet = carrier, KotlinReturnType = carrier };
        var names = index.SemanticMembersOf(shapeKey);
        foreach (var candidates in new[] { names, names.AsEnumerable().Reverse().ToList(), new List<MemberBinding> { names[1] } })
        {
            index.SetFixtureSemanticMembers(shapeKey, candidates);
            if (!index.TryNullableSlotsOfSelectedDeclaration(selectedOwner, "shape-selected", "get", false, 0, 1,
                    out var nullableReturn, out _, out _) || nullableReturn != carrier)
                throw new InvalidOperationException($"Selected referenced getter returned '{nullableReturn}', expected '{carrier}'");
            if (index.TryNullableSlotsOfSelectedDeclaration(selectedOwner, "shape-selected", "set", false, 0, 1,
                    out _, out _, out _))
                throw new InvalidOperationException("A selected referenced getter supplied setter facts");
            if (index.TryNullableSlotsOfSelectedDeclaration(new TypeNode.Fqn("Other"), "shape-selected", "get", false, 0, 1,
                    out _, out _, out _))
                throw new InvalidOperationException("A selected referenced getter supplied facts in a different declaring frame");
        }
        index.SetFixtureSemanticMembers(shapeKey, names);
        var closedValue = new TypeNode.Fqn("kotlin.Int");
        var nullableValue = new TypeNode.Nullable(closedValue);
        var firstNullable = binding with {
            Name = "accept", DeclarationId = "shape-first", AccessorKind = null, ParamCount = 2,
            ParamTypeNodes = [closedValue, closedValue],
            KotlinParameterTypes = [nullableValue, closedValue],
        };
        index._snapshot.DeclarationById["shape-first"] = firstNullable;
        index._snapshot.DeclarationById["shape-second"] = firstNullable with {
            DeclarationId = "shape-second", KotlinParameterTypes = [closedValue, nullableValue],
        };
        if (!index.TryNullableSlotsOfSelectedDeclaration(selectedOwner, "shape-first", null, false, 2, 1,
                out _, out var firstSlots, out _) || firstSlots[0] != nullableValue || firstSlots[1] != closedValue
            || !index.TryNullableSlotsOfSelectedDeclaration(selectedOwner, "shape-second", null, false, 2, 1,
                out _, out var secondSlots, out _) || secondSlots[0] != closedValue || secondSlots[1] != nullableValue)
            throw new InvalidOperationException("Selected reference parameters lost their independent nullable wrappers");
        index._snapshot.DeclarationById["shape-setter"] = binding with {
            Name = "set_physical",
            DeclarationId = "shape-setter",
            AccessorKind = "set",
            ParamCount = 1,
            ParamTypeNodes = [new TypeNode.Fqn("System.Int32")],
            KotlinParameterTypes = [closedValue],
        };
        if (!index.TryNullableSlotsOfSelectedDeclaration(selectedOwner, "shape-setter", "set", false, 1, 1,
                out _, out var closedParameters, out _)
            || closedParameters.Single() != closedValue)
            throw new InvalidOperationException("Selected referenced setter borrowed a closed parameter from the use site");
        parameters[0].Constraints.Value[0] = result;
        if (declaration.TypeParams[0].Constraints.Value[0] != ownerVariable
            || metadataParameters[0].Constraints.Value[0] != ownerVariable)
            throw new InvalidOperationException("Typed metadata selection returned a mutable alias of its declaration cache");
        var presence = new[] {
            new BirTypeParameter { Name = "Absent" },
            new BirTypeParameter { Name = "Null", Constraints = OptionalField<TypeNode[]>.Null,
                SpecialConstraints = OptionalField<string[]>.Null, Reified = false, Variance = "out",
                ErasedInnerConstraints = new TypeNode[] { ownerVariable } },
            new BirTypeParameter { Name = "Empty", Constraints = Array.Empty<TypeNode>(),
                SpecialConstraints = Array.Empty<string>() },
        };
        var copy = CloneReferencedTypeParameters(presence);
        if (CloneReferencedTypeParameters(null) != null || CloneReferencedTypeParameters(Array.Empty<BirTypeParameter>()).Length != 0
            || copy[0].Constraints.IsPresent || copy[0].SpecialConstraints.IsPresent
            || !copy[1].Constraints.IsNull || !copy[1].SpecialConstraints.IsNull || !copy[1].Reified.HasValue
            || copy[1].Reified.Value || copy[1].Variance.Value != "out"
            || copy[1].ErasedInnerConstraints.Value.Single() != ownerVariable
            || !copy[2].Constraints.HasValue || copy[2].Constraints.Value.Length != 0
            || !copy[2].SpecialConstraints.HasValue || copy[2].SpecialConstraints.Value.Length != 0)
            throw new InvalidOperationException("Selected reference descriptors changed vector or optional-field presence");
        copy[1].ErasedInnerConstraints.Value[0] = result;
        if (presence[1].ErasedInnerConstraints.Value[0] != ownerVariable)
            throw new InvalidOperationException("Selected reference descriptor copies share erased-inner bounds");
        Console.WriteLine("[source override metadata selection] self-test OK (accessor, identity, shape, owner frames, independent parameters)");
    }
}
