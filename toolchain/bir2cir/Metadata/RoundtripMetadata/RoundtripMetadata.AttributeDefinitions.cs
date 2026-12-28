using DotKt.Bir;
using DotKt.Cir;

static partial class RoundtripMetadata
{
    // C# extension groups on targets without the framework marker require a
    // module-local attribute. Unlike a DotKt carrier it exposes its argument.
    internal static CirTypeDeclaration ExtensionMarkerDefinition(ReferenceMetadataIndex refs, int fieldSlot, int getterSlot)
    {
        const System.AttributeTargets targets = System.AttributeTargets.Class | System.AttributeTargets.Struct
            | System.AttributeTargets.Enum | System.AttributeTargets.Method | System.AttributeTargets.Property
            | System.AttributeTargets.Field | System.AttributeTargets.Event | System.AttributeTargets.Interface
            | System.AttributeTargets.Delegate;
        var usage = new AttributeApplication(new TypeNode.Fqn("System.AttributeUsageAttribute"),
            [new TypeNode.Fqn("System.AttributeTargets")], [new AttributeArgument.Int32Value((int)targets)],
            AttrExternal: true, AttrAssembly: "System.Runtime", NamedArgs: [
                new NamedAttributeArgument("property", "Inherited", new TypeNode.Fqn("System.Boolean"), new AttributeArgument.BooleanValue(false)),
            ]);
        var owner = new TypeNode.Fqn(CompanionExtensionBinding.LocalExtensionMarker);
        var text = new TypeNode.Fqn("System.String");
        var field = new CirField { Name = "_name", Type = text, Vis = "private", InitOnly = true, LocalFieldDefinitionSlot = fieldSlot };
        var ctor = new CirConstructor {
            Vis = "public", Params = [Param(text) with { Name = "name" }], BaseArgs = Array.Empty<ICirExpression>(),
            BaseCtorRef = ClrMemberResolution.ParameterlessBaseCtorRef(null, refs, "System.Attribute"),
            Body = [new CirFieldStore { OwnerType = owner, Name = field.Name, LocalFieldDefinitionSlot = fieldSlot,
                Recv = new CirThis(), Value = new CirLocal { Operand = new CirStorageOperand { Kind = CirStorageKind.Argument, Index = 0 } } }],
        };
        var getter = new CirMethod {
            Name = "get_Name", Vis = "public", Static = false, Virtual = false, Override = false, SpecialName = true,
            Ret = text, Params = [], LocalMethodDefinitionSlot = getterSlot,
            Body = new ICirStatement[] { new CirReturn { Value = OptionalField<ICirExpression>.Of(new CirFieldRead {
                OwnerType = owner, Name = field.Name, LocalFieldDefinitionSlot = fieldSlot, Recv = new CirThis(),
            }) } },
        };
        return AttrClass(owner.Name, refs, ctor) with {
            TypeDefName = TargetRuntimeCapabilities.ExtensionMarkerName,
            Attrs = new[] { ClrMemberResolution.BindFrameworkAttribute(usage, refs) },
            Fields = new[] { field }, Methods = new[] { getter },
            Properties = new[] { new CirProperty { Name = "Name", Type = text, GetSlot = getterSlot } },
        };
    }

    internal static void PruneAttributeDefinitions(List<CirFile> files, CirFile definitions)
    {
        var fileClasses = DeclarationEmission.MaterializedFileClasses(files.Select(file => file.Model).ToArray());
        for (var index = 0; index < files.Count; index++)
        {
            var file = files[index];
            if (!fileClasses.Contains(file.Model.FileClass) && file.Model.Attrs.HasValue)
                files[index] = file with { Model = file.Model with { Attrs = default } };
        }

        var definitionsIndex = files.IndexOf(definitions);
        var candidates = definitions.Model.Types.ToDictionary(type => type.Name, StringComparer.Ordinal);
        var implementation = Reachable(includeBodies: true);
        var reference = Reachable(includeBodies: false);
        files[definitionsIndex] = definitions with
        {
            Model = definitions.Model with {
                Types = definitions.Model.Types.Where(type => implementation.Contains(type.Name))
                    .Select(type => reference.Contains(type.Name) ? type : type with { ImplementationOnly = true }).ToArray(),
            },
        };

        HashSet<string> Reachable(bool includeBodies)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            var pending = new Queue<CirTypeDeclaration>();
            var references = new CirTypeReferences(name =>
            {
                if (candidates.TryGetValue(name, out var definition) && used.Add(name)) pending.Enqueue(definition);
            }, includeBodies);

            for (var index = 0; index < files.Count; index++)
                references.Visit(index == definitionsIndex ? files[index].Model with { Types = [] } : files[index].Model);
            while (pending.TryDequeue(out var definition)) references.Visit(definition);
            return used;
        }
    }
}
