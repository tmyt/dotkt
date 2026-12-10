using System;
using System.Collections.Generic;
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
        var metadata = index._assembliesByName[scope].DotKt;
        const string aliasName = "Probe.AliasedFace";
        var integer = new TypeNode.Fqn("System.Int32");
        metadata.PhysicalTypeBySemanticName[aliasName] = list.FullName;
        metadata.PhysicalTypeKinds[list.FullName] = "interface";
        metadata.AliasesByTypeDef[list.FullName] = new(list.FullName);
        // A name-only requery would reach a different CLR interface.
        index._ownerAlias[aliasName] = typeof(ICollection<>).FullName;
        // The local source owns "Contains"; a name-only query against this
        // reference view would use the equally-shaped "Remove" instead.
        index._membersByOwner[aliasName] = [new MemberBinding(aliasName, "testItem", 1, "Remove", true,
            false, ParamTypeNodes: [integer], DeclarationId: "ReferencedTestItem")];
        BirInheritedOverrideTarget Target(string id, string member)
        {
            var owner = new TypeNode.Fqn("Probe." + id);
            index._declarationById[id] = new MemberBinding(owner.Name, "pick", 1, member, true, false,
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
        index._ownerAlias.Add("System.Collections.ObjectModel.Collection", "System.Collections.Generic.List");
        index._ownerAlias.Add(fieldOwner.FullName, "System.Object");
        // KeyedCollection<TKey,TItem> uses its second slot for Collection<TItem>.
        var method = ClrMemberReferences.MemberRefOf(index, null, methodOwner.GetMethod("get_Item"),
            MemberRefNode.Kinds.Method, receiver, [new TypeNode.Fqn("System.String"), new TypeNode.Fqn("System.Int32")]);
        var field = ClrMemberReferences.FieldRefOf(index, null, fieldOwner.GetField("MinValue"), fieldOwner, null);
        if (method.Assembly != collection.Assembly.GetName().Name || method.DeclaringType is not TypeNode.Fqn {
                Name: "System.Collections.ObjectModel.Collection`1", Args: [TypeNode.Fqn { Name: "System.Int32" }] }
            || field.Assembly != core.GetName().Name || field.DeclaringType is not TypeNode.Fqn { Name: "System.DateTime" })
            throw new InvalidOperationException("Selected reflected members lost their declaring TypeDefs to a source alias");
    }

    static void NativePropertyAssociationSelfTest()
    {
        using var index = Build([typeof(IReadOnlyCollection<>).Assembly.Location]);
        var empty = Array.Empty<TypeNode>();
        void Getter(string owner, string method)
        {
            var bare = ReferenceMetadataReader.StripGenericArity(owner);
            index._membersByOwner[bare] = index._membersByPhysicalOwner[owner] = new() {
                new(bare, method, 0, null, false, false, ParamTypeNodes: empty, DeclarationPhysicalOwner: owner,
                    SourcePropertyName: "P", AccessorKind: "get", AssociatedPropertyName: "P")
            };
        }
        Getter("NativeClass", "ReadClass");
        Getter("NativeInterface", "ReadInterface");
        Getter("Middle`1", "WrongArity");
        index._referenceTypeShapes[new("NativeClass", 0)] = index._referenceTypeShapesByPhysicalOwner["NativeClass"] = new(
            0, "class", null, new[] { new TypeNode.Fqn("NativeInterface") });
        index._referenceTypeShapes[new("Middle", 0)] = index._referenceTypeShapesByPhysicalOwner["Middle"] = new(
            0, "class", new TypeNode.Fqn("NativeClass"), new[] { new TypeNode.Fqn("NativeInterface") });
        foreach (var (receiver, owner, method) in new[] { ("NativeClass", "NativeClass", "ReadClass"),
                     ("Middle", "NativeClass", "ReadClass"), ("NativeInterface", "NativeInterface", "ReadInterface") })
            if (!index.TryExternalPropertyAccessor(receiver, "P", "get", 0, 0, empty, null,
                    out var declaring, out _, out var getter) || declaring != owner || getter != method)
                throw new InvalidOperationException($"Expected {receiver}.P to bind to {owner}.{method}");

        var aliased = new TypeNode.Fqn("AliasCollection", [new TypeNode.Fqn("kotlin.String")]);
        var target = typeof(IReadOnlyCollection<>);
        index._ownerAlias[aliased.Name] = ReferenceMetadataReader.StripGenericArity(target.FullName);
        var binding = new MemberBinding(aliased.Name, "get_size", 0, "Count", true, false,
            ParamTypeNodes: [], SourcePropertyName: "size", AccessorKind: "get");
        // A namesake with a different binding does not participate after selection.
        index._membersByOwner[aliased.Name] = [binding with { Intrinsic = "NotCount" }, binding];
        if (index.SelectAliasedPropertyOverride(aliased, aliased, binding, out var declaration, out var property)
                is not { Name: "get_Count" } accessor
            || declaration.Name != target.FullName || declaration.DeclarationAssembly != target.Assembly.GetName().Name
            || property.GetMethod != accessor
            || index.SelectAliasedPropertyOverride(aliased, aliased, binding with { Intrinsic = null }, out _, out _) != null)
            throw new InvalidOperationException("Selected alias accessor did not use its explicit native property binding");
    }

    static void SelectedSourceConstraintShapeSelfTest()
    {
        var nested = typeof(List<>).GetNestedType("Enumerator");
        using var index = Build([nested.Assembly.Location]);
        var definition = index.ResolveRefTypeIn(nested.FullName, nested.Assembly.GetName().Name);
        index._exactPhysicalTypeByDottedName[ReferenceMetadataReader.OwnerIdentity("ShapeOwner", 1)] = nested.FullName;
        var bound = new TypeNode.Fqn("Bound");
        var ownerVariable = new TypeNode.Tv("type", 0);
        var result = new TypeNode.Fqn("object");
        var metadataParameters = new[] { new BirTypeParameter {
            Name = "T", Constraints = new TypeNode[] { ownerVariable },
        } };
        index._membersByOwner["ShapeOwner"] = new List<MemberBinding> {
            new(nested.FullName, "get_physical", 0, null, false, false, MethodArity: 1,
                ParamTypeNodes: Array.Empty<TypeNode>(), ReturnTypeNode: result,
                KotlinReturnType: new TypeNode.Tv("method", 0),
                SourcePropertyName: "value", AccessorKind: "get", DeclarationId: "shape-selected",
                MethodTypeParams: metadataParameters, SemanticMethodTypeParams: metadataParameters) {
                DeclaringReference = DeclaringReference.Of(definition),
            },
        };
        var binding = index._membersByOwner["ShapeOwner"].Single();
        index._declarationById.Add(binding.DeclarationId, binding);
        index._membersByOwner["ShapeOwner"].Add(binding with {
            Name = "get_namesake", DeclarationId = "shape-namesake",
        });
        var selected = new[] { new BirTypeParameter {
            Name = "T", Constraints = new TypeNode[] { new TypeNode.Tv("type", 1) },
        } };
        var declaringArgs = new TypeNode[] { bound };
        var implementationArgs = new TypeNode[] { new TypeNode.Fqn("Other"), bound };
        var selectedOwner = new TypeNode.Fqn(definition.FullName) { Assembly = definition.Assembly.GetName().Name };
        if (!index.TrySelectedSourceOverrideDeclaration(selectedOwner, "value", 1,
                Array.Empty<TypeNode>(), declaringArgs, selected, implementationArgs, false,
                out var declaration, accessorKind: "get", selectedDeclarationId: "shape-selected")
            || declaration.PhysicalMember != "get_physical"
            || index.TrySelectedSourceOverrideDeclaration(selectedOwner, "value", 1,
                Array.Empty<TypeNode>(), declaringArgs, selected, implementationArgs, false,
                out _, accessorKind: "set", selectedDeclarationId: "shape-selected")
            || index.TrySelectedSourceOverrideDeclaration(selectedOwner, "value", 1,
                Array.Empty<TypeNode>(), declaringArgs, selected, implementationArgs, false,
                out _, accessorKind: "get", selectedDeclarationId: "not-selected")
            || !index.TrySelectedSourceOverrideDeclaration(new TypeNode.Fqn(ReferenceMetadataReader.DottedFqn(BareOwnerFqn(selectedOwner.Name))), "value", 1,
                Array.Empty<TypeNode>(), declaringArgs, selected, implementationArgs, false,
                out _, accessorKind: "get", selectedDeclarationId: "shape-selected")
            || index.TrySelectedSourceOverrideDeclaration(new TypeNode.Fqn("Intermediate"), "value", 1,
                Array.Empty<TypeNode>(), declaringArgs, selected, implementationArgs, false,
                out _, accessorKind: "get", selectedDeclarationId: "shape-selected"))
            throw new InvalidOperationException("Typed override selection lost accessor, exact identity, or separate owner constraint frames");

        var selectedShape = KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(selected, implementationArgs);
        if (!index.TrySelectedNullableGenericSlotByShape(selectedOwner, "get_physical", false, 0, 1,
                Array.Empty<TypeNode>(), result, declaringArgs, selectedShape,
                out var returned, out _, out _, out var physical, out var parameters, out _, out _, out _,
                semanticConstraints: true, selectedPhysicalMember: "get_physical", selectedDeclarationId: "shape-selected")
            || physical != "get_physical" || returned != result || parameters.Length != 1
            || parameters[0].Constraints.Value[0] != ownerVariable
            || !index.TrySelectedNullableGenericSlotByShape(selectedOwner, "get_physical", false, 0, 1,
                Array.Empty<TypeNode>(), result, declaringArgs, null,
                out _, out _, out _, out _, out _, out _, out _, out _, semanticConstraints: true,
                selectedPhysicalMember: "get_physical", selectedDeclarationId: "shape-selected")
            || index.TrySelectedNullableGenericSlotByShape(selectedOwner, "get_physical", false, 0, 1,
                Array.Empty<TypeNode>(), result, declaringArgs, "0",
                out _, out _, out _, out _, out _, out _, out _, out _, semanticConstraints: true,
                selectedPhysicalMember: "get_physical", selectedDeclarationId: "shape-selected"))
            throw new InvalidOperationException("Typed nullable slot selection bypassed selected constraints or changed the referenced declaration frame");
        var carrier = new TypeNode.Nullable(ownerVariable);
        index._declarationById["shape-selected"] = binding with { NullableGenericRet = carrier, KotlinReturnType = carrier };
        var names = index._membersByOwner["ShapeOwner"];
        foreach (var candidates in new[] { names, names.AsEnumerable().Reverse().ToList(), new List<MemberBinding> { names[1] } })
        {
            index._membersByOwner["ShapeOwner"] = candidates;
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
        index._membersByOwner["ShapeOwner"] = names;
        var closedValue = new TypeNode.Fqn("kotlin.Int");
        index._declarationById["shape-setter"] = binding with {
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
        // Simulate the semantic name index containing a namesake but the selected
        // TypeDef having no such association. Selection by shape is permitted
        // within that TypeDef, not in the unscoped name index.
        const string property = "source_only_value";
        var namesake = binding with { SourcePropertyName = property, NullableGenericRet = carrier, KotlinReturnType = carrier };
        names.Add(namesake);
        if (!index.TryNullableGenericPropertySlot("ShapeOwner", property, "get", false, 0, 1,
                [], declaringArgs, out _, out _, out _))
            throw new InvalidOperationException("Unscoped nullable property lookup control did not read the name index");
        if (index.TryNullableGenericPropertySlot("ShapeOwner", property, "get", false, 0, 1,
                [], declaringArgs, out _, out _, out _, selectedOwner: selectedOwner))
            throw new InvalidOperationException("Initial nullable property lookup left the selected TypeDef's scope");
        index._membersByPhysicalOwner[definition.FullName] = [namesake];
        if (!index.TryNullableGenericPropertySlot("ShapeOwner", property, "get", false, 0, 1,
                [], declaringArgs, out var scopedReturn, out _, out _, selectedOwner: selectedOwner)
            || scopedReturn != carrier)
            throw new InvalidOperationException("Initial nullable property lookup did not read the selected TypeDef");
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
