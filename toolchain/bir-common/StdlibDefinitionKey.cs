using System;
using System.Reflection.Metadata;
using System.Security.Cryptography;
using System.Text;

namespace DotKt.Bir;

// A key names one compiler-selected definition independently of the image's row allocation.
internal readonly record struct StdlibDefinitionKey(Guid First, Guid Last)
{
    internal const int Size = 32;

    internal static StdlibDefinitionKey FromBytes(ReadOnlySpan<byte> bytes) =>
        new(new Guid(bytes[..16]), new Guid(bytes[16..]));

    internal void WriteBytes(Span<byte> bytes)
    {
        First.TryWriteBytes(bytes[..16]);
        Last.TryWriteBytes(bytes[16..]);
    }

    internal string TokenText()
    {
        Span<byte> digest = stackalloc byte[Size];
        WriteBytes(digest);
        return Convert.ToHexString(digest);
    }

    // V1 uses the ECMA-335 table number, not a compiler enum ordinal.
    // A source-owned literal and an imported operand use exactly the same key.
    internal static StdlibDefinitionKey ForMember(HandleKind kind, string key)
    {
        var bytes = new byte[1 + Encoding.UTF8.GetByteCount(key)];
        bytes[0] = kind switch {
            HandleKind.FieldDefinition => 0x04,
            HandleKind.MethodDefinition => 0x06,
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        Encoding.UTF8.GetBytes(key, bytes.AsSpan(1));
        Span<byte> digest = stackalloc byte[Size];
        SHA256.HashData(bytes, digest);
        return FromBytes(digest);
    }
}
