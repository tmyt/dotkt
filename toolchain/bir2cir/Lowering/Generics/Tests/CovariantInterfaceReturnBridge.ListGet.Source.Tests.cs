using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class CovariantInterfaceReturnBridge
{
    static void ListGetSourceSelfTest()
    {
        foreach (var metadata in new[] { false, true })
        {
            using var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location],
                metadataBuild: metadata, runtimeStdlibBuild: !metadata);
            refs.SetLocalEmittedTypes(new HashSet<string> { ListGetContract });
            var variable = new TypeNode.Tv("type", 0);
            var sourceInt = new TypeNode.Fqn("kotlin.Int");
            var sourceBool = new TypeNode.Fqn("kotlin.Boolean");
            var sourceObject = new TypeNode.Nullable(new TypeNode.Fqn("kotlin.Any"));
            BirFunctionDeclaration Header(string name, TypeNode input, TypeNode result) => new() {
                Name = name, Params = new[] { new BirParameter { Name = "p", Type = input } }, Ret = result,
            };
            var contract = new BirInterfaceDefinition { Name = ListGetContract, Kind = "interface", Methods = new[] {
                Header(ListGetMatches, new TypeNode.Fqn("kotlin.Any"), sourceBool) with { DeclarationId = "contract-matches" },
                Header(ListGetValue, sourceInt, sourceObject) with { DeclarationId = "contract-get" },
            } };
            BirFunctionDeclaration Getter(string identity) => Header("selected-source-get", ListGetInt, ListGetObject) with {
                DeclarationId = identity, Overrides = new[] { new BirOverride {
                    Owner = new TypeNode.Fqn("kotlin.collections.List", new TypeNode[] { variable }),
                    Member = "get", Kind = "method", DeclarationId = "list-get",
                } },
            };
            var original = Getter("base-get");
            var native = Header("already-selected-native-forwarder", ListGetInt, variable);
            native.PhysicalSlotBridge = true;
            var owner = new BirClassDefinition { Name = "SelectedGetBase", Kind = "class",
                TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = new[] { original, native } };
            var child = new BirClassDefinition { Name = "SelectedGetChild", Kind = "class",
                TypeParams = new[] { new BirTypeParameter { Name = "T" } }, Methods = new[] { Getter("child-get") },
                Base = new TypeNode.Fqn(owner.Name.Value, new TypeNode[] { variable }) };
            var file = new BirFileDeclaration { Types = new IBirTypeDeclaration[] { child, owner, contract } };
            refs.CaptureCompilerRuntimeDeclarations([file]);
            var baseDefinition = new SourceDefinition(file, owner, null);
            var face = new TypeNode.Fqn("System.Collections.Generic.IReadOnlyList`1", new TypeNode[] { variable });
            native.ClrInterfaceImpls = new[] { SourceDescriptor(face, "get_Item", 0,
                new TypeNode[] { ListGetInt }, variable, null, false) };
            RecordSourceListGetter(baseDefinition, original, native, true, metadata);
            var definitions = new Dictionary<string, SourceDefinition> {
                [child.Name.Value] = new(file, child, null), [owner.Name.Value] = baseDefinition,
                [ListGetContract] = new(file, contract, null),
            };
            var callbacks = 0;
            var pending = PublishSourceListGetters(definitions, refs, (_, actualOwner, method) => {
                if (!ReferenceEquals(actualOwner.Methods.Value.Last(), method) || method.ClrInterfaceImpls.Value.Length != 0)
                    throw new InvalidOperationException("List provider publication lost actual append/source custody");
                callbacks++;
            }, metadata);
            if (!metadata)
                native.ClrInterfaceImpls = native.ClrInterfaceImpls.Value.Append(SourceDescriptor(
                    new TypeNode.Fqn("System.Collections.Generic.IList`1", new TypeNode[] { variable }), "get_Item", 0,
                    new TypeNode[] { ListGetInt }, variable, null, false)).ToArray();
            pending.CompletePhysical();
            var matches = owner.Methods.Value.Single(m => m.ClrInterfaceImpls.OrEmpty().Any(i => i.Member.OrDefault() == ListGetMatches));
            var get = owner.Methods.Value.Single(m => m.ClrInterfaceImpls.OrEmpty().Any(i => i.Member.OrDefault() == ListGetValue));
            var childMatches = child.Methods.Value.Single(m => m.ClrInterfaceImpls.OrEmpty().Any(i => i.Member.OrDefault() == ListGetMatches));
            var parentCall = ((BirReturn)childMatches.Body.Value.Last()).Value.Value as BirCallInstance;
            var captures = new List<BirNewBoundDelegate>();
            matches.Visit(node => { if (node is BirNewBoundDelegate capture) captures.Add(capture); });
            if (callbacks != 4 || matches.Ret.Value != sourceBool || get.Params.Value.Single().Type.Value != sourceInt
                || get.Ret.Value != sourceObject || matches.Vis.Value != "protected"
                || matches.ClrInterfaceImpls.Value.Single().LocalOverrideTarget != "contract-matches"
                || get.ClrInterfaceImpls.Value.Single().LocalOverrideTarget != "contract-get"
                || parentCall?.Method.Value != matches.Name.Value || parentCall.Virtual.Value || !parentCall.Super.Value
                || parentCall.OwnerType.Value != child.Base.Value
                || owner.Methods.Value.Count(m => m.Name.Value == native.Name.Value) != 1
                || captures.Count != (metadata ? 0 : 4) || owner.Fields.OrEmpty().Length != (metadata ? 0 : 2))
                throw new InvalidOperationException("Selected list provider lost its declaration signature, native target or inherited fallback");
            if (!metadata)
            {
                var expected = captures.Where(capture => !capture.Virtual.Value).ToArray();
                var actual = captures.Where(capture => capture.Virtual.Value).ToArray();
                var sourceCall = (BirCallInstance)((BirReturn)get.Body.Value.Single()).Value.Value;
                if (native.LocalMethodDefinition == null || original.LocalMethodDefinition == null || matches.LocalMethodDefinition == null
                    || !ReferenceEquals(parentCall.LocalMethodDefinition, matches.LocalMethodDefinition)
                    || !ReferenceEquals(sourceCall.LocalMethodDefinition, original.LocalMethodDefinition)
                    || expected.Any(capture => capture.Method.Value != native.Name.Value || !capture.SourceClrBoundary
                        || !ReferenceEquals(capture.LocalMethodDefinition, native.LocalMethodDefinition))
                    || actual.Any(capture => !capture.SourceClrBoundary || capture.FuncType.Value != expected[0].FuncType.Value)
                    || actual.Select(capture => ((TypeNode.Fqn)capture.OwnerType.Value).Name).ToHashSet().SetEquals(new[] {
                        "System.Collections.Generic.IReadOnlyList`1", "System.Collections.Generic.IList`1" }) != true
                    || sourceCall.DeclarationId.Value != original.DeclarationId.Value)
                    throw new InvalidOperationException("List source access was not tied to its exact selected native forwarding body");
            }
        }
    }
}
