using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

sealed partial class GenericRepresentationPolicy
{
    internal static void FieldRenameSourceSelfTest()
    {
        static void Need(bool condition, string message)
        { if (!condition) throw new InvalidOperationException("Native backing rename: " + message); }
        static void Reject(Action action, string message)
        {
            try { action(); }
            catch (InvalidOperationException) { return; }
            throw new InvalidOperationException("Native backing rename accepted " + message);
        }
        static OptionalField<IBirExpression> E(IBirExpression value) => OptionalField<IBirExpression>.Of(value);
        var variable = new TypeNode.Tv("type", 0);
        var unit = new TypeNode.Fqn("kotlin.Unit");
        var ownerType = new TypeNode.Fqn("RenameStorage", new TypeNode[] { variable });
        BirFieldGet Read(BirFieldDeclaration field, string label = null) => LocalFieldDefinitions.Select(new BirFieldGet {
            OwnerType = ownerType, Name = label ?? field.Name.Value, Ret = variable, Recv = new BirThis(),
        }, field);

        (GenericRepresentationPolicy Policy, BirFileDeclaration File, BirClassDefinition Owner,
            BirFieldDeclaration Early, BirFieldDeclaration Late, BirFieldDeclaration Plain) Prepared()
        {
            var fields = new[] { "early", "late", "plain" }.Select(name => new BirFieldDeclaration {
                Name = name, Type = variable,
            }).ToArray();
            var getters = fields.Select(field => new BirFunctionDeclaration {
                Name = field.Name, PropertyName = field.Name, PropertyAccessor = "get",
                PropertyAssociation = field.Name.Value + "-property", Ret = variable,
                Params = Array.Empty<BirParameter>(), Body = new IBirStatement[] {
                    new BirReturn { Value = E(Read(field)) },
                },
            }).ToArray();
            var properties = fields.Select(field => new BirPropertyDeclaration {
                Name = field.Name, Type = variable, PropertyAssociation = field.Name.Value + "-property",
                KotlinAccessors = new[] { "get" },
            }).ToArray();
            BirFunctionDeclaration Address(BirFieldDeclaration field) => new() {
                Name = "address" + field.Name.Value, Ret = unit, Params = Array.Empty<BirParameter>(),
                Body = new IBirStatement[] { new BirExpressionStatement { Expr = E(new BirNativeStatic {
                    Type = new TypeNode.Fqn("NativeStorage"), Method = "consume", Ret = unit,
                    Sig = new TypeNode[] { new TypeNode.ByRef(variable) },
                    Args = new IBirExpression[] { new BirByRefOf { Inner = E(Read(field, "plain")) } },
                }) } },
            };
            var owner = new BirClassDefinition { Name = "RenameStorage", Kind = "class",
                TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Fields = fields, Properties = properties,
                Methods = getters.Append(Address(fields[0])).ToArray() };
            var file = new BirFileDeclaration { FileClass = "RenameUses", Types = new IBirTypeDeclaration[] { owner } };
            var roots = new[] { file };
            // Select an ordinary supported byref field argument, not a ClrField
            // annotation combined artificially with a Kotlin Property row.
            var policy = CreateSource(roots, new Dictionary<string, string>(), null);
            policy.PrepareSourceLocations(roots);
            Need(policy._sourceNativeStorage.SetEquals(new BirGraphValue[] { fields[0] })
                && !fields[1]._nativeLocation.IsPresent && !fields[2]._nativeLocation.IsPresent,
                "source native selection did not follow the actual early address use");
            owner.Methods = owner.Methods.Value.Append(Address(fields[1])).ToArray();
            policy.RefreshPhysicalNativeLocations(roots);
            Need(policy._refreshedNativeLocations.Length == 2 && policy.IsNativeField(fields[1])
                && !policy._sourceNativeStorage.Contains(fields[1]) && !policy.IsNativeField(fields[2]),
                "physical refresh changed original eligibility or missed its later address use");
            KotlinPropertyAccessors.AllocateDeclarationsAndProperties(roots);
            Need(properties.All(property => property.IndexParameters.HasValue && property.IndexParameters.Value.Length == 0)
                && getters.All(getter => getter.Name.Value == KotlinPropertyAccessors.PhysicalName(getter.PropertyName.Value, "get")),
                "fixture did not pass through actual accessor/property allocation");
            var expected = fields.Select(field => BackingFieldRename.Mangle(field.Name.Value)).ToArray();
            BackingFieldRename.ApplyAll(roots);
            Need(ReferenceEquals(owner.Fields.Value, fields) && fields.Select(field => field.Name.Value).SequenceEqual(expected),
                "physical rename changed the selected field vector");
            return (policy, file, owner, fields[0], fields[1], fields[2]);
        }

        var state = Prepared();
        var policy = state.Policy;
        var fields = state.Owner.Fields.Value;
        Need(policy._pendingNativeStorage.Count == 1
            && ReferenceEquals(policy._pendingNativeStorage[state.Early.LocalFieldDefinition], state.Early)
            && policy.IsNativeField(Read(state.Early, "plain")) && policy.IsNativeField(Read(state.Late, "plain"))
            && !policy.IsNativeField(Read(state.Plain, state.Early.Name.Value)) && !state.Plain._nativeLocation.IsPresent
            && fields.SequenceEqual(new[] { state.Early, state.Late, state.Plain }, ReferenceEqualityComparer.Instance),
            "a physical label changed the selected native storage");

        var roots = new[] { state.File };
        var projection = SourcePolicyCustody(state.File);
        policy.CompleteSourceContinuation(roots, null, projection);
        Need(ReferenceEquals(state.Owner.Fields.Value[0], state.Early)
            && ReferenceEquals(state.Owner.Fields.Value[1], state.Late)
            && policy.IsNativeField(state.Early) && policy.IsNativeField(state.Late) && !policy.IsNativeField(state.Plain)
            && policy._pendingNativeStorage == null && policy._refreshedNativeLocations == null,
            "typed completion lost exact native declaration identity, selected plain storage, or retained source staging");
        projection.Release();

        var replaced = Prepared();
        replaced.Owner.Fields = new[] { (BirFieldDeclaration)replaced.Early.DeepClone(), replaced.Late, replaced.Plain };
        Reject(() => replaced.Policy.CompleteSourceContinuation(new[] { replaced.File }, null, SourcePolicyCustody(replaced.File)),
            "an equal replacement of the selected field after rename");
        Console.WriteLine("[native backing rename] self-test OK (selected source/physical fields, inert labels, exact continuing occurrences)");
    }
}
