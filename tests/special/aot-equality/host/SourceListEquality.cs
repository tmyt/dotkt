using System.Collections;

static class SourceListEquality
{
    internal static void Check()
    {
        int[] original = [1, 2];
        var expected = new List<int[]> { original };
        foreach (var peer in new SourceArrayList[] { new(original), new ExtraSourceFace(original) })
        {
            var forward = EqualityKt.opaqueEquals(peer, expected);
            var reverse = EqualityKt.opaqueEquals(expected, peer);
            if (!forward || !reverse
                || !ReferenceEquals(((IReadOnlyList<int[]>)peer)[0], original)
                || peer is IReadOnlyList<Array> extra && !ReferenceEquals(extra[0], original))
                throw new Exception($"Source list equality or original array identity: {peer.GetType()}, {forward}/{reverse}, {string.Join(',', peer.observations())}");
        }
        if (!EqualityKt.opaqueEquals(new List<int> { 7, 9 }, new DualNumbers()))
            throw new Exception("Source skeletal RHS");
        var numbers = new List<int> { 7, 9 };
        if (!EqualityKt.opaqueEquals(numbers, new CompletedSize()) || !EqualityKt.opaqueEquals(numbers, new InheritedIterator()))
            throw new Exception("Abstract or inherited source reads");
        if (!EqualityKt.opaqueEquals(new SkeletalNumbers(), new CompletedSize())
            || EqualityKt.opaqueEquals(new SkeletalNumbers(), new ExtraSourceFace(original)))
            throw new Exception("Skeletal LHS must read the ambiguous nonskeletal Kotlin RHS contract");
        var collectionOnly = new NativeCollectionMixed();
        if (EqualityKt.opaqueEquals(numbers, collectionOnly)
            || (object)collectionOnly is DotKt.Runtime.CompilerServices.KotlinListReadSlots)
            throw new Exception("A native list with only a Kotlin collection contract is not a source list");
        foreach (var count in new[] { 1, 2 })
        {
            var reimplemented = new ReimplementedSourceFace(original, count);
            if (EqualityKt.projectedSize(reimplemented) != count || EqualityKt.opaqueEquals(expected, reimplemented)
                || reimplemented.observations().Any(value => value != 0))
                throw new Exception("A nonambiguous native Count/enumerator reimplementation was bypassed");
        }
        for (var mode = 0; mode <= 7; mode++)
        {
            var left = new ObservedNative(original, mode);
            var right = new ExtraSourceFace(original, left.Failure, mode);
            Exception? caught = null;
            var equal = false;
            try { equal = EqualityKt.opaqueEquals(left, right); }
            catch (Exception failure) { caught = failure; }
            int[] nativeExpected = mode switch {
                1 or 7 => [1, 0, 0, 0, 0], 2 => [1, 1, 0, 0, 1], 4 => [1, 1, 0, 0, 0],
                3 or 5 => [1, 1, 1, 1, 1], _ => [1, 1, 2, 1, 1],
            };
            int[] sourceExpected = mode switch {
                1 or 4 or 7 => [1, 0, 0, 0], 2 or 5 => [1, 1, 0, 0], _ => [1, 1, 1, 0],
            };
            if (!left.Reads.SequenceEqual(nativeExpected) || !right.observations().SequenceEqual(sourceExpected)
                || (mode == 0 ? !equal || caught != null : mode == 7 ? equal || caught != null : !ReferenceEquals(caught, left.Failure)))
                throw new Exception($"Source/native lifecycle {mode}: {string.Join(',', left.Reads)} / {string.Join(',', right.observations())}");
        }
        if (EqualityKt.opaqueEquals(expected, new ForeignExtraFace(original))
            || !EqualityKt.opaqueEquals(expected, expected.AsReadOnly()))
            throw new Exception("Foreign ambiguity or single-face policy changed");
        Console.WriteLine("Kotlin source RHS and selected native cursor passed");
    }

    sealed class ExtraSourceFace : SourceArrayList, IReadOnlyList<Array>
    {
        readonly int[] original;
        internal ExtraSourceFace(int[] original) : base(original) { this.original = original; }
        internal ExtraSourceFace(int[] original, Exception failure, int mode) : base(original, failure, mode) { this.original = original; }
        int IReadOnlyCollection<Array>.Count => throw new Exception("Unrelated native Count");
        Array IReadOnlyList<Array>.this[int index] => original;
        IEnumerator<Array> IEnumerable<Array>.GetEnumerator() => throw new Exception("Unrelated native enumerator");
    }
    sealed class ReimplementedSourceFace : SourceArrayList, IReadOnlyList<int[]>
    {
        readonly int[] original;
        readonly int count;
        internal ReimplementedSourceFace(int[] original, int count) : base(original) { this.original = original; this.count = count; }
        int IReadOnlyCollection<int[]>.Count => count;
        int[] IReadOnlyList<int[]>.this[int index] => original;
        IEnumerator<int[]> IEnumerable<int[]>.GetEnumerator() { yield return [99]; }
    }
    sealed class CompletedSize : AbstractSizeList, IReadOnlyList<string>
    {
        public override int size => 2;
        int IReadOnlyCollection<string>.Count => throw new Exception("Unrelated Count");
        string IReadOnlyList<string>.this[int index] => throw new Exception("Unrelated indexer");
        IEnumerator<string> IEnumerable<string>.GetEnumerator() => throw new Exception("Unrelated iterator");
    }
    sealed class InheritedIterator : InheritedSourceList, IReadOnlyList<string>
    {
        int IReadOnlyCollection<string>.Count => throw new Exception("Unrelated Count");
        string IReadOnlyList<string>.this[int index] => throw new Exception("Unrelated indexer");
        IEnumerator<string> IEnumerable<string>.GetEnumerator() => throw new Exception("Unrelated iterator");
    }
    sealed class NativeCollectionMixed : NativeCollectionOnly, IEnumerable<int>, IReadOnlyList<string>
    {
        IEnumerator<int> IEnumerable<int>.GetEnumerator() { yield return 42; }
        int IReadOnlyCollection<string>.Count => throw new Exception("Unrelated Count");
        string IReadOnlyList<string>.this[int index] => throw new Exception("Unrelated indexer");
        IEnumerator<string> IEnumerable<string>.GetEnumerator() => throw new Exception("Unrelated iterator");
    }
    sealed class ForeignExtraFace(int[] original) : IReadOnlyList<int[]>, IReadOnlyList<Array>
    {
        int IReadOnlyCollection<int[]>.Count => 1;
        int IReadOnlyCollection<Array>.Count => 1;
        int[] IReadOnlyList<int[]>.this[int index] => original;
        Array IReadOnlyList<Array>.this[int index] => original;
        IEnumerator<int[]> IEnumerable<int[]>.GetEnumerator() { yield return original; }
        IEnumerator<Array> IEnumerable<Array>.GetEnumerator() { yield return original; }
        IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable<int[]>)this).GetEnumerator();
    }
    sealed class ObservedNative(int[] original, int mode) : List<int[]>([original]), IReadOnlyList<int[]>
    {
        internal readonly Exception Failure = new InvalidOperationException("original failure");
        internal readonly int[] Reads = new int[5]; // Count, open, move, selected Current, Dispose
        int IReadOnlyCollection<int[]>.Count { get { Reads[0]++; return mode == 7 ? 2 : 1; } }
        int[] IReadOnlyList<int[]>.this[int index] => original;
        IEnumerator<int[]> IEnumerable<int[]>.GetEnumerator()
        { Reads[1]++; if (mode == 4) throw Failure; return new Cursor(this, original, mode); }
        sealed class Cursor(ObservedNative owner, int[] original, int mode) : IEnumerator<int[]>
        {
            public int[] Current { get { owner.Reads[3]++; if (mode == 5) throw owner.Failure; return original; } }
            object IEnumerator.Current => throw new Exception("Raw Current used");
            public bool MoveNext() => ++owner.Reads[2] == 1;
            public void Dispose() { owner.Reads[4]++; if (mode == 6) throw owner.Failure; }
            public void Reset() => throw new NotSupportedException();
        }
    }
}
