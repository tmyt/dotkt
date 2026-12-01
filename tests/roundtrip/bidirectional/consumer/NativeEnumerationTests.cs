using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using roundtrip.inheritedabstractcollections;

public class NativeEnumerationTests
{
    [Test]
    public void UncheckedMutableCollectionViewsKeepIdentityAndErasedOperations()
    {
        void Check(object value, object present, object added)
        {
            Assert.That(NativeEnumerationKt.kotlinErasedSetIdentity(value), Is.SameAs(value));
            Assert.That(NativeEnumerationKt.kotlinErasedSetConcreteIdentity(value), Is.SameAs(value));
            Assert.That(NativeEnumerationKt.kotlinCrossModuleErasedSetChecks(value, present), Is.True);
            Assert.That(NativeEnumerationKt.kotlinErasedSetChecks(value, present, added), Is.True);
        }
        var strings = NativeEnumerationKt.stringMutableEnumerationSet();
        Assert.That(((ICollection<string>)strings).Contains("a"), Is.True);
        Assert.That(NativeEnumerationKt.kotlinErasedSetNativeConsumer(strings), Is.True);
        Check(strings, "a", "c");
        Assert.That(((ICollection<string>)strings).Count, Is.Zero);
        var integers = NativeEnumerationKt.intMutableEnumerationSet();
        Assert.That(((ICollection<int>)integers).Contains(1), Is.True);
        Assert.Throws<InvalidCastException>(() => _ = (ICollection<object>)integers);
        Check(integers, 1, 9);
        Assert.That(((ICollection<int>)integers).Count, Is.Zero);
        Check(NativeEnumerationKt.nullableMutableEnumerationSet(), null, 9);
        Check(new HashSet<string> { "a", "b" }, "a", "c");
        Check(new HashSet<int> { 1, 2 }, 1, 9);
        Check(new HashSet<int?> { null, 3 }, null, 9);
        Assert.That(NativeEnumerationKt.kotlinErasedMutableInterfaceChecks(), Is.True);
        var nativeList = new List<string> { "x" };
        var nativeMap = new Dictionary<string, int> { ["k"] = 1 };
        Assert.That(NativeEnumerationKt.kotlinErasedMutableNativeChecks(nativeList, nativeMap), Is.True);
        Assert.That(nativeList, Is.EqualTo(new[] { "z" }));
        Assert.That(nativeMap["k"], Is.EqualTo(2));
        Assert.That(NativeEnumerationKt.kotlinErasedMutableCastControls(), Is.True);
    }

    private static void AssertEnumeration<T>(object value, params T[] expected)
    {
        var generic = (IEnumerable<T>)value;
        Assert.That(generic.ToArray(), Is.EqualTo(expected));
        var raw = ((IEnumerable)value).GetEnumerator();
        var rawValues = new List<object>();
        try
        {
            while (raw.MoveNext()) rawValues.Add(raw.Current);
        }
        finally
        {
            (raw as IDisposable)?.Dispose();
        }
        Assert.That(rawValues, Is.EqualTo(expected.Cast<object>().ToArray()));
        Assert.That(generic, Is.SameAs(value));
    }

    [Test]
    public void MutableSetTypesLoadAndEnumerateReferenceValueAndNullableElements()
    {
        Assert.DoesNotThrow(() => typeof(NativeEnumerationKt).Assembly.GetTypes());
        AssertEnumeration(NativeEnumerationKt.stringMutableEnumerationSet(), "a", "b");
        AssertEnumeration(NativeEnumerationKt.intMutableEnumerationSet(), 1, 2);
        AssertEnumeration<object>(NativeEnumerationKt.nullableMutableEnumerationSet(), null, 3);
        Assert.That(NativeEnumerationKt.kotlinMutableEnumerationChecks(), Is.True);
    }

    [Test]
    public void InheritedGenericInterfacesPreserveTheirNativeFaces()
    {
        Assert.That(typeof(RoundtripDependentNative.IMarker<string>).IsAssignableFrom(typeof(roundtrip.dependentnative.Marker<string>)), Is.True);
        Assert.That(typeof(IList<string>).IsAssignableFrom(typeof(roundtrip.indirectcollection.ListContract<string>)), Is.True);
        AssertEnumeration(NativeEnumerationKt.localInheritedEnumerationSet(), "local");
        AssertEnumeration(NativeEnumerationKt.referencedInheritedEnumerationSet(), "referenced");
        foreach (IList<CursorEntry<object>> rows in new IList<CursorEntry<object>>[] { new KeyEntries(), new ReferencedEntryKeys() })
        {
            var first = new CompatibleEntry();
            var next = new CompatibleEntry();
            rows.Insert(0, first);
            Assert.That(rows[0], Is.SameAs(first));
            rows[0] = next;
            if (rows is ReferencedEntryKeys imported)
                Assert.That(ReferencedEntryKeysKt.declaredEntry(imported), Is.SameAs(next));
            AssertEnumeration<CursorEntry<object>>(rows, next);
            rows.RemoveAt(0);
            Assert.That(rows.Count, Is.Zero);
        }
    }

    [Test]
    public void AuthoredGetEnumeratorKeepsItsMeaningBesideTheNativeSlots()
    {
        var value = NativeEnumerationKt.namedEnumerationSet();
        Assert.That(NativeEnumerationKt.authoredEnumeratorValue(value), Is.EqualTo(99));
        var authored = value.GetType().GetMethod("GetEnumerator", Type.EmptyTypes)!;
        Assert.That(authored.ReturnType, Is.EqualTo(typeof(int)));
        Assert.That(authored.Invoke(value, null), Is.EqualTo(99));
        AssertEnumeration(value, "named");
    }
}
