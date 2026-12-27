using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Retire ordinary executable bodies after capturing Kotlin metadata so they
// need not finish physical lowering against the reference vocabulary. This
// is not PE body emission: ilemit stubs the complete set of body regions,
// including the separate constructor prologues and field initializers.
static partial class RefBodySquash
{
    internal static void Squash(BirFileDeclaration file, ReferenceMetadataIndex references, Action<BirGraphValue> retireDiscardedSubtree)
    {
        ArgumentNullException.ThrowIfNull(retireDiscardedSubtree);
        SquashMethods(file.Methods.OrEmpty());
        foreach (var type in file.Types.OrEmpty())
        {
            SquashMethods(type.Methods.OrEmpty());
            foreach (var constructor in type.Ctors.OrEmpty())
                if (constructor.Body.HasValue)
                {
                    Retire(constructor.Body.Value);
                    constructor.Body = SourceThrowStubBody(references);
                }
        }
        void SquashMethods(IEnumerable<BirFunctionDeclaration> methods)
        {
            foreach (var method in methods)
                if (!method.Abstract.OrDefault() && method.Body.HasValue)
                {
                    Retire(method.Body.Value);
                    method.Body = SourceThrowStubBody(references);
                }
        }
        void Retire(IBirStatement[] body)
        {
            // Retire each exact owned forest while still attached. The retained
            // method/ctor and all prologue, signature and metadata slots survive.
            foreach (var statement in body) retireDiscardedSubtree((BirGraphValue)statement);
        }
    }
    // The stub selects its core constructor where it is authored; constructor
    // resolution links it from the recorded key.
    internal static IBirStatement[] SourceThrowStubBody(ReferenceMetadataIndex references) =>
        [new BirThrow { Value = ClrMemberResolution.Authored(references, StubException(references)) }];

    // Late physical forwarders are born after constructor resolution, so their
    // stub is linked to the same selected constructor where it is authored.
    internal static IBirStatement[] LinkedThrowStubBody(ReferenceMetadataIndex references) =>
        [new BirThrow { Value = ClrMemberResolution.AuthoredLinked(references, StubException(references)) }];

    static BirNewClr StubException(ReferenceMetadataIndex references) => new() {
        Type = ClrMemberResolution.CoreOwner(references, "System.NotImplementedException"),
        ArgTypes = Array.Empty<TypeNode>(), Args = Array.Empty<IBirExpression>(),
    };
}
