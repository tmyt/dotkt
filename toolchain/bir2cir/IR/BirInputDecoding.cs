using System.Buffers;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using DotKt.Bir.Lowering;

// This is the transport boundary: each decoder owns a new file graph and no
// reference or module facts. All selection and cross-file edits follow it.
static class BirInputDecoding
{
    const int MinimumParallelBytes = 32 * 1024;

    internal static IEnumerable<(string Path, BirFileDeclaration Source)> Decode(
        IEnumerable<BirBuffer> inputs, int? maxDegree, bool inlineOrigins = false)
    {
        var degree = Math.Min(maxDegree ?? 4, Environment.ProcessorCount);
        if (degree == 1)
        {
            foreach (var input in inputs) yield return DecodeFile(input, inlineOrigins);
            yield break;
        }

        using var iterator = inputs.GetEnumerator();
        // Only a bounded window holds raw inputs ahead of the owning pipeline.
        // A few more inputs than workers help with uneven file sizes.
        var batchCapacity = 2 * Math.Min(degree, 16);
        var batch = new List<BirBuffer>(batchCapacity);
        while (true)
        {
            BirBuffer input = default;
            bool hasInput;
            ExceptionDispatchInfo enumerationFailure = null;
            try
            {
                hasInput = iterator.MoveNext();
                if (hasInput) input = iterator.Current;
            }
            catch (Exception error)
            {
                hasInput = false;
                enumerationFailure = ExceptionDispatchInfo.Capture(error);
            }

            // A MemoryManager's GetSpan/TryGetArray may call the host. Detect it
            // without invoking it and finish earlier inputs before decoding it
            // on this thread. Plain ReadOnlyMemory<byte> is array-backed or empty.
            var onCaller = hasInput && MemoryMarshal.TryGetMemoryManager<byte, MemoryManager<byte>>(input.Content, out _);
            if (hasInput && !onCaller)
            {
                batch.Add(input);
                if (batch.Count < batchCapacity) continue;
            }

            foreach (var result in DecodeBatch(batch, degree, inlineOrigins)) yield return result;
            batch.Clear();
            // A preceding decode (or its consumer) can fail before this later
            // MoveNext/Current failure. No running workers survive the yield.
            enumerationFailure?.Throw();
            if (!hasInput) yield break;
            if (onCaller) yield return DecodeFile(input, inlineOrigins);
        }
    }

    static (string Path, BirFileDeclaration Source) DecodeFile(BirBuffer input, bool inlineOrigins)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(input.Name, "inputs");
        return (input.Name, BirFileCodec.Decode(input, inlineOrigins));
    }

    static IEnumerable<(string Path, BirFileDeclaration Source)> DecodeBatch(List<BirBuffer> batch, int degree, bool inlineOrigins)
    {
        if (batch.Count < 2 || batch.Sum(input => (long)input.Content.Length) < MinimumParallelBytes)
        {
            foreach (var input in batch) yield return DecodeFile(input, inlineOrigins);
            yield break;
        }

        var results = new (string Path, BirFileDeclaration Source)[batch.Count];
        var failures = new ExceptionDispatchInfo[batch.Count];
        var next = -1;
        void DecodeAvailable()
        {
            while (true)
            {
                var index = Interlocked.Increment(ref next);
                if (index >= batch.Count) return;
                try { results[index] = DecodeFile(batch[index], inlineOrigins); }
                catch (Exception error) { failures[index] = ExceptionDispatchInfo.Capture(error); }
            }
        }

        // Pool threads can all be blocked waiting for this very module gate.
        // The caller participates; start only independent workers, without
        // flowing host AsyncLocal notifications to them.
        var workers = new Thread[Math.Min(degree, batch.Count) - 1];
        int started = 0;
        ExceptionDispatchInfo interruption = null;
        try
        {
            for (; started < workers.Length; started++)
            {
                workers[started] = new Thread(DecodeAvailable) { IsBackground = true };
                workers[started].UnsafeStart();
            }
            DecodeAvailable();
        }
        finally
        {
            // No caller-owned buffer may still be in use on any exit, even
            // after partial startup or an interrupted join.
            for (var i = 0; i < started; i++)
            {
                while (true)
                {
                    try { workers[i].Join(); break; }
                    catch (ThreadInterruptedException error) { interruption ??= ExceptionDispatchInfo.Capture(error); }
                }
            }
        }
        interruption?.Throw();

        for (var index = 0; index < results.Length; index++)
        {
            failures[index]?.Throw();
            yield return results[index];
        }
    }
}
