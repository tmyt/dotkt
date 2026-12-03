using DotKt.Bir;
using DotKt.Bir.Lowering;

// Follow references through typed CIR without serializing it or walking opaque
// Kotlin payloads. MemberRefs select external declarations; only the actual
// declaring-type instantiation can name a local type.
sealed partial class CirTypeReferences
{
    readonly Action<string> UseLocalType;
    readonly Action<TypeNode> typeUse;
    readonly bool includeBodies;

    internal CirTypeReferences(Action<string> useLocalType, bool includeBodies)
    {
        UseLocalType = useLocalType;
        this.includeBodies = includeBodies;
        typeUse = type =>
        {
            if (type is TypeNode.Fqn { Assembly: null } nominal)
                useLocalType(nominal.Name);
        };
    }

    void VisitType(TypeNode type) => BirGraphNameFields.VisitTypeNodes(type, typeUse);

    void Visit_memberRef(MemberRefNode value)
    {
        if (value.DeclaringType is TypeNode.Fqn { Args: { } arguments })
            foreach (var argument in arguments) VisitType(argument);
    }
}
