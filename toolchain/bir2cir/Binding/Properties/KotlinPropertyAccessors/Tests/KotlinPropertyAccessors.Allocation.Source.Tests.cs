using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinPropertyAccessors
{
    internal static void AllocationSourceSelfTest()
    {
        static void Need(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Owning property allocation: " + message); }
        var text = new TypeNode.Fqn("kotlin.String");
        var integer = new TypeNode.Fqn("kotlin.Int");
        var receiver = new BirLocal { Binding = new BirLocalBinding() };
        var operand = new BirLocal { Binding = new BirLocalBinding() };
        var selected = new BirCallInstance { Method = "value", Prop = "get", Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("Own"), "selected-call"),
            Recv = receiver, Args = new IBirExpression[] { operand }, Sig = new TypeNode[] { text },
            ArgTypes = new TypeNode[] { integer }, Virtual = true };
        var ambiguous = new BirCallInstance { Method = "value", Prop = "get", Target = BirInstanceTarget.Lowered(new TypeNode.Fqn("Own")),
            Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding() } },
            Sig = Array.Empty<TypeNode>(), ArgTypes = new TypeNode[] { text } };
        var constrained = new BirConstrainedCall { Target = BirConstrainedTarget.Kotlin(new TypeNode.Fqn("Bound", new TypeNode[] { text }), "bound-call"), Method = "bound", Prop = "get",
            Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding() } }, Sig = new TypeNode[] { text }};
        var ordinaryStatic = new BirCallStatic { Method = "value", Prop = "get", Target = BirStaticTarget.Lowered(new TypeNode.Fqn("Own")),
            Args = new IBirExpression[] { new BirLocal { Binding = new BirLocalBinding() } }, Sig = new TypeNode[] { text } };
        var foreignOwner = new TypeNode.Fqn("Property.Ref") { KotlinAssembly = "External" };
        var selectedAccessor = new BirMemberReference { Name = "linked-get", DeclaringType = new TypeNode.Fqn(foreignOwner.Name), Assembly = "External" };
        var referenced = new BirCallInstance { Method = "local", Prop = "get", Target = BirInstanceTarget.Lowered(foreignOwner),
            Args = Array.Empty<IBirExpression>(), Virtual = true, MemberRef = selectedAccessor };
        var super = new BirConstrainedCall { Target = BirConstrainedTarget.External(selectedAccessor), Method = "local", Prop = "get",
            Args = Array.Empty<IBirExpression>(), Super = true};
        var localBeforeRef = new BirCallInstance { Method = "local", Prop = "get", Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("Property.Ref"), "local-call"),
            Args = Array.Empty<IBirExpression>() };
        // A fake-override call owns no declaration; the declarations its edge reaches select the local accessor.
        var fakeOverride = new BirCallInstance { Method = "value", Prop = "get", Target = BirInstanceTarget.Inherited(new TypeNode.Fqn("Derived"), new[] { new BirOverride { Owner = new TypeNode.Fqn("Derived"),
                Member = "value", Kind = "getter", InheritedTargets = new[] { new BirInheritedOverrideTarget {
                    Owner = new TypeNode.Fqn("Base"), DeclarationId = "base-getter" } } } }),
            Args = Array.Empty<IBirExpression>() };
        // A namesake on the same owner and with the same signature is not a selection.
        var namesake = new BirCallInstance { Method = "value", Prop = "get", Target = BirInstanceTarget.Kotlin(new TypeNode.Fqn("Own"), "other-call"),
            Args = new IBirExpression[] { operand }, Sig = new TypeNode[] { text } };
        var getter = new BirFunctionDeclaration { Name = "item", PropertyName = "item", PropertyAccessor = "get",
            PropertyAssociation = "item-association", DeclarationId = "getter", Ret = text, Params = Array.Empty<BirParameter>() };
        var setter = new BirFunctionDeclaration { Name = "already-narrow", PropertyName = "item", PropertyAccessor = "set",
            PropertyAssociation = "item-association", Ret = new TypeNode.Fqn("void"), Params = new[] { new BirParameter { Type = text } } };
        var kept = new BirPropertyDeclaration { Name = "item", Type = text, PropertyAssociation = "item-association",
            KotlinAccessors = new[] { "get", "set" } };
        var (fileGeneric, fileProperty) = Generic("file");
        var (typeGeneric, typeProperty) = Generic("type");
        var owner = new BirClassDefinition { Name = "Owner", Kind = "class", Methods = new[] { typeGeneric },
            Properties = new[] { typeProperty } };
        var calls = new BirGraphValue[] { selected, ambiguous, constrained, ordinaryStatic, referenced, super, localBeforeRef,
            fakeOverride, namesake };
        getter.Body = calls.Select(call => (IBirStatement)new BirExpressionStatement {
            Expr = OptionalField<IBirExpression>.Of((IBirExpression)call) }).ToArray();
        var methods = new[] { getter, setter, fileGeneric };
        var root = new BirFileDeclaration { Methods = methods, Properties = new[] { kept, fileProperty },
            Types = new IBirTypeDeclaration[] { owner } };
        var locals = new Dictionary<string, string> {
            ["selected-call"] = "selected-string",
            ["bound-call"] = "closed-owner",
            ["local-call"] = "local-first",
            ["base-getter"] = "inherited-base",
        };
        var retired = new List<BirPropertyDeclaration>();
        AllocateAll(root, locals, (actualOwner, properties) => {
            var vector = actualOwner is BirFileDeclaration file ? file.Properties.Value : ((IBirTypeDeclaration)actualOwner).Properties.Value;
            Need(properties.Count == 1 && vector.Count(row => ReferenceEquals(row, properties[0])) == 1,
                "retirement did not identify a unique still-attached actual row");
            Need(ReferenceEquals(actualOwner, retired.Count == 0 ? (BirGraphValue)root : owner), "owner/callback traversal order changed");
            retired.Add(properties[0]);
        });
        Need(selected.Method.Value == "selected-string" && selected.Virtual.Value && selected.DeclarationId.Value == "selected-call"
            && ReferenceEquals(selected.Recv.Value, receiver) && ReferenceEquals(selected.Args.Value[0], operand),
            "signature precedence, existing dispatch or operand identity changed");
        Need(ambiguous.Method.Value == PhysicalName("value", "get") && !ambiguous.Virtual.IsPresent
            && constrained.Method.Value == "closed-owner" && constrained.PropertyName.Value == "bound",
            "incomplete signature ambiguity or constructed-owner substitution changed");
        Need(fakeOverride.Method.Value == "inherited-base" && namesake.Method.Value == PhysicalName("value", "get"),
            "a fake override lost its reached declaration, or a namesake was selected by owner and signature");
        Need(ordinaryStatic.Method.Value == PhysicalName("value", "get") && ordinaryStatic.PropertyName.Value == "value",
            "static calls incorrectly used instance/reference allocation");
        Need(referenced.Method.Value == "linked-get" && referenced.Virtual.Value
            && super.Method.Value == "linked-get" && !super.Virtual.IsPresent
            && localBeforeRef.Method.Value == "local-first" && !localBeforeRef.Virtual.IsPresent,
            "local namesake displaced the linked accessor or changed dispatch");
        Need(!selected.Prop.IsPresent && !ambiguous.Prop.IsPresent && !constrained.Prop.IsPresent
            && !ordinaryStatic.Prop.IsPresent && !referenced.Prop.IsPresent && !super.Prop.IsPresent,
            "consumed property-call roles survived allocation");
        Need(ReferenceEquals(root.Methods.Value, methods) && ReferenceEquals(root.Properties.Value.Single(), kept)
            && owner.Properties.Value.Length == 0 && retired.Count == 2 && ReferenceEquals(retired[0], fileProperty)
            && ReferenceEquals(retired[1], typeProperty) && getter.Name.Value == PhysicalName("item", "get")
            && setter.Name.Value == "already-narrow" && kept.IndexParameters.Value.Length == 0,
            "declarations were copied, a narrowed name was lost, or exact generic-property removals changed");
        Need(fileGeneric.KotlinPropertyAccessorCarrier.Value.Association.Value == "file-association"
            && typeGeneric.KotlinPropertyAccessorCarrier.Value.Name.Value == "type"
            && fileProperty.IndexParameters.Value.Length == 0 && fileProperty.SelectedPropertyAccessors == null
            && fileProperty.PropertyAssociation.Value == "file-association" && fileProperty.KotlinAccessors.Value.Single() == "get",
            "unrepresentable generic accessor metadata or explicit absent accessor state was lost");
        var keptVector = root.Properties.Value;
        AllocateAll(root, locals, (_, _) => throw new InvalidOperationException("Repeated retirement"));
        Need(ReferenceEquals(root.Properties.Value, keptVector) && selected.Method.Value == "selected-string",
            "allocation changed an already-consumed call or rewrote an unchanged owner vector");
        Console.WriteLine("[owning property allocation] self-test OK (exact call selection, dispatch, association, callback-before-detach and identity)");

        (BirFunctionDeclaration Method, BirPropertyDeclaration Property) Generic(string name) => (
            new BirFunctionDeclaration { Name = name, PropertyName = name, PropertyAccessor = "get", PropertyAssociation = name + "-association",
                TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Ret = new TypeNode.Tv("method", 0), Params = Array.Empty<BirParameter>() },
            new BirPropertyDeclaration { Name = name, Type = new TypeNode.Tv("method", 0), PropertyAssociation = name + "-association", KotlinAccessors = new[] { "get" } });
    }
}
