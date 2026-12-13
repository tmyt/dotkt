#nullable enable
using System;
using MessagePack;

namespace DotKt.Bir;

// One selected awaitable-pattern declaration: the owner with its reference
// scope and exact MethodDef key. A configured member can also carry the
// owner's constructed application in the awaitable's frame.
internal sealed record AwaitSlot(TypeNode.Fqn Owner, string MethodKey);

// The selected members of one await chain. GetAwaiter is either an instance member
// of the awaitable or a static extension. IsCompleted and GetResult are
// declared on the returned awaiter; OnCompleted is its core interface slot.
internal sealed record AwaitChain(AwaitSlot GetAwaiter, AwaitSlot IsCompleted, AwaitSlot OnCompleted, AwaitSlot GetResult);

// The await protocol selected for one `@ClrAwaitBridge` declaration. A bridge that
// offers capture control also carries the selected `ConfigureAwait(bool)` and the
// chain of the configured awaitable that member returns; a plain bridge carries neither.
internal sealed record AwaitProtocol(AwaitChain Direct, AwaitSlot? ConfigureAwait, AwaitChain? Configured)
{
    public string Encode() => Convert.ToBase64String(BirCarrier.EncodeMetadata(this, Write));

    public static AwaitProtocol Decode(string content)
    {
        var reader = new MessagePackReader(Convert.FromBase64String(content));
        if (reader.ReadArrayHeader() != 3) throw new FormatException("Invalid CLR await protocol");
        var direct = ReadChain(ref reader);
        AwaitSlot? configureAwait = null;
        AwaitChain? configured = null;
        if (!reader.TryReadNil()) configureAwait = ReadSlot(ref reader);
        if (!reader.TryReadNil()) configured = ReadChain(ref reader);
        if (!reader.End || (configureAwait == null) != (configured == null))
            throw new FormatException("Invalid CLR await protocol");
        return new AwaitProtocol(direct, configureAwait, configured);
    }

    static void Write(ref MessagePackWriter writer, AwaitProtocol value)
    {
        if ((value.ConfigureAwait == null) != (value.Configured == null))
            throw new InvalidOperationException("A configured await chain needs its ConfigureAwait member");
        writer.WriteArrayHeader(3);
        WriteChain(ref writer, value.Direct);
        if (value.ConfigureAwait is { } configureAwait) WriteSlot(ref writer, configureAwait); else writer.WriteNil();
        if (value.Configured is { } configured) WriteChain(ref writer, configured); else writer.WriteNil();
    }

    static void WriteChain(ref MessagePackWriter writer, AwaitChain chain)
    {
        writer.WriteArrayHeader(4);
        WriteSlot(ref writer, chain.GetAwaiter);
        WriteSlot(ref writer, chain.IsCompleted);
        WriteSlot(ref writer, chain.OnCompleted);
        WriteSlot(ref writer, chain.GetResult);
    }

    static AwaitChain ReadChain(ref MessagePackReader reader)
    {
        if (reader.ReadArrayHeader() != 4) throw new FormatException("Invalid CLR await chain");
        return new AwaitChain(ReadSlot(ref reader), ReadSlot(ref reader), ReadSlot(ref reader), ReadSlot(ref reader));
    }

    static void WriteSlot(ref MessagePackWriter writer, AwaitSlot slot)
    {
        writer.WriteArrayHeader(2);
        TypeNodeMessagePack.Write(ref writer, slot.Owner);
        writer.Write(slot.MethodKey);
    }

    static AwaitSlot ReadSlot(ref MessagePackReader reader)
    {
        if (reader.ReadArrayHeader() != 2 || TypeNodeMessagePack.Read(ref reader) is not TypeNode.Fqn owner
            || owner.Assembly is not { Length: > 0 } || reader.ReadString() is not { Length: > 0 } key)
            throw new FormatException("Invalid CLR await slot");
        return new AwaitSlot(owner, key);
    }
}
