using System.Security.Cryptography;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Names a role of an already selected callable. This is not a lookup key:
// callers supply the preserved semantic signature, not its lowered slots.
internal sealed record PublishedCallableShape(string Name, IReadOnlyList<BirTypeParameter> Binders,
    IReadOnlyList<PublishedCallableShape.Input> Parameters, TypeNode Result, int ResultContexts, bool Suspend)
{
    static readonly Comparer<byte[]> BoundOrder = Comparer<byte[]>.Create(
        static (left, right) => left.AsSpan().SequenceCompareTo(right));

    internal readonly record struct Input(TypeNode Type, byte Role, int FunctionContexts);

    static Input Parameter(BirParameter parameter, TypeNode type)
    {
        var mods = parameter.Mods.OrDefault();
        byte role = mods?.ExtensionReceiver.OrDefault() == true ? (byte)1 :
            mods?.Context.OrDefault() == true ? (byte)2 : (byte)0;
        return new(type, role, parameter.CtxFnType.OrDefault());
    }

    internal static PublishedCallableShape Method(BirFunctionDeclaration method, SourceDeclarationSignature signature) =>
        new(method.Name.Value, method.TypeParams.OrEmpty().Select(row => (BirTypeParameter)row.DeepClone()).ToArray(),
            method.Params.OrEmpty().Select((p, index) => Parameter(p, signature.Parameters[index])).ToArray(),
            signature.Return, method.RetCtxFnType.OrDefault(), method.Mods.OrDefault()?.Suspend.OrDefault() == true);

    internal static PublishedCallableShape GeneratedMethod(BirFunctionDeclaration method) =>
        new(method.Name.Value, method.TypeParams.OrEmpty(),
            method.Params.OrEmpty().Select(p => Parameter(p, FunctionSignatureIdentity.SignatureType(p))).ToArray(),
            method.Ret.Value, method.RetCtxFnType.OrDefault(), method.Mods.OrDefault()?.Suspend.OrDefault() == true);

    internal static PublishedCallableShape Constructor(IEnumerable<BirParameter> parameters) =>
        new(".ctor", [], parameters.Select(p => Parameter(p, BirGraphValue.CopyType(p.Type.Value))).ToArray(),
            new TypeNode.Fqn("kotlin.Unit"), 0, false);

    internal string Suffix(string role, string declaringType)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write("dotkt-published-callable");
        writer.Write((byte)1);
        writer.Write(role);
        writer.Write(declaringType);
        writer.Write(Name);
        writer.Write(Suspend);
        writer.Write(Binders.Count);
        foreach (var binder in Binders) WriteBinder(writer, binder);
        writer.Write(Parameters.Count);
        foreach (var input in Parameters)
        {
            writer.Write(input.Role);
            writer.Write(input.FunctionContexts);
            WriteType(writer, input.Type);
        }
        writer.Write(ResultContexts);
        WriteType(writer, Result);
        writer.Flush();
        return Convert.ToHexString(SHA256.HashData(bytes.GetBuffer().AsSpan(0, (int)bytes.Length)).AsSpan(0, 16));
    }

    static void WriteBinder(BinaryWriter writer, BirTypeParameter binder)
    {
        writer.Write(binder.Variance.OrDefault() ?? "");
        writer.Write(binder.Reified.OrDefault());
        var special = binder.SpecialConstraints.OrEmpty().Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        writer.Write(special.Length);
        foreach (var constraint in special) writer.Write(constraint);

        // An intersection bound is a set. Preserving an erased source bound
        // separately does not create a new binder constraint.
        var bounds = new SortedSet<byte[]>(BoundOrder);
        foreach (var constraint in binder.Constraints.OrEmpty().Concat(binder.ErasedInnerConstraints.OrEmpty()))
        {
            using var bytes = new MemoryStream();
            using var bound = new BinaryWriter(bytes);
            WriteType(bound, constraint);
            bound.Flush();
            bounds.Add(bytes.ToArray());
        }
        writer.Write(bounds.Count);
        foreach (var bound in bounds)
        {
            writer.Write(bound.Length);
            writer.Write(bound);
        }
    }

    static void WriteTypes(BinaryWriter writer, IReadOnlyList<TypeNode> types)
    {
        writer.Write(types?.Count ?? 0);
        if (types != null) foreach (var type in types) WriteType(writer, type);
    }

    static void WriteDimensions(BinaryWriter writer, int[] dimensions)
    {
        writer.Write(dimensions?.Length ?? 0);
        if (dimensions != null) foreach (var dimension in dimensions) writer.Write(dimension);
    }

    static void WriteType(BinaryWriter writer, TypeNode type)
    {
        switch (type)
        {
            case TypeNode.Fqn named:
                writer.Write((byte)1);
                var classifier = named.Classifier;
                writer.Write(classifier != null);
                if (classifier != null)
                {
                    writer.Write(classifier.PackageName);
                    writer.Write(classifier.OwnerPath.Length);
                    foreach (var owner in classifier.OwnerPath) writer.Write(owner);
                    writer.Write(classifier.Name);
                }
                else writer.Write(named.Name);
                var assembly = classifier != null ? named.KotlinAssembly ?? named.DeclarationAssembly : named.DeclarationAssembly;
                writer.Write(assembly != null);
                if (assembly != null) writer.Write(assembly);
                // Relative and exact-local links are scope, not cache flags.
                writer.Write(named.ProducerRelative == true);
                writer.Write(named.LocalDefinition == true);
                WriteTypes(writer, named.Args);
                break;
            case TypeNode.Tv variable:
                writer.Write((byte)2); writer.Write(variable.Scope); writer.Write(variable.I);
                writer.Write(variable.DefinitelyNotNull == true);
                break;
            case TypeNode.Star:
                writer.Write((byte)3);
                break;
            case TypeNode.Projection projection:
                writer.Write((byte)4); writer.Write(projection.Variance); WriteType(writer, projection.Of);
                break;
            case TypeNode.Fn fn:
                writer.Write((byte)5); writer.Write(fn.Suspend); writer.Write(fn.Reflective == true);
                writer.Write(fn.Recv != null);
                if (fn.Recv != null) WriteType(writer, fn.Recv);
                WriteTypes(writer, fn.Ctx); WriteTypes(writer, fn.Params); WriteType(writer, fn.Ret);
                break;
            case TypeNode.Nullable nullable:
                writer.Write((byte)6); WriteType(writer, nullable.Of);
                break;
            case TypeNode.Oblivious oblivious:
                writer.Write((byte)7); WriteType(writer, oblivious.Of);
                break;
            case TypeNode.Array array:
                writer.Write((byte)8); writer.Write(array.Rank); writer.Write(array.SzArray);
                WriteDimensions(writer, array.Sizes); WriteDimensions(writer, array.LowerBounds); WriteType(writer, array.Elem);
                break;
            case TypeNode.ByRef byRef:
                writer.Write((byte)9); WriteType(writer, byRef.Of);
                break;
            case TypeNode.Ptr pointer:
                writer.Write((byte)10); WriteType(writer, pointer.Of);
                break;
            case TypeNode.FnPtr pointer:
                writer.Write((byte)11); writer.Write(pointer.CallingConvention); writer.Write(pointer.GenericArity);
                writer.Write(pointer.RequiredParams); WriteTypes(writer, pointer.Params); WriteType(writer, pointer.Ret);
                break;
            case TypeNode.Mod modifier:
                writer.Write((byte)12); writer.Write(modifier.Req); WriteType(writer, modifier.M); WriteType(writer, modifier.Of);
                break;
            default:
                throw new InvalidOperationException("Unsupported published callable type: " + type?.GetType().Name);
        }
    }
}
