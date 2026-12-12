using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ClrMemberResolution
{
    // The System.Object slot of a kotlin.Any override is selected from the declaration's override edge to kotlin.Any,
    // never from the physical name the declaration was allocated.
    internal static void ObjectOverrideRoleSourceSelfTest()
    {
        static void Need(bool value, string reason)
        { if (!value) throw new InvalidOperationException("Object override role: " + reason); }
        var references = ReferenceMetadataIndex.Build(new[] { typeof(object).Assembly.Location });
        var localTypes = new HashSet<string>(StringComparer.Ordinal);
        var any = new TypeNode.Fqn("kotlin.Any");
        var objectType = new TypeNode.Fqn("System.Object");
        static BirParameter[] Parameters(int count) =>
            Enumerable.Range(0, count).Select(index => new BirParameter { Name = "p" + index }).ToArray();
        BirOverride Edge(TypeNode owner, string member, int arity, string kind = "method") =>
            new() { Owner = owner, Member = member, Kind = kind, Arity = arity, DeclarationId = member };
        // Representation entry consumes override edges and captures the Object role first, as the pipeline does.
        static BirFunctionDeclaration Captured(BirFunctionDeclaration declaration)
        {
            CaptureObjectSlotRole(declaration, id => id switch {
                "toString" => new("kotlin.Any", "ToString", 0, false),
                "hashCode" => new("kotlin.Any", "hashCode", 0, false),
                "equals" => new("kotlin.Any", "equals", 1, false),
                _ => null,
            });
            declaration.Overrides = default;
            return declaration;
        }
        BirFunctionDeclaration Declaration(string placedName, int parameters, params BirOverride[] edges) => Captured(new() {
            Name = placedName, Params = Parameters(parameters), ObjectOverride = true, Overrides = edges,
        });

        // A hashCode override that ties with a same-signature interface member is placed under another name. The
        // interface edge is ordinary; the kotlin.Any edge alone carries the role.
        var placedHash = Declaration("fun<GetHashCode>hashCode", 0,
            Edge(new TypeNode.Fqn("probe.Hashable"), "hashCode", 0), Edge(any, "hashCode", 0));
        Apply(placedHash, references, localTypes);
        Need(placedHash.RequiresClrOverride.Value && placedHash.ClrOverrideRef.Value.Name.Value == "GetHashCode"
            && placedHash.ClrOverrideRef.Value.DeclaringType.Value is TypeNode.Fqn { Name: "System.Object" }
            && placedHash.ClrOverrideRef.Value.ParameterTypes.Value.Length == 0
            && !placedHash.ObjectOverride.IsPresent && !placedHash.PendingOverrideOwner.IsPresent
            && !placedHash.PendingOverrideNativeKey.IsPresent && placedHash.ObjectSlotRoleEdges == null
            && placedHash.Name.Value == "fun<GetHashCode>hashCode",
            "a placed hashCode override did not bind System.Object.GetHashCode from its kotlin.Any edge");

        // The physical name may even spell another slot; the edge still decides.
        var misleading = Declaration("ToString", 1, Edge(any, "equals", 1));
        Apply(misleading, references, localTypes);
        Need(misleading.ClrOverrideRef.Value.Name.Value == "Equals"
            && misleading.ClrOverrideRef.Value.ParameterTypes.Value is [TypeNode.Fqn { Name: "System.Object" }]
            && misleading.ClrOverrideRef.Value.ReturnType.Value == new TypeNode.Fqn("System.Boolean"),
            "an equals override named like another slot bound by its spelling");

        var canonical = Declaration("fun<ToString>toString", 0, Edge(any, "toString", 0));
        Apply(canonical, references, localTypes);
        Need(canonical.ClrOverrideRef.Value.Name.Value == "ToString", "an already canonical kotlin.Any role did not decode");

        var plain = Captured(new BirFunctionDeclaration { Name = "toString", Params = Parameters(0), ObjectOverride = false,
            Overrides = new[] { Edge(any, "toString", 0) } });
        Apply(plain, references, localTypes);
        Need(!plain.ObjectOverride.IsPresent && !plain.RequiresClrOverride.IsPresent && !plain.ClrOverrideRef.IsPresent
            && plain.ObjectSlotRoleEdges == null,
            "a declaration without the Object-override fact acquired a System.Object slot");

        // kotlin.Any's own members override nothing in Kotlin: each declaration is its own role.
        static BirFunctionDeclaration Own(string name, string id, int count) => Captured(new() {
            Name = name, DeclarationId = id, Params = Parameters(count), ObjectOverride = true,
        });
        var anyToString = Own("ToString", "toString", 0);
        var anyEquals = Own("equals", "equals", 1);
        Apply(new BirClassDefinition { Name = "kotlin.Any", Kind = "class", Methods = new[] { anyToString, anyEquals } },
            references, localTypes);
        Need(anyToString.ClrOverrideRef.Value.Name.Value == "ToString" && anyEquals.ClrOverrideRef.Value.Name.Value == "Equals",
            "a kotlin.Any member did not bind its own System.Object slot");

        // Broken role facts fail instead of falling back to the declaration's name.
        void Reject(string label, BirFunctionDeclaration declaration, string message, BirGraphValue root = null)
        {
            try { Apply(root ?? declaration, references, localTypes); }
            catch (InvalidOperationException error) when (error.Message.Contains(message, StringComparison.Ordinal)) { return; }
            throw new InvalidOperationException($"Object override role: {label} was not rejected with '{message}'");
        }
        Reject("no kotlin.Any edge", Declaration("toString", 0, Edge(new TypeNode.Fqn("probe.Named"), "toString", 0)),
            "carries 0 override edge(s) to kotlin.Any");
        Reject("same spelling on a CLR TypeDef", Declaration("toString", 0,
            Edge(any with { Assembly = "Namesake" }, "toString", 0)), "carries 0 override edge(s) to kotlin.Any");
        Reject("same spelling in another Kotlin module", Declaration("toString", 0,
            Edge(any with { KotlinAssembly = "Namesake" }, "toString", 0)), "carries 0 override edge(s) to kotlin.Any");
        Reject("two kotlin.Any edges", Declaration("toString", 0, Edge(any, "toString", 0), Edge(any, "hashCode", 0)),
            "carries 2 override edge(s) to kotlin.Any");
        Reject("non-member role", Declaration("toString", 0, Edge(any, "finalize", 0)),
            "kotlin.Any does not declare");
        Reject("CLR spelling on a Kotlin edge", Declaration("toString", 0, Edge(any, "ToString", 0)
            with { DeclarationId = "toString" }), "kotlin.Any does not declare");
        Reject("missing role", Declaration("toString", 0, new BirOverride { Owner = any, Kind = "method", Arity = 0 }),
            "member '<missing>'");
        Reject("wrong arity", Declaration("equals", 0, Edge(any, "equals", 0)),
            "that member is a method of arity 1");
        Reject("wrong kind", Declaration("toString", 0, Edge(any, "toString", 0, "getter")),
            "as getter with arity 0");
        Reject("conflicting selected declaration", Declaration("toString", 0, Edge(any, "toString", 0) with { DeclarationId = "hashCode" }),
            "does not match its selected kotlin.Any declaration");
        Reject("edgeless member outside kotlin.Any", Declaration("toString", 0), "carries 0 override edge(s) to kotlin.Any");
        void RejectInAny(string label, BirFunctionDeclaration declaration, string message) => Reject(label,
            declaration, message, new BirClassDefinition { Name = "kotlin.Any", Kind = "class", Methods = new[] { declaration } });
        RejectInAny("edgeless namesake declaration", Own("ToString", "namesake", 0), "carries 0 override edge(s) to kotlin.Any");
        RejectInAny("rejected edge cannot become an edgeless self-selection", Captured(new() {
            Name = "ToString", DeclarationId = "toString", Params = Parameters(0), ObjectOverride = true,
            Overrides = new[] { Edge(any with { Assembly = "Namesake" }, "toString", 0) },
        }), "carries 0 override edge(s) to kotlin.Any");
        RejectInAny("kotlin.Any member with the wrong arity", Own("hashCode", "hashCode", 1), "that member is a method of arity 0");
        Reject("static", Captured(new BirFunctionDeclaration { Name = "toString", Params = Parameters(0), ObjectOverride = true,
            Static = true, Overrides = new[] { Edge(any, "toString", 0) } }), "cannot override a System.Object slot");
        Reject("second external base", Captured(new BirFunctionDeclaration { Name = "toString", Params = Parameters(0),
            ObjectOverride = true, PendingOverrideOwner = objectType, Overrides = new[] { Edge(any, "toString", 0) } }),
            "and another external base slot");
        Console.WriteLine("[object override role] self-test OK (placed names, edge-selected and kotlin.Any roles, exact descriptors, broken facts)");
    }
}
