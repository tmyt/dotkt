using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace DotKt.Build;

internal static class BodyEdits
{
    internal static Dictionary<MethodDefinitionHandle, Func<MetadataBuilder, byte[]>> Compare(
        ModuleSnapshot previous, ModuleSnapshot candidate, EditCorrespondence match, bool rebuiltConsumer)
    {
        var authorized = rebuiltConsumer ? candidate.Origins.BodyOwners.Values
            .Where(o => o.Kind == BirDefinitionOriginKind.Declaration && o.Role != "constructor" &&
                previous.Origins.Definitions.ContainsKey(o))
            .Select(o => candidate.Origins.Definitions[o]).ToHashSet() : null;
        var result = new Dictionary<MethodDefinitionHandle, Func<MetadataBuilder, byte[]>>();
        var edits = LiteralEdits.Collect(previous.Origins, candidate.Origins, match);
        var pendingUses = match.ReboundUses.ToLookup(use => use.Body);
        var provedUses = new HashSet<EditDefinitionUse>();
        VerifyEscapedPaths();
        foreach (var handle in candidate.Reader.MethodDefinitions)
        {
            int token = MetadataTokens.GetToken(handle);
            bool added = candidate.Definitions.IsNew(handle);
            bool selected = added || match.ChangedCandidateMethods.Contains(token);
            if (selected && !candidate.Definitions.IsSelected(handle))
                throw new UnsupportedEdit("No corresponding edited implementation.");
            int oldRva = added ? 0 : previous.Reader.GetMethodDefinition(
                (MethodDefinitionHandle)candidate.Definitions.Previous(handle)).RelativeVirtualAddress;
            int newRva = candidate.Reader.GetMethodDefinition(handle).RelativeVirtualAddress;
            if (selected) RequireRuntimeSupport();
            void RequireRuntimeSupport()
            {
                var method = candidate.Reader.GetMethodDefinition(handle);
                // Installing the initial body on a new type is not an update
                // to an existing generic implementation.
                var owner = method.GetDeclaringType();
                if (method.GetGenericParameters().Count != 0 ||
                    (!candidate.Definitions.IsNew(owner) && candidate.Reader.GetTypeDefinition(owner).GetGenericParameters().Count != 0))
                    throw new UnsupportedEdit("Generic method updates require additional runtime capabilities.");
            }
            if (!added && oldRva == 0 && newRva == 0) continue;
            if ((!added && oldRva == 0) || newRva == 0) throw Changed(token);
            var oldBody = added ? null : previous.PE.GetMethodBody(oldRva);
            var newBody = candidate.PE.GetMethodBody(newRva);
            bool replacement = added || match.ReplacementMethods.Contains(token);
            if (!replacement && (oldBody!.MaxStack != newBody.MaxStack ||
                previous.References.Translate(oldBody.LocalSignature) != candidate.References.Translate(newBody.LocalSignature) ||
                oldBody.LocalVariablesInitialized != newBody.LocalVariablesInitialized) &&
                !EquivalentHeaderTransition(previous, oldRva, oldBody, candidate, newRva, newBody)) throw Changed(token);
            var (after, newPositions) = Instructions(newBody, candidate.Reader);
            foreach (var op in after)
            {
                if (!op.IsHandle || op.Operation == OpCodes.Ldstr.Value ||
                    !match.FreshCallbackMembers.Contains((int)op.Value)) continue;
                var use = DefinitionUse(token, op);
                if (!replacement || !pendingUses[token].Contains(use))
                    throw new UnsupportedEdit($"An unproved creator uses a fresh callback definition in method 0x{token:x8}.");
                provedUses.Add(use);
            }
            if (replacement)
            {
                CheckOperands();
                result.Add(handle, Encode);
                continue;
            }
            var (before, oldPositions) = Instructions(oldBody!, previous.Reader);
            void CheckOperands()
            {
                candidate.References.RequireOperand(newBody.LocalSignature);
                foreach (var region in newBody.ExceptionRegions)
                    if (region.Kind == ExceptionRegionKind.Catch)
                        candidate.References.RequireOperand(region.CatchType);
                foreach (var op in after)
                {
                    if (op.IsHandle && op.Operation != OpCodes.Ldstr.Value)
                        candidate.References.RequireOperand(MetadataTokens.EntityHandle((int)op.Value));
                }
            }
            if (before.Count != after.Count ||
                !SameExceptionRegions(oldBody!.ExceptionRegions, oldPositions, previous.References,
                    newBody.ExceptionRegions, newPositions, candidate.References)) throw Changed(token);
            bool changed = false;
            for (int i = 0; i < before.Count; i++)
            {
                var x = before[i];
                var y = after[i];
                if (x.Operation != y.Operation) throw Changed(token);
                bool literal = selected && edits.Consume(token, x.Operation, x.Offset, y.Offset);
                if (x.IsHandle && x.Operation != OpCodes.Ldstr.Value ?
                    previous.References.Token((int)x.Value) == candidate.References.Token((int)y.Value) :
                    Equals(x.Value, y.Value)) continue;
                if (!literal)
                {
                    if (authorized?.Contains(token) != true || !candidate.Definitions.IsSelected(handle) ||
                        !LiteralEdits.IsConstant(x.Operation)) throw Changed(token);
                    RequireRuntimeSupport();
                }
                changed = true;
            }
            if (!changed) continue;
            if (rebuiltConsumer) CheckOperands();
            result.Add(handle, Encode);
            byte[] Encode(MetadataBuilder metadata)
            {
                // Use the complete candidate body, including its new size, branch
                // encodings and alignment. Never insert bytes into the loaded IL.
                var bytes = candidate.PE.GetSectionData(newRva).GetContent(0, newBody.Size).ToArray();
                int header = (bytes[0] & 3) == 2 ? 1 : (bytes[1] >> 4) * 4;
                if (!newBody.LocalSignature.IsNil)
                    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), MetadataTokens.GetToken(
                        candidate.References.Translate(newBody.LocalSignature)));
                for (int i = 0; i < after.Count; i++)
                {
                    var operand = after[i];
                    if (!operand.IsHandle) continue;
                    int mapped = operand.Operation == OpCodes.Ldstr.Value
                        ? MetadataTokens.GetToken(metadata.GetOrAddUserString((string)operand.Value))
                        : candidate.References.Token((int)operand.Value);
                    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(header + operand.Offset), mapped);
                }
                if (candidate.StateVersions.TryGetValue(token, out var state))
                {
                    var load = after.Single(op => op.Offset == state.Offset + 1);
                    if (load.Operation != OpCodes.Ldc_I4.Value)
                        throw new UnsupportedEdit("The scoped state version requires a full-width integer load.");
                    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(header + load.Offset), state.Epoch);
                }
                RelocateCatches(bytes, header, newBody, candidate.References);
                return bytes;
            }
        }
        if (provedUses.Count != match.ReboundUses.Length)
            throw new UnsupportedEdit("An emitted creator does not bind the selected fresh callback definition.");
        if (result.Keys.Any(h => match.ProtectedCallbackBodies.Contains(MetadataTokens.GetToken(h))))
            throw new UnsupportedEdit("An update would replace code still reachable from an escaped creator.");
        edits.Complete();
        return result;

        void VerifyEscapedPaths()
        {
            if (match.PreviousEscapedBodies.Count == 0) return;
            var oldMembers = previous.Origins.Definitions.Where(p => p.Key.Kind is
                    BirDefinitionOriginKind.ClosureInvoke or BirDefinitionOriginKind.ClosureField or
                    BirDefinitionOriginKind.ClosureConstructor or BirDefinitionOriginKind.LocalFunction ||
                    p.Key.Role is "lifted" or "cache-field" or "cache-getter" or "callable-reference")
                .Select(p => p.Value).Concat(match.PreviousEscapedBodies).ToHashSet();
            var oldUses = previous.Origins.DefinitionUses.Where(u => match.PreviousEscapedBodies.Contains(u.Body)).ToHashSet();
            foreach (int token in match.PreviousEscapedBodies)
            {
                int rva = previous.Reader.GetMethodDefinition((MethodDefinitionHandle)MetadataTokens.EntityHandle(token))
                    .RelativeVirtualAddress;
                if (rva == 0) throw new UnsupportedEdit("The old callback has no implemented body.");
                var (instructions, _) = Instructions(previous.PE.GetMethodBody(rva), previous.Reader);
                foreach (var op in instructions)
                    if (op.IsHandle && op.Operation != OpCodes.Ldstr.Value && oldMembers.Contains((int)op.Value) &&
                        !oldUses.Contains(DefinitionUse(token, op)))
                        throw new UnsupportedEdit($"An old callback uses an unproved definition in method 0x{token:x8}.");
            }
        }
    }

    static EditDefinitionUse DefinitionUse(int body, Instruction op) =>
        new(body, (int)op.Value, op.Operation, op.Offset - (op.Operation < 0 ? 2 : 1));

    // The last clause word is a type token only for a catch. All other
    // offsets, filter clauses and lengths already belong to the new body.
    static void RelocateCatches(byte[] bytes, int header, MethodBodyBlock body, ReferenceMap references)
    {
        if (body.ExceptionRegions.IsEmpty) return;
        int start = (header + body.GetILContent().Length + 3) & ~3;
        bool fat = (bytes[start] & 0x40) != 0;
        if ((bytes[start] & 0xbf) != 1)
            throw new UnsupportedEdit("Expected one exception table.");
        int width = fat ? 24 : 12;
        for (int i = 0; i < body.ExceptionRegions.Length; i++)
        {
            var region = body.ExceptionRegions[i];
            if (region.Kind == ExceptionRegionKind.Catch)
                BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(start + (i + 1) * width),
                    MetadataTokens.GetToken(references.Translate(region.CatchType)));
        }
    }

    static UnsupportedEdit Changed(int token) => new($"Unsupported body change at method 0x{token:x8}.");

    static bool EquivalentHeaderTransition(ModuleSnapshot previous, int oldRva, MethodBodyBlock before,
        ModuleSnapshot candidate, int newRva, MethodBodyBlock after)
    {
        static bool Tiny(PEReader pe, int rva) => (pe.GetSectionData(rva).GetReader().ReadByte() & 3) == 2;
        bool oldTiny = Tiny(previous.PE, oldRva);
        bool newTiny = Tiny(candidate.PE, newRva);
        if (oldTiny == newTiny) return false;

        // A tiny body has an implicit stack capacity of eight and no locals.
        // InitLocals has no effect for a fat body with no effective local slots.
        var (fatBody, metadata) = oldTiny ? (after, candidate.Reader) : (before, previous.Reader);
        if (fatBody.MaxStack > 8) return false;
        if (fatBody.LocalSignature.IsNil) return true;
        var signature = metadata.GetBlobReader(metadata.GetStandaloneSignature(fatBody.LocalSignature).Signature);
        return signature.ReadSignatureHeader().Kind == SignatureKind.LocalVariables &&
            signature.ReadCompressedInteger() == 0 && signature.RemainingBytes == 0;
    }

    static bool SameExceptionRegions(ImmutableArray<ExceptionRegion> before, Dictionary<int, int> oldPositions, ReferenceMap oldRefs,
        ImmutableArray<ExceptionRegion> after, Dictionary<int, int> newPositions, ReferenceMap newRefs)
    {
        bool SameBoundary(int x, int y) =>
            oldPositions.TryGetValue(x, out int left) && newPositions.TryGetValue(y, out int right) && left == right;
        if (before.Length != after.Length) return false;
        for (int i = 0; i < before.Length; i++)
        {
            var x = before[i];
            var y = after[i];
            if (x.Kind != y.Kind || (x.Kind == ExceptionRegionKind.Catch && oldRefs.Translate(x.CatchType) != newRefs.Translate(y.CatchType)) ||
                (x.Kind == ExceptionRegionKind.Filter && !SameBoundary(x.FilterOffset, y.FilterOffset)) ||
                !SameBoundary(x.TryOffset, y.TryOffset) ||
                !SameBoundary(checked(x.TryOffset + x.TryLength), checked(y.TryOffset + y.TryLength)) ||
                !SameBoundary(x.HandlerOffset, y.HandlerOffset) ||
                !SameBoundary(checked(x.HandlerOffset + x.HandlerLength), checked(y.HandlerOffset + y.HandlerLength))) return false;
        }
        return true;
    }

    readonly record struct Instruction(short Operation, int Offset, object Value, bool IsHandle);

    static readonly Dictionary<short, OperandType> Encodings = typeof(OpCodes).GetFields()
        .Select(f => (OpCode)f.GetValue(null)!).ToDictionary(op => op.Value, op => op.OperandType);

    static (List<Instruction> Items, Dictionary<int, int> Positions) Instructions(MethodBodyBlock body, MetadataReader metadata)
    {
        var il = body.GetILReader();
        var result = new List<Instruction>();
        var positions = new Dictionary<int, int>();
        var branches = new List<(int Index, int[] Targets)>();
        while (il.RemainingBytes != 0)
        {
            positions.Add(il.Offset, result.Count);
            short op = il.ReadByte();
            if (op == 0xfe) op = unchecked((short)(0xfe00 | il.ReadByte()));
            var encoding = Encodings[op];
            int start = il.Offset;
            if (op >= OpCodes.Ldc_I4_M1.Value && op <= OpCodes.Ldc_I4_8.Value)
            {
                result.Add(new(OpCodes.Ldc_I4.Value, start, op - OpCodes.Ldc_I4_0.Value, false));
                continue;
            }

            if (encoding is OperandType.InlineSwitch or OperandType.InlineBrTarget or OperandType.ShortInlineBrTarget)
            {
                var targets = new int[encoding == OperandType.InlineSwitch ? il.ReadInt32() : 1];
                for (int i = 0; i < targets.Length; i++)
                    targets[i] = encoding == OperandType.ShortInlineBrTarget ? il.ReadSByte() : il.ReadInt32();
                for (int i = 0; i < targets.Length; i++) targets[i] += il.Offset;
                branches.Add((result.Count, targets));
                result.Add(new(op, start, 0, false));
                continue;
            }

            object value = encoding switch
            {
                OperandType.InlineNone => 0,
                OperandType.InlineString => metadata.GetUserString(MetadataTokens.UserStringHandle(il.ReadInt32() & 0xffffff)),
                OperandType.ShortInlineI => (int)il.ReadSByte(),
                OperandType.ShortInlineVar => (int)il.ReadByte(),
                OperandType.InlineVar => (int)il.ReadUInt16(),
                OperandType.InlineI8 or OperandType.InlineR => il.ReadInt64(),
                _ => il.ReadInt32(),
            };
            if (op == OpCodes.Ldc_I4_S.Value) op = OpCodes.Ldc_I4.Value;
            result.Add(new(op, start, value, encoding is OperandType.InlineString or OperandType.InlineMethod
                or OperandType.InlineTok or OperandType.InlineField or OperandType.InlineType or OperandType.InlineSig));
        }
        // Branch displacement is relative to the end of the instruction. Compare
        // destinations, not bytes, when an earlier numeric literal changed width.
        foreach (var (index, targets) in branches)
            result[index] = result[index] with { Value = string.Join(',', targets.Select(t => positions[t])) };
        // Exception ranges may end at the end of the IL, where a branch cannot target an instruction.
        positions.Add(il.Offset, result.Count);
        return (result, positions);
    }
}
