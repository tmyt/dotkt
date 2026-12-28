using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static partial class KotlinCollectionSlotSynthesis
{
    internal static BirOverride FixtureProtocolEdge(string owner, string member, string kind, int arity) => new() {
        Owner = new TypeNode.Fqn(owner), Member = member, Kind = kind, Arity = arity,
        DeclarationId = FixtureIdentity(owner, member, kind, arity),
    };

    static string FixtureIdentity(string owner, string member, string kind, int arity) =>
        $"fixture-protocol:{owner}:{member}:{kind}:{arity}";

    internal static ReferenceMetadataIndex FixtureProtocols(params IBirTypeDeclaration[] physicalSlots)
    {
        var refs = ReferenceMetadataIndex.Build([typeof(object).Assembly.Location], runtimeStdlibBuild: true);
        refs.CaptureCompilerRuntimeDeclarations([new BirFileDeclaration {
            Types = Slots.GroupBy(slot => slot.DeclaringInterface).Select(group => (IBirTypeDeclaration)
                new BirInterfaceDefinition {
                    Name = group.Key, Kind = "interface",
                    Methods = group.Select(role => new BirFunctionDeclaration {
                        Name = role.Member,
                        DeclarationId = FixtureIdentity(role.DeclaringInterface, role.Member, role.Kind, role.Arity),
                        Abstract = true,
                        PropertyName = role.Kind == "getter" ? OptionalField<string>.Of(role.Member) : default,
                        PropertyAccessor = role.Kind == "getter" ? OptionalField<string>.Of("get") : default,
                        Params = Enumerable.Range(0, role.Arity).Select(index => new BirParameter {
                            Name = "p" + index, Type = new TypeNode.Fqn("kotlin.Any"),
                        }).ToArray(),
                    }).ToArray(),
                }).Concat(physicalSlots).ToArray(),
        }]);
        return refs;
    }
}
