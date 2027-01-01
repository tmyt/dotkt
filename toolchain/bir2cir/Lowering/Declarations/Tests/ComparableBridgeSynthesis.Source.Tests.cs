using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class ComparableBridgeSynthesis
{
    internal static void SourceSelfTest()
    {
        void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("Owning Comparable bridge: " + message);
        }
        TypeNode Self() => new TypeNode.Fqn("Comparable.Source");
        TypeNode Face() => new TypeNode.Fqn("kotlin.Comparable", new[] { Self() });
        BirFunctionDeclaration Target(string name = "compareTo") => new() {
            Name = name, DeclarationId = "selected-comparable", Ret = new TypeNode.Fqn("kotlin.Int"),
            Params = new[] { new BirParameter { Name = "other", Type = Self() } },
            Overrides = new[] { new BirOverride { Owner = Face(), Member = "compareTo", Kind = "method", DeclarationId = "stdlib-compareTo" } },
        };
        BirClassDefinition Owner(params BirFunctionDeclaration[] methods) => new() {
            Kind = "class", Name = "Comparable.Source", Methods = methods,
            Interfaces = new TypeNode[] { new TypeNode.Fqn("Example.Marker"), Face() },
        };
        BirFileDeclaration File(params IBirTypeDeclaration[] types) => new() { Types = types };
        bool Selects(BirOverride edge) => edge.DeclarationId.OrDefault() == "stdlib-compareTo";
        var erasedOwner = new TypeNode.Fqn("System.IComparable") { Assembly = "System.Runtime" };
        var erasedMethod = typeof(IComparable).GetMethod(nameof(IComparable.CompareTo));
        bool IsKotlinComparable(TypeNode.Fqn owner) => owner.Equals(Face());
        bool IsComparable(TypeNode.Fqn owner) => IsKotlinComparable(owner) || owner.Equals(erasedOwner);
        BirMethodImpl Erased() => new() { Owner = erasedOwner, Member = "CompareTo", Arity = 0,
            Params = new TypeNode[] { new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any")) }, Ret = new TypeNode.Fqn("kotlin.Int"),
            SelectedReferenceMethod = erasedMethod };
        BirCallInstance Forward(BirFunctionDeclaration method)
        {
            var calls = new List<BirCallInstance>();
            void Walk(BirGraphValue node)
            {
                if (node == null || node is IBirExecutablePayload) return;
                if (node is BirCallInstance call) calls.Add(call);
                node.VisitChildSlots(slot => Walk(slot.Value));
            }
            Walk(method);
            Require(calls.Count == 1, "bridge must contain exactly one selected forwarding call");
            return calls.Single();
        }

        var target = Target();
        var unrelated = new BirFunctionDeclaration { Name = "compareTo", Ret = new TypeNode.Fqn("kotlin.Nothing"),
            Params = new[] { new BirParameter { Name = "text", Type = new TypeNode.Fqn("kotlin.String") } } };
        var owner = Owner(unrelated, target);
        owner.Interfaces = owner.Interfaces.Value.Append(erasedOwner with { Assembly = "WrongLibrary" }).ToArray();
        var file = File(owner);
        var originalTypes = file.Types.Value;
        var originalInterfaces = owner.Interfaces.Value;
        var notices = new List<BirFunctionDeclaration>();
        ApplyAll(new[] { file }, type => type, IsComparable, IsKotlinComparable, Selects, Erased, (actualFile, actualOwner, bridge) => {
            Require(ReferenceEquals(actualFile, file) && ReferenceEquals(actualOwner, owner)
                && ReferenceEquals(owner.Methods.Value[^1], bridge)
                && owner.Interfaces.Value[^1].Equals(erasedOwner),
                "materialization notice must follow actual method and interface attachment");
            notices.Add(bridge);
        });
        var generated = notices.Single();
        var forward = Forward(generated);
        Require(ReferenceEquals(file.Types.Value, originalTypes) && ReferenceEquals(file.Types.Value[0], owner)
            && ReferenceEquals(owner.Methods.Value[0], unrelated) && ReferenceEquals(owner.Methods.Value[1], target)
            && owner.Interfaces.Value.Take(originalInterfaces.Length).SequenceEqual(originalInterfaces)
            && generated.Name.Value == "$comparableCompareTo$0" && generated.Static.Value == false && generated.Virtual.Value
            && !generated.Override.Value && !generated.Abstract.Value && generated.PhysicalSlotBridge.OrDefault()
            && generated.Vis.Value == "private" && !generated.DeclarationId.IsPresent
            && generated.ClrInterfaceImpls.Value is [var impl] && impl.Owner.Value.Equals(erasedOwner)
            && generated.Ret.Value.Equals(new TypeNode.Fqn("kotlin.Int"))
            && generated.Params.Value.Single().Type.Value.Equals(new TypeNode.Fqn("kotlin.Any")),
            "declaration identity, append order, explicit flags or erased slot changed");
        Require(forward.Method.Value == target.Name.Value && forward.Virtual.Value && forward.ClrOwnerResolved.Value
            && forward.LocalMethodDefinition != null && ReferenceEquals(forward.LocalMethodDefinition, target.LocalMethodDefinition)
            && unrelated.LocalMethodDefinition == null
            && forward.Recv.Value is BirThis && forward.OwnerType.Value.Equals(Self())
            && forward.Sig.Value.Single().Equals(Self()) && !forward.DeclarationId.IsPresent
            && forward.Sty.Value.Equals(target.Ret.Value) && !forward.Ret.IsPresent
            && forward.Args.Value is [BirCast { E.Value: BirLocal input } cast]
            && input.Binding.Value == generated.Params.Value[0].Binding.Value
            && cast.Type.Value.Equals(Self()), "frontend target relation, cast or semantic return stamp changed");
        ApplyAll(new[] { file }, null, IsComparable, IsKotlinComparable, Selects, Erased, (_, _, _) => throw new InvalidOperationException("Comparable bridge was appended twice"));
        Require(owner.Methods.Value.Length == 3, "erased CompareTo must make synthesis idempotent");

        var neverTarget = Target();
        neverTarget.Ret = new TypeNode.Fqn("kotlin.Nothing");
        var neverOwner = Owner(neverTarget);
        ApplyAll(new[] { File(neverOwner) }, null, IsComparable, IsKotlinComparable, Selects, Erased, (_, _, _) => { });
        var neverBridge = neverOwner.Methods.Value[^1];
        Require(neverBridge.Body.Value is [BirReturn { Value.Value: BirThrowExpression }]
            && Forward(neverBridge).Sty.Value.Equals(neverTarget.Ret.Value),
            "Nothing target must terminate the physical Int32 bridge without losing its stamp");

        // Spelling never selects: a same-spelled ordinary CompareTo(Any) neither suppresses the erased
        // slot nor becomes it, and an edge spelled like Comparable without its identity is not the slot.
        var homonym = new BirFunctionDeclaration { Name = "CompareTo", Ret = new TypeNode.Fqn("kotlin.Int"),
            Params = new[] { new BirParameter { Name = "o", Type = new TypeNode.Fqn("kotlin.Any") } } };
        var homonymTarget = Target();
        var homonymOwner = Owner(homonym, homonymTarget);
        BirFunctionDeclaration homonymBridge = null;
        ApplyAll(new[] { File(homonymOwner) }, null, IsComparable, IsKotlinComparable, Selects, Erased, (_, _, bridge) => homonymBridge = bridge);
        Require(homonymBridge != null && homonymBridge.Name.Value != "CompareTo"
            && ReferenceEquals(Forward(homonymBridge).LocalMethodDefinition, homonymTarget.LocalMethodDefinition),
            "a same-spelled ordinary member must not suppress or become the erased Comparable slot");
        var spelled = Target();
        spelled.Overrides.Value[0].DeclarationId = "unrelated";
        ApplyAll(new[] { File(Owner(spelled)) }, null, IsComparable, IsKotlinComparable, Selects, Erased,
            (_, _, _) => throw new InvalidOperationException("A Comparable-spelled edge without its identity was synthesized"));
        var ambiguous = Owner(Target(), Target("CompareTo"));
        var rejected = false;
        try { ApplyAll(new[] { File(ambiguous) }, null, IsComparable, IsKotlinComparable, Selects, Erased, (_, _, _) => { }); }
        catch (InvalidOperationException) { rejected = true; }
        Require(rejected, "two selected Comparable implementations must fail rather than pick one");
        ambiguous = Owner(Target());
        var collapsedTarget = Target();
        collapsedTarget.DeclarationId = "comparable-collapsed-target";
        var collapsed = Owner(collapsedTarget);
        var inheritedOnly = Owner();
        inheritedOnly.Methods = default;
        var contract = new BirInterfaceDefinition { Kind = "interface", Name = "Comparable.Contract",
            Interfaces = new[] { Face() }, Methods = new[] { Target() } };
        ApplyAll(new[] { File(inheritedOnly, contract) }, null, IsComparable, IsKotlinComparable, Selects, Erased,
            (_, _, _) => throw new InvalidOperationException("Inherited or interface target was synthesized"));
        Require(ambiguous.Methods.Value.Length == 1 && inheritedOnly.Methods.HasValue
            && inheritedOnly.Methods.Value.Length == 0 && inheritedOnly.Interfaces.Value.Length == 2
            && contract.Methods.Value.Length == 1, "class-only or empty-method presence policy changed");
        ApplyAll(new[] { File(collapsed) }, _ => new TypeNode.Fqn("kotlin.Any"), IsComparable, IsKotlinComparable, Selects, Erased,
            (_, _, _) => throw new InvalidOperationException("Collapsing Comparable face was synthesized"));
        Require(collapsed.Methods.Value.Length == 1 && collapsed.Interfaces.Value.Length == 2
            && DeclarationSignatureIdentity.SelectedInterfaceSlots(collapsedTarget).Single().SelectedReferenceMethod == erasedMethod,
            "physical Comparable collapse must retain its selected slot without adding a face or bridge");
        var mappedTarget = Target();
        mappedTarget.DeclarationId = "comparable-collapsed-mapped-target";
        var mapped = Owner(mappedTarget, new BirFunctionDeclaration { ClrInterfaceImpls = new[] { Erased() } });
        ApplyAll(new[] { File(mapped) }, _ => new TypeNode.Fqn("kotlin.Any"), IsComparable, IsKotlinComparable, Selects, Erased,
            (_, _, _) => throw new InvalidOperationException("Existing Comparable mapping was synthesized again"));
        Require(!DeclarationSignatureIdentity.SelectedInterfaceSlots(mappedTarget).Any(),
            "an exact existing erased MethodImpl must not register another mapping");
        Console.WriteLine("[source Comparable bridge] self-test OK (selected target, owning appends, Nothing, idempotence)");
    }
}
