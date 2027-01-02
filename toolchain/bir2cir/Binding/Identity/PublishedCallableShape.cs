using System.Security.Cryptography;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

// Names a role of an already selected callable. This is not a lookup key:
// callers supply the preserved semantic signature, not its lowered slots.
internal sealed record PublishedCallableShape(string Name, IReadOnlyList<BirTypeParameter> Binders,
    IReadOnlyList<PublishedCallableShape.Input> Parameters, TypeNode Result, int ResultContexts, bool Suspend,
    PublishedCallableShape.CallableKind Kind, string ExplicitName)
{
    static readonly Comparer<byte[]> BoundOrder = Comparer<byte[]>.Create(
        static (left, right) => left.AsSpan().SequenceCompareTo(right));

    internal readonly record struct Input(TypeNode Type, byte Role, int FunctionContexts);
    internal enum CallableKind : byte
    {
        Method = 1, Getter = 2, Setter = 3, Constructor = 4,
        FieldRead = 5, FieldWrite = 6, GeneratedMethod = 7,
    }

    static Input Parameter(BirParameter parameter, TypeNode type)
    {
        var mods = parameter.Mods.OrDefault();
        byte role = mods?.ExtensionReceiver.OrDefault() == true ? (byte)1 :
            mods?.Context.OrDefault() == true ? (byte)2 : (byte)0;
        return new(type, role, parameter.CtxFnType.OrDefault());
    }

    internal static PublishedCallableShape Method(BirFunctionDeclaration method) =>
        Method(method, static parameter => BirGraphValue.CopyType(parameter.Type.Value),
            BirGraphValue.CopyType(method.Ret.Value), generated: false);

    internal static PublishedCallableShape GeneratedMethod(BirFunctionDeclaration method) =>
        Method(method, FunctionSignatureIdentity.SignatureType, method.Ret.Value, generated: true);

    static PublishedCallableShape Method(BirFunctionDeclaration method, Func<BirParameter, TypeNode> parameterType,
        TypeNode result, bool generated)
    {
        var property = KotlinPropertyAccessors.TryIdentity(method, out var propertyName, out var role);
        var kind = !property ? generated ? CallableKind.GeneratedMethod : CallableKind.Method
            : method.LocalMethodDefinition?.ProjectedField != null ? role == "get" ? CallableKind.FieldRead : CallableKind.FieldWrite
            : role == "get" ? CallableKind.Getter : CallableKind.Setter;
        return new(property ? propertyName : method.Name.Value,
            method.TypeParams.OrEmpty().Select(row => (BirTypeParameter)row.DeepClone()).ToArray(),
            method.Params.OrEmpty().Select(parameter => Parameter(parameter, parameterType(parameter))).ToArray(),
            result, method.RetCtxFnType.OrDefault(), method.Mods.OrDefault()?.Suspend.OrDefault() == true,
            kind, method.ExplicitClrName.OrDefault());
    }

    internal string LinkageStem => Kind switch {
        CallableKind.Getter => KotlinPropertyAccessors.PhysicalName(Name, "get"),
        CallableKind.Setter => KotlinPropertyAccessors.PhysicalName(Name, "set"),
        CallableKind.FieldRead => Name + "$field$get", CallableKind.FieldWrite => Name + "$field$set",
        _ => Name,
    };

    // The carrier signature does not distinguish ordinary operands from
    // extension receivers or context parameters. Reserve their source roles
    // at first publication, like accessors and bounds-only overloads.
    internal bool NeedsOwnSlot => Kind is CallableKind.Getter or CallableKind.Setter || Parameters.Any(parameter => parameter.Role != 0)
        || Binders.Any(binder =>
        binder.Constraints.OrEmpty().Length != 0 || binder.SpecialConstraints.OrEmpty().Length != 0
        || binder.ErasedInnerConstraints.OrEmpty().Length != 0);

    internal static PublishedCallableShape Constructor(BirConstructor constructor) =>
        new(".ctor", [], constructor.Params.Value.Where(p => !p.Outer.OrDefault())
            .Select(p => Parameter(p, BirGraphValue.CopyType(p.Type.Value))).ToArray(),
            new TypeNode.Fqn("kotlin.Unit"), 0, false, CallableKind.Constructor, null);

    internal string Suffix(string role, string declaringType)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write("dotkt-published-callable");
        writer.Write((byte)1);
        writer.Write(role);
        writer.Write(declaringType);
        WriteShape(writer);
        writer.Flush();
        return Convert.ToHexString(SHA256.HashData(bytes.GetBuffer().AsSpan(0, (int)bytes.Length)).AsSpan(0, 16));
    }

    void WriteShape(BinaryWriter writer)
    {
        writer.Write((byte)Kind);
        writer.Write(Name);
        // The V1 slot grammar reserves this byte. The implementation selected
        // by a version forwarder is not part of the published slot identity.
        writer.Write(false);
        WriteOptional(writer, ExplicitName);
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
    }

    static void WriteOptional(BinaryWriter writer, string value)
    {
        writer.Write(value != null);
        if (value != null) writer.Write(value);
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

    // Signature markers are external CLR references too. Use the same scoped
    // type grammar as the callable, never a BIR serializer or display string.
    internal static string SignatureTypeKey(TypeNode type)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write("dotkt-signature-type");
        writer.Write((byte)1);
        WriteType(writer, type);
        writer.Flush();
        return Convert.ToHexString(SHA256.HashData(bytes.GetBuffer().AsSpan(0, (int)bytes.Length)));
    }

    // This identifies the property slot, not any accessor that currently fills it.
    internal static string ExtensionIndexerKey(TypeNode receiver, IReadOnlyList<TypeNode> indexes,
        IReadOnlyList<BirTypeParameter> binders)
    {
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write("dotkt-extension-indexer");
        writer.Write((byte)1);
        writer.Write(binders.Count);
        foreach (var binder in binders) WriteBinder(writer, binder);
        WriteType(writer, receiver);
        WriteTypes(writer, indexes);
        writer.Flush();
        return Convert.ToHexString(SHA256.HashData(bytes.GetBuffer().AsSpan(0, (int)bytes.Length)).AsSpan(0, 16));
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
                WriteOptional(writer, assembly);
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
                WriteOptional(writer, fn.Clr);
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

// Capture naming facts before representation passes can change any bound, type,
// accessor name, or calling convention. Build-local identities connect the
// selected rows to these facts; they are not part of the published grammar.
internal sealed class PublishedCallableShapes
{
    readonly Dictionary<string, PublishedCallableShape> declarations = new(StringComparer.Ordinal);
    readonly Dictionary<MethodDefinitionIdentity, PublishedCallableShape> inherited = new();

    internal void Capture(IEnumerable<BirFileDeclaration> roots)
    {
        void Method(BirFunctionDeclaration method)
        {
            if (method.DeclarationId.OrDefault() is { } id)
                declarations[id] = PublishedCallableShape.Method(method);
            else if (method.FakeOverride.OrDefault())
                inherited.Add(RuntimeMethodDefinitions.IdentityOf(method), PublishedCallableShape.Method(method));
        }
        foreach (var root in roots)
        {
            foreach (var method in root.Methods.OrEmpty()) Method(method);
            foreach (var owner in root.Types.OrEmpty())
            {
                foreach (var method in owner.Methods.OrEmpty()) Method(method);
                if (owner.Mods.OrDefault()?.Inner.OrDefault() == true)
                    foreach (var constructor in owner.Ctors.OrEmpty())
                        if (constructor.DeclarationId.OrDefault() is { } id)
                            declarations[id] = PublishedCallableShape.Constructor(constructor);
            }
        }
    }

    internal PublishedCallableShape Method(BirFunctionDeclaration method)
    {
        if (FindMethod(method) is { } captured) return captured;
        if (method.VersionOverload.HasValue || method.FakeOverride.OrDefault()
            || method.DeclarationSourceName.HasValue && !method.Generated.OrDefault())
            throw new InvalidOperationException($"Callable '{method.Name.OrDefault()}' has no captured source shape");
        // A lowering-born member has no Kotlin overload. Name its own role,
        // not one obtained by finding a similar authored declaration.
        return PublishedCallableShape.GeneratedMethod(method);
    }

    internal PublishedCallableShape FindMethod(BirFunctionDeclaration method)
    {
        if (method.DeclarationId.OrDefault() is { } id && declarations.TryGetValue(id, out var authored)) return authored;
        return method.LocalMethodDefinition is { } identity ? inherited.GetValueOrDefault(identity) : null;
    }

    internal PublishedCallableShape Constructor(BirConstructor constructor, string owner)
    {
        var id = constructor.DeclarationId.OrDefault()
            ?? throw new InvalidOperationException($"Inner constructor '{owner}' has no declaration identity");
        return declarations.TryGetValue(id, out var shape) ? shape
            : throw new InvalidOperationException($"Inner constructor '{owner}' has no captured source shape");
    }
}
