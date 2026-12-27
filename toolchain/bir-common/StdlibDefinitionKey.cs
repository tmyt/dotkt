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

    internal static StdlibDefinitionKey FromCompilerKey(HandleKind kind, string key)
    {
        var bytes = new byte[1 + Encoding.UTF8.GetByteCount(key)];
        bytes[0] = (byte)kind;
        Encoding.UTF8.GetBytes(key, bytes.AsSpan(1));
        Span<byte> digest = stackalloc byte[Size];
        SHA256.HashData(bytes, digest);
        return FromBytes(digest);
    }
}
