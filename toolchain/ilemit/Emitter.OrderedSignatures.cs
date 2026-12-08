using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using DotKt.Bir;
using DotKt.Cir;

sealed partial class Emitter
{
    sealed record OrderedMethodShape(TypeNode Return, TypeNode[] Parameters);
    readonly Dictionary<MethodBase, OrderedMethodShape> _orderedDeclarations = new();
    readonly List<(MethodBase Declaration, OrderedMethodShape Shape, Func<PEReader, MetadataReader, int> Token)> _orderedOperands = [];

    readonly record struct MethodImplSite(TypeBuilder Owner, MethodInfo Body, MethodInfo Target, TypeNode[] OwnerArguments);
    readonly List<MethodImplSite> _methodImpls = [];
    bool _writeExactMethodImpls;

    void PrepareMethodImpls()
    {
        _writeExactMethodImpls = _methodImpls.Any(site => OrderedOperand(site.Target).Shape != null);
        if (!_writeExactMethodImpls)
            foreach (var site in _methodImpls) site.Owner.DefineMethodOverride(site.Body, site.Target);
    }

    void WriteExactMethodImpls(MetadataBuilder metadata)
    {
        if (!_writeExactMethodImpls) return;
        // A metadata writer owns the whole sorted MethodImpl table, rather
        // than trying to identify or replace rows after the assembly is built.
        var localShapes = _types.Values.SelectMany(type => type.DeclaredMethods)
            .ToDictionary(row => row.Value, row => new OrderedMethodShape(row.Key.Ret, row.Key.Params.Select(p => p.Type).ToArray()));
        var memberRefs = new Dictionary<(EntityHandle Parent, string Name, BlobHandle Signature), MemberReferenceHandle>();
        var declared = new HashSet<(TypeDefinitionHandle, EntityHandle)>();
        foreach (var site in _methodImpls.OrderBy(site => site.Owner.MetadataToken))
        {
            var owner = (TypeDefinitionHandle)MetadataTokens.Handle(site.Owner.MetadataToken);
            var body = (MethodDefinitionHandle)MetadataTokens.Handle(site.Body.MetadataToken);
            var definition = site.Target is SignatureMethod signature ? signature.Declaration : site.Target;
            EntityHandle target;
            if (site.OwnerArguments is not { Length: > 0 } && definition is MethodBuilder)
                target = MetadataTokens.EntityHandle(definition.MetadataToken);
            else if (site.OwnerArguments is not { } arguments)
                target = MetadataTokens.EntityHandle(_mod.GetMethodMetadataToken(site.Target));
            else
            {
                // The selected declaration owns the TypeDef. Only its arguments
                // come from CIR; do not resolve the owner again by its name.
                var parent = TypeToken(definition.DeclaringType);
                if (arguments.Length != 0 && definition.DeclaringType.IsGenericTypeDefinition)
                {
                    var ownerSignature = new BlobBuilder();
                    EncodeConstructedType(metadata, ownerSignature, definition.DeclaringType, arguments);
                    parent = InternSignatureTypeSpec(metadata, ownerSignature);
                }
                if (!_orderedDeclarations.TryGetValue(definition, out var shape)
                    && !(definition is MethodBuilder builder && localShapes.TryGetValue(builder, out shape)))
                {
                    var native = NativeSignatures.ExactMethod(definition);
                    shape = new(native.Return, native.Parameters);
                }
                var blob = metadata.GetOrAddBlob(EncodeSignature(metadata, definition, shape));
                var key = (parent, definition.Name, blob);
                if (!memberRefs.TryGetValue(key, out var member))
                    memberRefs[key] = member = metadata.AddMemberReference(parent, metadata.GetOrAddString(definition.Name), blob);
                target = member;
            }
            if (!declared.Add((owner, target))) throw new InvalidOperationException("ilemit: duplicate MethodImpl declaration");
            metadata.AddMethodImplementation(owner, body, target);
        }
    }

    static bool OrderedSlot(TypeNode type) => type switch {
        TypeNode.Mod { Of: TypeNode.Mod } => true,
        TypeNode.Mod modifier => OrderedSlot(modifier.Of) || OrderedSlot(modifier.M),
        TypeNode.Fqn named => named.Args?.Any(OrderedSlot) == true,
        TypeNode.Tv => false,
        TypeNode.Array array => OrderedSlot(array.Elem),
        TypeNode.ByRef reference => OrderedSlot(reference.Of),
        TypeNode.Ptr pointer => OrderedSlot(pointer.Of),
        TypeNode.Oblivious oblivious => OrderedSlot(oblivious.Of),
        TypeNode.Nullable nullable => OrderedSlot(nullable.Of),
        TypeNode.Fn function => OrderedSlot(function.Ret) || function.DelegateParams.Any(OrderedSlot),
        TypeNode.FnPtr pointer => OrderedSlot(pointer.Ret) || pointer.Params.Any(OrderedSlot),
        _ => false,
    };
    static bool HasOrderedSlots(MemberRefNode reference) => OrderedSlot(reference.ReturnType)
        || (reference.ParameterTypes ?? []).Any(OrderedSlot);

    void RememberOrderedSignature(MethodBase declaration, TypeNode result, TypeNode[] parameters)
    {
        if (OrderedSlot(result) || parameters.Any(OrderedSlot))
            _orderedDeclarations.TryAdd(declaration, new(result, parameters));
    }

    bool RememberOrderedDeclaration(MethodBase declaration, TypeNode result, CirParameter[] parameters)
    {
        if (!OrderedSlot(result) && !parameters.Any(parameter => OrderedSlot(parameter.Type))) return false;
        _orderedDeclarations.Add(declaration, new(result, parameters.Select(parameter => parameter.Type).ToArray()));
        return true;
    }

    (MethodBase Declaration, OrderedMethodShape Shape) OrderedOperand(MethodBase method)
    {
        if (_orderedDeclarations.Count == 0) return default;
        var definition = method switch {
            SignatureMethod signature => signature.Declaration,
            SignatureConstructor signature => signature.Declaration,
            MethodInfo { IsConstructedGenericMethod: true } generic => generic.GetGenericMethodDefinition(),
            _ => method,
        };
        return (definition, _orderedDeclarations.GetValueOrDefault(definition));
    }

    void TrackOrderedInstruction(MethodBase method, ILGenerator il, OpCode opcode, int start)
    {
        if (il.ILOffset == start) return; // suppressed unreachable instruction
        var (definition, shape) = OrderedOperand(method);
        if (shape == null) return;
        var source = il == _il ? _sourceMethod : null;
        _orderedOperands.Add((definition, shape, (pe, metadata) => {
            if (source == null) return method is ConstructorInfo ctor
                ? _mod.GetMethodMetadataToken(ctor) : _mod.GetMethodMetadataToken((MethodInfo)method);
            // The generator has fixed up this exact instruction. Its table
            // token, not a fresh ModuleBuilder request, identifies the use.
            var handle = (MethodDefinitionHandle)MetadataTokens.Handle(source.MetadataToken);
            var bytes = pe.GetMethodBody(metadata.GetMethodDefinition(handle).RelativeVirtualAddress).GetILBytes();
            var value = unchecked((ushort)opcode.Value);
            if (start < 0 || start + opcode.Size + sizeof(int) > bytes.Length
                || bytes[start] != (opcode.Size == 1 ? (byte)value : (byte)(value >> 8))
                || opcode.Size == 2 && bytes[start + 1] != (byte)value)
                throw new InvalidOperationException("ilemit: ordered signature instruction moved after allocation");
            return BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(start + opcode.Size, sizeof(int)));
        }));
    }

    Action<byte[]> PrepareOrderedSignatures(MetadataBuilder metadata)
    {
        var signatures = new OrderedMethodSignatures();
        foreach (var (declaration, shape) in _orderedDeclarations)
            if (declaration is MethodBuilder or ConstructorBuilder)
                signatures.Add(metadata.GetOrAddBlob(EncodeSignature(metadata, declaration, shape)), (_, _) => declaration.MetadataToken);
        foreach (var (declaration, shape, token) in _orderedOperands)
            signatures.Add(metadata.GetOrAddBlob(EncodeSignature(metadata, declaration, shape)), token);
        return signatures.Prepare();
    }

    BlobBuilder EncodeSignature(MetadataBuilder metadata, MethodBase declaration, OrderedMethodShape shape)
    {
        var blob = new BlobBuilder();
        var generic = declaration.IsGenericMethod ? declaration.GetGenericArguments().Length : 0;
        var convention = declaration.CallingConvention;
        var header = (convention & CallingConventions.VarArgs) != 0 ? 0x05 : 0x00;
        if ((convention & CallingConventions.HasThis) != 0) header |= 0x20;
        if ((convention & CallingConventions.ExplicitThis) != 0) header |= 0x40;
        if (generic != 0) header |= 0x10;
        blob.WriteByte((byte)header);
        if (generic != 0) blob.WriteCompressedInteger(generic);
        blob.WriteCompressedInteger(shape.Parameters.Length);
        EncodeType(metadata, blob, shape.Return);
        foreach (var parameter in shape.Parameters) EncodeType(metadata, blob, parameter);
        return blob;
    }

    readonly Dictionary<BlobHandle, TypeSpecificationHandle> _orderedSignatureTypeSpecs = new();

    EntityHandle EncodeModifierToken(MetadataBuilder metadata, TypeNode type)
    {
        if (type is TypeNode.Fqn { Args: null or { Length: 0 } } named)
            return TypeToken(SignatureTypeDefinition(named));
        // An open constructed modifier belongs to the slot's generic frame.
        // Preserve its !n/!!n directly rather than resolving in a caller frame.
        var signature = new BlobBuilder();
        EncodeType(metadata, signature, type);
        return InternSignatureTypeSpec(metadata, signature);
    }

    TypeSpecificationHandle InternSignatureTypeSpec(MetadataBuilder metadata, BlobBuilder signature)
    {
        var handle = metadata.GetOrAddBlob(signature);
        if (!_orderedSignatureTypeSpecs.TryGetValue(handle, out var specification))
            _orderedSignatureTypeSpecs[handle] = specification = metadata.AddTypeSpecification(handle);
        return specification;
    }

    void EncodeType(MetadataBuilder metadata, BlobBuilder blob, TypeNode value)
    {
        Encode(value);
        void Encode(TypeNode type)
        {
            var writer = new SignatureTypeEncoder(blob);
            switch (type)
            {
                case TypeNode.Mod modifier:
                    writer.CustomModifiers().AddModifier(EncodeModifierToken(metadata, modifier.M), !modifier.Req);
                    Encode(modifier.Of);
                    break;
                case TypeNode.Tv { Scope: "type" } variable: writer.GenericTypeParameter(variable.I); break;
                case TypeNode.Tv { Scope: "method" } variable: writer.GenericMethodTypeParameter(variable.I); break;
                case TypeNode.ByRef byRef:
                    blob.WriteByte((byte)SignatureTypeCode.ByReference);
                    Encode(byRef.Of);
                    break;
                case TypeNode.Ptr pointer: writer.Pointer(); Encode(pointer.Of); break;
                case TypeNode.Array { SzArray: true } array: writer.SZArray(); Encode(array.Elem); break;
                case TypeNode.Array array:
                    writer.Array(_ => Encode(array.Elem), shape => shape.Shape(array.Rank, [], []));
                    break;
                case TypeNode.Oblivious oblivious: Encode(oblivious.Of); break;
                case TypeNode.Nullable nullable:
                    if (IsSignatureValueType(nullable.Of)) EncodeNamed(Bcl("System.Nullable`1"), [nullable.Of]);
                    else Encode(nullable.Of);
                    break;
                case TypeNode.Fqn name: EncodeNamed(SignatureTypeDefinition(name), name.Args); break;
                case TypeNode.Fn function:
                    var family = function.Clr ?? throw new InvalidOperationException("ilemit: missing CLR delegate family");
                    var arguments = function.DelegateParams;
                    if (family is "System.Func" or "DotKt.Runtime.CompilerServices.KFunc") arguments = arguments.Append(function.Ret).ToArray();
                    EncodeNamed(DelegateDefinition(family, arguments.Length), arguments);
                    break;
                case TypeNode.FnPtr function:
                    blob.WriteByte((byte)SignatureTypeCode.FunctionPointer);
                    blob.WriteByte((byte)function.CallingConvention);
                    if (function.GenericArity != 0) blob.WriteCompressedInteger(function.GenericArity);
                    blob.WriteCompressedInteger(function.Params.Length);
                    Encode(function.Ret);
                    for (int i = 0; i < function.Params.Length; i++)
                    {
                        if (i == function.RequiredParams) blob.WriteByte((byte)SignatureTypeCode.Sentinel);
                        Encode(function.Params[i]);
                    }
                    break;
                default: throw new NotSupportedException("ilemit: unsupported CLR type in ordered signature");
            }
        }

        void EncodeNamed(Type definition, TypeNode[] arguments)
        {
            if (arguments is { Length: > 0 })
            {
                EncodeConstructedType(metadata, blob, definition, arguments);
                return;
            }
            if (TryPrimitive(definition) is { } primitive) blob.WriteByte((byte)primitive);
            else new SignatureTypeEncoder(blob).Type(TypeToken(definition), IsValueType(definition));
        }
    }

    void EncodeConstructedType(MetadataBuilder metadata, BlobBuilder blob, Type definition, TypeNode[] arguments)
    {
        new SignatureTypeEncoder(blob).GenericInstantiation(TypeToken(definition), arguments.Length, IsValueType(definition));
        foreach (var argument in arguments) EncodeType(metadata, blob, argument);
    }

    EntityHandle TypeToken(Type type) => MetadataTokens.EntityHandle(_mod.GetTypeMetadataToken(type));

    PrimitiveTypeCode? TryPrimitive(Type type)
    {
        var primitive = type.FullName switch {
            "System.Void" => PrimitiveTypeCode.Void, "System.Boolean" => PrimitiveTypeCode.Boolean,
            "System.Char" => PrimitiveTypeCode.Char, "System.SByte" => PrimitiveTypeCode.SByte,
            "System.Byte" => PrimitiveTypeCode.Byte, "System.Int16" => PrimitiveTypeCode.Int16,
            "System.UInt16" => PrimitiveTypeCode.UInt16, "System.Int32" => PrimitiveTypeCode.Int32,
            "System.UInt32" => PrimitiveTypeCode.UInt32, "System.Int64" => PrimitiveTypeCode.Int64,
            "System.UInt64" => PrimitiveTypeCode.UInt64, "System.Single" => PrimitiveTypeCode.Single,
            "System.Double" => PrimitiveTypeCode.Double, "System.String" => PrimitiveTypeCode.String,
            "System.Object" => PrimitiveTypeCode.Object, "System.IntPtr" => PrimitiveTypeCode.IntPtr,
            "System.UIntPtr" => PrimitiveTypeCode.UIntPtr, "System.TypedReference" => PrimitiveTypeCode.TypedReference,
            _ => (PrimitiveTypeCode?)null,
        };
        return primitive.HasValue && type == Bcl(type.FullName) ? primitive : null;
    }
}
