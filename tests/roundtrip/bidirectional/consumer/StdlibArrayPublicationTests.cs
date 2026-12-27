using System.Collections;
using NUnit.Framework;

namespace DotKt.Tests.Bidirectional;

public class StdlibArrayPublicationTests
{
    sealed class NativeEquality : KotlinStdlibArrayEquality
    {
        public Array? Last;
        public int Calls;
        public override bool Equals(object? other)
        {
            ++Calls;
            Last = (Array)other!;
            return Last.GetValue(0) is not null;
        }
        public override int GetHashCode() => 0;
    }

    readonly struct NativeValueEquality(NativeEquality observer)
    {
        public override bool Equals(object? other) => observer.Equals(other);
        public override int GetHashCode() => 0;
    }

    sealed class InheritsKotlinEquality : KotlinStdlibArrayEquality { }

    sealed class ReimplementedSet(IEqualityComparer<object> comparer, NativeEquality observer)
        : HashSet<object>(comparer), IReadOnlySet<object>
    {
        bool IReadOnlySet<object>.Contains(object value) => observer.Equals(value);
    }

    sealed class ArrayComparer<T> : IEqualityComparer<T> where T : class
    {
        public Array? Last;
        public int Calls;
        public Exception? Failure;
        public bool Match;
        public bool Equals(T? left, T? right) => Match || ReferenceEquals(left, right);
        public int GetHashCode(T value)
        {
            ++Calls;
            Last = (Array)(object)value;
            Assert.That(Last.GetValue(0), Is.Not.Null);
            if (Failure is { } failure) throw failure;
            return 0;
        }
    }

    [Test]
    public void PublishesOnlyCompatibleArraysToTheSelectedStdlibNativeOperation()
    {
        var equality = new NativeEquality();
        Assert.Throws<InvalidCastException>(() => StdlibArrayPublicationKt.runStdlibArrayBoundary(equality, 0, true));
        Assert.That(equality.Calls, Is.Zero);
        var compared = StdlibArrayPublicationKt.runStdlibArrayBoundary(equality, 0, false);
        Assert.That(equality.Calls, Is.EqualTo(1));
        Assert.That(equality.Last, Is.SameAs(compared));

        var boxed = new NativeValueEquality(equality);
        Assert.Throws<InvalidCastException>(() => StdlibArrayPublicationKt.runStdlibArrayBoundary(boxed, 0, true));
        Assert.That(equality.Calls, Is.EqualTo(1));
        Assert.That(StdlibArrayPublicationKt.runStdlibArrayBoundary(boxed, 0, false), Is.SameAs(equality.Last));

        // The typed, reflective generic and raw dictionary setter paths.
        foreach (IDictionary map in new IDictionary[]
                 { new Dictionary<string, object>(), new Dictionary<string, Array>(), new Hashtable() })
        {
            Assert.Throws<InvalidCastException>(() => StdlibArrayPublicationKt.runStdlibArrayBoundary(map, 1, true));
            Assert.That(map.Count, Is.Zero);
            var assigned = StdlibArrayPublicationKt.runStdlibArrayBoundary(map, 1, false);
            Assert.That(map["value"], Is.SameAs(assigned));
        }

        var comparer = new ArrayComparer<object>();
        CheckSetBoundary(comparer);
        CheckSetBoundary(new ArrayComparer<Array>());

        var set = new HashSet<object>(comparer) { new object[] { "control" } };
        var failure = new InvalidOperationException("native comparer failure");
        comparer.Failure = failure;
        Assert.That(Assert.Throws<InvalidOperationException>(
            () => StdlibArrayPublicationKt.runStdlibArrayBoundary(set, 3, false)), Is.SameAs(failure));

        var kotlinComparer = StdlibArrayPublicationKt.newStdlibKotlinHashSet().Comparer;
        var reimplemented = new ReimplementedSet(kotlinComparer, equality);
        Assert.Throws<InvalidCastException>(() => StdlibArrayPublicationKt.runStdlibArrayBoundary(reimplemented, 2, true));
        Assert.That(StdlibArrayPublicationKt.runStdlibArrayBoundary(reimplemented, 2, false), Is.SameAs(equality.Last));

        CheckMapLookup(new ArrayComparer<object>());
        CheckMapLookup(new ArrayComparer<Array>());

        // List storage itself is not an observer, but comparing against a
        // stored native object still calls (and publishes to) its override.
        var list = new List<object> { equality };
        equality.Calls = 0;
        Assert.Throws<InvalidCastException>(() => StdlibArrayPublicationKt.runStdlibArrayBoundary(list, 7, true));
        Assert.That(equality.Calls, Is.Zero);
        Assert.That(StdlibArrayPublicationKt.runStdlibArrayBoundary(list, 7, false), Is.SameAs(equality.Last));
        Assert.That(equality.Calls, Is.EqualTo(1));
        Assert.That(list, Is.Empty);
    }

    static void CheckSetBoundary<T>(ArrayComparer<T> comparer) where T : class
    {
        var set = new HashSet<T>(comparer) { (T)(object)new object[] { "control" } };
        foreach (int route in new[] { 2, 3, 4, 5 })
        {
            comparer.Calls = 0;
            Assert.Throws<InvalidCastException>(() => StdlibArrayPublicationKt.runStdlibArrayBoundary(set, route, true));
            Assert.That(comparer.Calls, Is.Zero);
            var queried = StdlibArrayPublicationKt.runStdlibArrayBoundary(set, route, false);
            Assert.That(comparer.Calls, Is.EqualTo(1));
            Assert.That(comparer.Last, Is.SameAs(queried));
        }
    }

    static void CheckMapLookup<T>(ArrayComparer<T> comparer) where T : class
    {
        var map = new Dictionary<T, int>(comparer) { [(T)(object)new object[] { "control" }] = 41 };
        comparer.Match = true;
        comparer.Calls = 0;
        Assert.Throws<InvalidCastException>(() => StdlibArrayPublicationKt.runStdlibArrayBoundary(map, 6, true));
        Assert.That(comparer.Calls, Is.Zero);
        Assert.That(StdlibArrayPublicationKt.runStdlibArrayBoundary(map, 6, false), Is.SameAs(comparer.Last));
        Assert.That(comparer.Calls, Is.EqualTo(1));
    }

    [Test]
    public void LeavesKotlinStorageAndObjectIdentityUnpublishedAndHandlesRepeatedRows()
    {
        Assert.That(StdlibArrayPublicationKt.keepStdlibKotlinOnlyArray(new InheritsKotlinEquality()), Is.True);
        var equality = new NativeEquality();
        var rows = new Array[2];
        rows[0] = rows[1] = rows;
        Assert.That(StdlibArrayPublicationKt.observeStdlibCyclicRows(equality, rows), Is.True);
        Assert.That(equality.Calls, Is.EqualTo(1));
        Assert.That(equality.Last, Is.SameAs(rows));
    }

    [Test]
    public void DoesNotPartiallySealOperandsOfARejectedDictionarySetter()
    {
        var exactComparer = new ArrayComparer<object>();
        var reflectedComparer = new ArrayComparer<Array>();
        IDictionary exact = new Dictionary<object, object>(exactComparer);
        IDictionary reflected = new Dictionary<Array, Array>(reflectedComparer);
        Assert.That(StdlibArrayPublicationKt.failedStdlibMapBatchLeavesKeyWritable(exact), Is.True);
        Assert.That(StdlibArrayPublicationKt.failedStdlibMapBatchLeavesKeyWritable(reflected), Is.True);
        Assert.That(exact.Count + reflected.Count + exactComparer.Calls + reflectedComparer.Calls, Is.Zero);
    }
}
