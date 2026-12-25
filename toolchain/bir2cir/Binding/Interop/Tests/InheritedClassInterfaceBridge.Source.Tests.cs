using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class InheritedClassInterfaceBridge
{
    internal static void SourceSelfTest()
    {
        var text = new TypeNode.Fqn("kotlin.String");
        var ownerVariable = new TypeNode.Tv("type", 0);
        var methodVariable = new TypeNode.Tv("method", 0);
        var sourceParameters = new[] { new BirTypeParameter { Name = "M", Constraints = new TypeNode[] { ownerVariable } } };
        var original = new BirFunctionDeclaration {
            Name = "projectedRead", DeclarationId = "source-read", Static = false, Virtual = false,
            Params = new[] { new BirParameter { Name = "input", Type = methodVariable } },
            Ret = text, TypeParams = sourceParameters, Mods = new BirModifiers { Suspend = true },
        };
        var namesake = (BirFunctionDeclaration)original.DeepClone();
        namesake.Name = "read";
        namesake.DeclarationId = "unselected-read";
        namesake.Virtual = true;
        var fact = new BirInheritedClassMethod {
            Member = "read", Params = new[] { new BirParameter { Name = "input", Type = methodVariable } },
            Ret = text, Mods = new BirModifiers { Suspend = true },
            TypeParams = new[] { new BirTypeParameter { Name = "M", Constraints = new TypeNode[] { text } } },
            MethodTypeParameterBoundsPre = new SourceBoundsSnapshot(new Dictionary<int, TypeNode[]> { [0] = new TypeNode[] { text } }),
            InheritedImplementation = new BirInheritedImplementation {
                Owner = new TypeNode.Fqn("Base"), Member = "read", Sig = new TypeNode[] { methodVariable },
                TypeParams = sourceParameters, DeclarationId = "source-read",
            },
            Overrides = new[] {
                new BirOverride { Owner = new TypeNode.Fqn("Base"), Member = "read", DeclarationId = "source-read" },
                new BirOverride { Owner = new TypeNode.Fqn("Contract"), Member = "read", DeclarationId = "contract-read" },
            },
        };
        var derived = new BirClassDefinition {
            Name = "Derived", Kind = "class", Base = new TypeNode.Fqn("Base", new TypeNode[] { text }),
            Interfaces = new TypeNode[] { new TypeNode.Fqn("Contract") },
            Methods = Array.Empty<BirFunctionDeclaration>(), InheritedClassMethods = new[] { fact },
        };
        var file = new BirFileDeclaration { Types = new IBirTypeDeclaration[] {
            new BirClassDefinition { Name = "Base", Kind = "class", Methods = new[] { namesake, original },
                TypeParams = new[] { new BirTypeParameter { Name = "T" } } },
            new BirInterfaceDefinition { Name = "Contract", Kind = "interface", Methods = Array.Empty<BirFunctionDeclaration>() },
            derived,
        } };
        MaterializeEarlyDeclarations(new[] { file }, null);
        var bridge = derived.Methods.Value.Single();
        if (bridge.Name.Value != "read" || !bridge.Virtual.Value || bridge.Static.Value || bridge.Override.Value
            || bridge.Abstract.Value || bridge.Vis.Value != "public" || bridge.SuspendRet.Value != text
            || bridge.DeclarationId.Value != DeclarationIdentityBinding.InheritedProjectionId("Derived", new[] { "source-read" })
            || !bridge.Generated.Value || bridge.DeclarationSourceName.Value != "read"
            || bridge.Overrides.Value.Single().DeclarationId.Value != "contract-read"
            || bridge.Body.Value.Single() is not BirReturn { Value.HasValue: true } returned
            || returned.Value.Value is not BirCallInstance call || call.Method.Value != "projectedRead"
            || call.DeclarationId.Value != "source-read" || !call.SuspendCall.Value || !call.ClrOwnerResolved.Value
            || !ReferenceEquals(call.LocalMethodDefinition, RuntimeMethodDefinitions.IdentityOf(original))
            || call.OwnerType.Value != new TypeNode.Fqn("Base", new TypeNode[] { text })
            || call.TypeArgs.Value.Single() != methodVariable || call.Sig.Value.Single() != methodVariable
            || call.Args.Value.Single() is not BirLocal input
            || input.Binding != bridge.Params.Value.Single().Binding
            || bridge.MethodTypeParameterBoundsPre.Value.Bounds[0].Single() != text)
            throw new InvalidOperationException("Owning inherited suspend materialization changed the selected slot, source facts or generic frames");
        bridge.Params.Value[0].Name = "changed";
        bridge.Overrides.Value[0].Member = "changed";
        if (fact.Params.Value[0].Name.Value != "input" || fact.Params.Value[0].Binding == bridge.Params.Value[0].Binding
            || fact.Overrides.Value[1].Member.Value != "read")
            throw new InvalidOperationException("Inherited bridge and retained source fact share mutable occurrences");

        original.Virtual = true;
        derived.Methods = Array.Empty<BirFunctionDeclaration>();
        MaterializeEarlyDeclarations(new[] { file }, null);
        if (derived.Methods.Value.Length != 0)
            throw new InvalidOperationException("An already-virtual inherited target acquired an unnecessary suspend bridge");

        var sourceShape = KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(sourceParameters, new TypeNode[] { text });
        if (sourceShape != "1:{" + SupertypeGraph.TypeKey(text) + "}|{}"
            || sourceShape != KotlinOverrideSlotBridge.MethodTypeParameterShapeKey(sourceParameters, new TypeNode[] { text })
            || KotlinOverrideSlotBridge.SameSourceMethodTypeParameterShape(sourceParameters,
                new[] { new BirTypeParameter { Name = "Other", Constraints = new TypeNode[] { new TypeNode.Fqn("OtherBound") } } },
                new TypeNode[] { text }, new TypeNode[] { text }))
            throw new InvalidOperationException("Owning generic declaration shape disagrees with the shared constraint policy");
        Console.WriteLine("[owning inherited suspend] self-test OK (selected nonvirtual slot, constraints, source identity, frames, independent occurrences, virtual suppression)");
    }
}
