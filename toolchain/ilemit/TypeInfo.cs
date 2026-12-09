// AUTO-SPLIT from Program.cs — part of the `Emitter` partial class (see Program.cs for the overview).
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using DotKt.Cir;

// Exact signature used only to reject duplicate MethodDefs when declaring them.
readonly record struct MethodSigKey(string Name, int GenericArity, string Parameters, string Return)
{
    public override string ToString() =>
        GenericArity == 0
            ? Name + "(" + Parameters + ")"
            : Name + "``" + GenericArity + "(" + Parameters + ")";
}

sealed class TypeInfo
{
    public TypeBuilder TB;
    public ICirContainer Def;
    public CirTypeDeclaration TypeDeclaration => Def as CirTypeDeclaration;
    public bool IsFileClass;
    public MethodBuilder EntryPointTarget;
    public OptionalField<AttributeApplication[]> EntryPointAttrs;
    public string BaseName;                 // the base's bare FQN name (for _types lookup / chain-walk)
    public DotKt.Bir.TypeNode.Fqn BaseFqn;  // the base as a structured Fqn (with args), for constructing a generic base
    public Type ClrBase;   // set when the base is a REFERENCED .NET type; resolved by reflection, not in _types
    public readonly Dictionary<CirField, FieldBuilder> DeclaredFields = new(ReferenceEqualityComparer.Instance);
    public readonly Dictionary<CirEnumEntry, FieldBuilder> DeclaredEnumEntries = new(ReferenceEqualityComparer.Instance);
    // Bodies and attributes attach to the same CIR occurrence that declared the MethodDef.
    public readonly Dictionary<CirMethod, MethodBuilder> DeclaredMethods = new(ReferenceEqualityComparer.Instance);
    public readonly HashSet<MethodSigKey> MethodSignatures = new();
    // Used only when allocating the executable entry wrapper's name.
    public readonly Dictionary<string, int> MethodNameCounts = new();
    public ConstructorBuilder Ctor;       // primary ctor (Ctors[0]) — convenience for the common single-ctor path
    public CirConstructor CtorDef;
    public readonly List<ConstructorBuilder> Ctors = new();   // all ctors (primary + secondary)
    public readonly List<CirConstructor> CtorDefs = new();
    public bool CtorsDefined;              // guards EnsureCtorsDefined (may run early from BuildAttribute, then again in pass 3)
    public bool IsInterface;
    public bool IsDelegate;
    public bool IsEnum;
    public Type Created;                   // baked enum Type (created early so its tokens are valid in other IL)
    // All physical generic parameters: source-declared plus any explicit nested captures chosen by bir2cir.
    public readonly List<GenericTypeParameterBuilder> TypeParams = new();
    public bool IsGeneric => TypeParams.Count > 0;
    public Type AsType => Created ?? TB;
}
