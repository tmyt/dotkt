using System.Buffers;
using System.Collections;
using DotKt.Bir;
using DotKt.Bir.Lowering;
using DotKt.Cir;

static class BirInputDecodingTests
{
    internal static void SelfTest()
    {
        var caller = Environment.CurrentManagedThreadId;
        void CheckThread()
        {
            if (Environment.CurrentManagedThreadId != caller)
                throw new InvalidOperationException("The lowering worker called its host");
        }

        BirFileDeclaration File(int index) => new() {
            FileClass = "Input" + index,
            Fields = new[] { new BirFieldDeclaration { Name = "field", Type = new TypeNode.Fqn("System.Int32"), Static = true } },
            Methods = Array.Empty<BirFunctionDeclaration>(), Types = Array.Empty<IBirTypeDeclaration>(),
        };
        byte[] Json(int index)
        {
            var json = BirCarrier.EncodeBody(BirCarrier.JsonV1, File(index), (writer, value) => value.WriteJson(writer));
            // Include a nontrivial input-byte workload even for simple declarations.
            var padded = new byte[64 * 1024];
            padded.AsSpan().Fill((byte)' ');
            json.CopyTo(padded, 0);
            return padded;
        }

        using var memory = new HostMemory(Json(4), CheckThread);
        BirBuffer[] buffers = [
            new("z-first", Json(1), BirFormat.Json),
            new("a-second", BirFileCodec.Encode(File(2)), BirFormat.MessagePack),
            new("m-third", Json(3), BirFormat.Json),
            new("q-managed", memory.Buffer, BirFormat.Json),
            new("d-last", Json(5), BirFormat.Json),
        ];
        var core = typeof(object).Assembly.Location;
        string[] refs = [core, Path.Combine(Path.GetDirectoryName(core), "System.Runtime.dll")];
        var options = new BirLoweringOptions { CompileReferences = refs, Diagnostic = _ => CheckThread() };
        foreach (var invalid in new[] { 0, -1 })
        {
            try
            {
                using var unused = Bir2Cir.CreateSession(options with { MaxDegreeOfParallelism = invalid });
                throw new InvalidOperationException("Accepted a nonpositive decoder limit");
            }
            catch (ArgumentOutOfRangeException ex) when (ex.ParamName == nameof(options.MaxDegreeOfParallelism)) { }
        }
        var serial = Bir2Cir.Lower(buffers, options with { MaxDegreeOfParallelism = 1 });
        void Compare(IReadOnlyList<(string OutputName, CirFileDeclaration Model)> actual)
        {
            if (!actual.Select(file => file.OutputName).SequenceEqual(serial.Select(file => file.OutputName))
                || !actual.Zip(serial).All(pair =>
                    CirFileCodec.Encode(pair.First.Model).SequenceEqual(CirFileCodec.Encode(pair.Second.Model))))
                throw new InvalidOperationException("Concurrent input decode changed CIR or output order");
        }

        var foreignCallbacks = 0;
        var ambient = new AsyncLocal<int>(_ => {
            if (Environment.CurrentManagedThreadId != caller) Interlocked.Increment(ref foreignCallbacks);
        });
        ambient.Value = 1;
        try
        {
            foreach (var degree in new[] { 2, 4 })
            {
                var inputs = new CallerInputs(buffers, CheckThread);
                Compare(Bir2Cir.Lower(inputs, options with { MaxDegreeOfParallelism = degree }));
                if (!inputs.Disposed) throw new InvalidOperationException("Lowering kept the host input iterator alive");
            }
            if (foreignCallbacks != 0 || ambient.Value != 1 || memory.Reads < 3)
                throw new InvalidOperationException("Decoding changed host callback or memory-manager behavior");
        }
        finally { ambient.Value = 0; }

        using var session = Bir2Cir.CreateSession(options with { MaxDegreeOfParallelism = 4 });
        var failing = new CallerInputs([
            buffers[0], buffers[1] with { Name = " " }, buffers[2] with { Format = (BirFormat)(-1) },
            .. Enumerable.Repeat(buffers[0], 12),
        ], CheckThread, failAtEnd: true);
        try
        {
            session.Lower(failing);
            throw new InvalidOperationException("Expected the first input-name failure");
        }
        catch (ArgumentException ex) when (ex.ParamName == "inputs") { }
        if (!failing.Disposed || failing.Read > 8)
            throw new InvalidOperationException("Failed lowering must stop and dispose after the first bounded batch");

        var enumerationFailure = new CallerInputs(buffers, CheckThread, failAtEnd: true);
        try
        {
            session.Lower(enumerationFailure);
            throw new InvalidOperationException("Expected the input iterator failure");
        }
        catch (IOException ex) when (ex.Message == CallerInputs.Failure) { }
        if (!enumerationFailure.Disposed) throw new InvalidOperationException("Iterator failure skipped disposal");
        Compare(session.Lower(buffers));
    }

    sealed class HostMemory(byte[] bytes, Action checkThread) : MemoryManager<byte>
    {
        internal ReadOnlyMemory<byte> Buffer => CreateMemory(bytes.Length);
        internal int Reads { get; private set; }

        public override Span<byte> GetSpan()
        {
            checkThread();
            Reads++;
            return bytes;
        }

        public override MemoryHandle Pin(int elementIndex = 0) => throw new NotSupportedException();
        public override void Unpin() { }
        protected override void Dispose(bool disposing) { }
    }

    sealed class CallerInputs(IReadOnlyList<BirBuffer> buffers, Action checkThread, bool failAtEnd = false) : IEnumerable<BirBuffer>
    {
        internal const string Failure = "Synthetic input enumeration failure";
        bool started;
        internal int Read { get; private set; }
        internal bool Disposed { get; private set; }

        public IEnumerator<BirBuffer> GetEnumerator()
        {
            checkThread();
            if (started) throw new InvalidOperationException("The input sequence was enumerated twice");
            started = true;
            return Enumerate();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        IEnumerator<BirBuffer> Enumerate()
        {
            try
            {
                foreach (var buffer in buffers)
                {
                    checkThread();
                    Read++;
                    yield return buffer;
                }
                checkThread();
                if (failAtEnd) throw new IOException(Failure);
            }
            finally
            {
                checkThread();
                Disposed = true;
            }
        }
    }
}
