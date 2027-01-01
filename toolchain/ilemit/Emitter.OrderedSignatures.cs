using System.Collections.Immutable;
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
    readonly Dictionary<ConstructorInfo, (MethodBase Declaration, OrderedMethodShape Shape)> _orderedAttributeConstructors = new();
    readonly Dictionary<(Module Module, int Token), TypeNode> _orderedFieldDeclarations = new();
    readonly List<(TypeNode Shape, Func<PEReader, MetadataReader, int> Token)> _orderedFieldOperands = [];

    readonly record struct MethodImplSite(TypeBuilder Owner, MethodInfo Body, MethodInfo Target, MethodInfo Definition, TypeNode[] OwnerArguments);
    readonly List<MethodImplSite> _methodImpls = [];
    bool _writeExactMethodImpls;

    void PrepareMethodImpls()
    {
        _writeExactMethodImpls = _methodImpls.Any(site => _orderedDeclarations.ContainsKey(site.Definition)
            && (site.Definition is not MethodBuilder || site.OwnerArguments is { Length: > 0 }));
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
            var definition = site.Definition;
            EntityHandle target;
            if (site.OwnerArguments is not { Length: > 0 } && definition is MethodBuilder)
                target = MetadataTokens.EntityHandle(definition.MetadataToken);
            else if (site.OwnerArguments is not { } arguments || definition is not MethodBuilder && !_orderedDeclarations.ContainsKey(definition))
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
                var shape = _orderedDeclarations.GetValueOrDefault(definition) ?? localShapes[(MethodBuilder)definition];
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

    // Persisted reflection can state one modifier on the outermost slot.
    // Modifier order, interior modifiers and ArrayShape need exact encoding.
    static bool OrderedSlot(TypeNode type) => NeedsExactSlot(type, outermost: true);
    static bool InteriorSlot(TypeNode type) => NeedsExactSlot(type, outermost: false);
    static bool NeedsExactSlot(TypeNode type, bool outermost) => type switch {
        TypeNode.Mod modifier => !outermost || InteriorSlot(modifier.Of) || InteriorSlot(modifier.M),
        TypeNode.Fqn named => named.Args?.Any(InteriorSlot) == true,
        TypeNode.Array array => array.Sizes is not null || InteriorSlot(array.Elem),
        TypeNode.ByRef reference => InteriorSlot(reference.Of),
        TypeNode.Ptr pointer => InteriorSlot(pointer.Of),
        TypeNode.Oblivious oblivious => NeedsExactSlot(oblivious.Of, outermost),
        TypeNode.Nullable nullable => InteriorSlot(nullable.Of),
        TypeNode.FnPtr pointer => InteriorSlot(pointer.Ret) || pointer.Params.Any(InteriorSlot),
        _ => false,
    };
    static bool HasOrderedSlots(MemberRefNode reference) => OrderedSlot(reference.ReturnType)
        || (reference.ParameterTypes ?? []).Any(OrderedSlot);

    bool RememberOrderedDeclaration(MethodBase declaration, TypeNode result, CirParameter[] parameters)
    {
        if (!OrderedSlot(result) && !parameters.Any(parameter => OrderedSlot(parameter.Type))) return false;
        _orderedDeclarations.Add(declaration, new(result, parameters.Select(parameter => parameter.Type).ToArray()));
        return true;
    }

    void RecordMethodSignature(MethodBuilder declaration, CirMethod method, DeclaredSignatureSlot result, DeclaredSignatureSlot[] parameters)
    {
        // An open MethodBuilder keeps its declaration types even when the
        // operand has an applied TypeSpec. AnchorMethod needs the declared
        // slots to supply the substituted stack view without changing the
        // open signature encoded in the MemberRef.
        if (RememberOrderedDeclaration(declaration, method.Ret, method.Params) || declaration.DeclaringType.IsGenericType
            || result.HasModifiers || parameters.Any(slot => slot.HasModifiers))
            _declaredMethodSignatures[declaration] = new(result, parameters);
    }

    void RecordConstructorSignature(ConstructorBuilder declaration, CirConstructor constructor, DeclaredSignatureSlot[] parameters)
    {
        if (RememberOrderedDeclaration(declaration, new TypeNode.Fqn("void"), constructor.Params) || parameters.Any(slot => slot.HasModifiers))
            _declaredConstructorSignatures[declaration] = parameters;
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

    ConstructorInfo OrderedAttributeConstructor(ConstructorInfo constructor)
    {
        if (constructor is ConstructorBuilder) return constructor; // the local MethodDef already owns its signature
        var target = PersistableConstructor(constructor);
        var selected = OrderedOperand(target);
        if (selected.Shape == null) return constructor;
        _orderedAttributeConstructors.TryAdd(target, selected);
        return target;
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
            return InstructionToken(source, opcode, start, pe, metadata);
        }));
    }

    void EmitFieldInstruction(ILGenerator il, OpCode opcode, FieldInfo target)
    {
        var start = il.ILOffset;
        il.Emit(opcode, target);
        TrackDefinitionUse(target, il, opcode, start);
        if (_orderedFieldDeclarations.Count == 0 || il.ILOffset == start || target is not SignatureField view) return;
        var definition = FieldDeclaration(view.Declaration);
        if (!_orderedFieldDeclarations.TryGetValue((definition.Module, definition.MetadataToken), out var shape)) return;
        var source = il == _il ? _sourceMethod : null;
        if (source == null) throw new InvalidOperationException("ilemit: no body owns the selected field operand");
        _orderedFieldOperands.Add((shape, (pe, metadata) => InstructionToken(source, opcode, start, pe, metadata)));
    }

    static int InstructionToken(MethodBase source, OpCode opcode, int start, PEReader pe, MetadataReader metadata)
    {
        // Read the token PAB fixed up on the selected instruction.
        var handle = (MethodDefinitionHandle)MetadataTokens.Handle(source.MetadataToken);
        var reader = pe.GetMethodBody(metadata.GetMethodDefinition(handle).RelativeVirtualAddress).GetILReader();
        var value = unchecked((ushort)opcode.Value);
        if (start < 0 || start + opcode.Size + sizeof(int) > reader.Length)
            throw new InvalidOperationException("ilemit: ordered signature instruction moved after allocation");
        reader.Offset = start;
        if (reader.ReadByte() != (opcode.Size == 1 ? (byte)value : (byte)(value >> 8))
            || opcode.Size == 2 && reader.ReadByte() != (byte)value)
            throw new InvalidOperationException("ilemit: ordered signature instruction moved after allocation");
        return reader.ReadInt32();
    }

    Action<byte[]> PrepareOrderedSignatures(MetadataBuilder metadata)
    {
        var signatures = new OrderedSignatureBlobs();
        foreach (var (declaration, shape) in _orderedDeclarations)
            if (declaration is MethodBuilder or ConstructorBuilder)
                signatures.Add(metadata.GetOrAddBlob(EncodeSignature(metadata, declaration, shape)), (_, _) => declaration.MetadataToken);
        foreach (var (declaration, shape, token) in _orderedOperands)
            signatures.Add(metadata.GetOrAddBlob(EncodeSignature(metadata, declaration, shape)), token);
        foreach (var (shape, token) in _orderedFieldOperands)
        {
            var field = new BlobBuilder();
            field.WriteByte((byte)SignatureKind.Field);
            EncodeType(metadata, field, shape, ExternalSignatureTypeDefinition);
            signatures.Add(metadata.GetOrAddBlob(field), token);
        }
        foreach (var (constructor, (declaration, shape)) in _orderedAttributeConstructors)
        {
            // PAB has already written the CustomAttribute rows using this
            // constructor operand. Get its handle before serializing the PE.
            var token = _mod.GetMethodMetadataToken(constructor);
            signatures.Add(metadata.GetOrAddBlob(EncodeSignature(metadata, declaration, shape)), (_, _) => token);
        }
        return signatures.Prepare();
    }

    BlobBuilder EncodeSignature(MetadataBuilder metadata, MethodBase declaration, OrderedMethodShape shape)
        => EncodeSignature(metadata, declaration.IsGenericMethod ? declaration.GetGenericArguments().Length : 0,
            declaration.CallingConvention, declaration.IsStatic, shape, declaration is MethodBuilder or ConstructorBuilder
                ? SignatureTypeDefinition : ExternalSignatureTypeDefinition);

    BlobBuilder EncodeSignature(MetadataBuilder metadata, int generic, CallingConventions convention, bool isStatic,
        OrderedMethodShape shape, Func<TypeNode.Fqn, Type> resolve)
    {
        var blob = new BlobBuilder();
        var header = (convention & CallingConventions.VarArgs) != 0 ? 0x05 : 0x00;
        // ConstructorBuilder exposes the caller-supplied convention, which
        // need not include HasThis even though the MethodDef is an instance slot.
        if (!isStatic) header |= 0x20;
        if ((convention & CallingConventions.ExplicitThis) != 0) header |= 0x40;
        if (generic != 0) header |= 0x10;
        blob.WriteByte((byte)header);
        if (generic != 0) blob.WriteCompressedInteger(generic);
        blob.WriteCompressedInteger(shape.Parameters.Length);
        EncodeType(metadata, blob, shape.Return, resolve);
        foreach (var parameter in shape.Parameters) EncodeType(metadata, blob, parameter, resolve);
        return blob;
    }

    readonly Dictionary<BlobHandle, TypeSpecificationHandle> _orderedSignatureTypeSpecs = new();

    EntityHandle EncodeModifierToken(MetadataBuilder metadata, TypeNode type, Func<TypeNode.Fqn, Type> resolve)
    {
        if (type is TypeNode.Fqn { Args: null or { Length: 0 } } named)
            return TypeToken(resolve(named));
        // An open constructed modifier belongs to the slot's generic frame.
        // Preserve its !n/!!n directly rather than resolving in a caller frame.
        var signature = new BlobBuilder();
        EncodeType(metadata, signature, type, resolve);
        return InternSignatureTypeSpec(metadata, signature);
    }

    TypeSpecificationHandle InternSignatureTypeSpec(MetadataBuilder metadata, BlobBuilder signature)
    {
        var handle = metadata.GetOrAddBlob(signature);
        if (!_orderedSignatureTypeSpecs.TryGetValue(handle, out var specification))
            _orderedSignatureTypeSpecs[handle] = specification = metadata.AddTypeSpecification(handle);
        return specification;
    }

    void EncodeType(MetadataBuilder metadata, BlobBuilder blob, TypeNode value, Func<TypeNode.Fqn, Type> resolve)
    {
        Encode(value);
        void Encode(TypeNode type)
        {
            var writer = new SignatureTypeEncoder(blob);
            switch (type)
            {
                case TypeNode.Mod modifier:
                    writer.CustomModifiers().AddModifier(EncodeModifierToken(metadata, modifier.M, resolve), !modifier.Req);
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
                    writer.Array(_ => Encode(array.Elem), shape => shape.Shape(array.Rank,
                        array.Sizes?.ToImmutableArray() ?? [], array.LowerBounds?.ToImmutableArray() ?? []));
                    break;
                case TypeNode.Oblivious oblivious: Encode(oblivious.Of); break;
                case TypeNode.Nullable nullable:
                    if (nullable.Of is TypeNode.Fqn named ? IsValueType(resolve(named)) : IsSignatureValueType(nullable.Of))
                        EncodeNamed(Bcl("System.Nullable`1"), [nullable.Of]);
                    else Encode(nullable.Of);
                    break;
                case TypeNode.Fqn name: EncodeNamed(resolve(name), name.Args); break;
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
                EncodeConstructedType(metadata, blob, definition, arguments, resolve);
                return;
            }
            if (TryPrimitive(definition) is { } primitive) blob.WriteByte((byte)primitive);
            else new SignatureTypeEncoder(blob).Type(TypeToken(definition), IsValueType(definition));
        }
    }

    void EncodeConstructedType(MetadataBuilder metadata, BlobBuilder blob, Type definition, TypeNode[] arguments,
        Func<TypeNode.Fqn, Type> resolve = null)
    {
        new SignatureTypeEncoder(blob).GenericInstantiation(TypeToken(definition), arguments.Length, IsValueType(definition));
        resolve ??= SignatureTypeDefinition;
        foreach (var argument in arguments) EncodeType(metadata, blob, argument, resolve);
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
