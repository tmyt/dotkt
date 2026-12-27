using arrayresultboundary;
using NativeReturnContract;
using NUnit.Framework;

namespace DotKt.Tests.Bidirectional;

public class ArrayResultBoundaryTests
{
    private sealed class CSharpInheritedResult(object payload) : KotlinClassSlot(payload) { }

    private static void Observe(Func<object, object> fetch)
    {
        var invalid = ArrayResultBoundaryKt.makeArray(false);
        Assert.Throws<InvalidCastException>(() => fetch(invalid));
        var safe = ArrayResultBoundaryKt.makeArray(true);
        Assert.That(fetch(safe), Is.SameAs(safe));
        Assert.That(Assert.Catch(() => ArrayResultBoundaryKt.poison(safe)),
            Is.TypeOf<InvalidCastException>().Or.TypeOf<ArrayTypeMismatchException>());
    }

    [Test]
    public void PublishesMapResultsFromNativeFacesButNotFromKotlinGetters()
    {
        foreach (var kind in new[] { "hash", "linked", "authored" })
        {
            IDictionary<string, object> Map(object value) => (IDictionary<string, object>)ArrayResultBoundaryKt.makeMap(kind, value);
            ArrayResultBoundaryKt.kotlinRead(kind);
            Observe(value => Map(value)["key"]);
            var invalid = Map(ArrayResultBoundaryKt.makeArray(false));
            var marker = new object();
            var output = marker;
            Assert.Throws<InvalidCastException>(() => invalid.TryGetValue("key", out output));
            Assert.That(output, Is.SameAs(marker));
            Observe(value => Map(value).TryGetValue("key", out var returned) ? returned : throw new InvalidOperationException());
        }
    }

    [Test]
    public void PublishesImplicitClassAndInterfaceResultsAndRetainsCallbackChecks()
    {
        Observe(value => ((ResultBase)new KotlinClassSlot(value)).Fetch());
        Observe(value => ((ResultBase)new DerivedKotlinClassSlot(value)).Fetch());
        Observe(value => ((ResultBase)new CSharpInheritedResult(value)).Fetch());
        Observe(value => ((IResult)new KotlinInterfaceSlot(value)).Fetch());
        Observe(value => ((IResult)new KotlinExplicitSlot(value)).Fetch());
        Observe(value => ((IReadOnlyList<object>)new KotlinListSlot(value))[0]);
        Observe(value => ((IReadOnlyList<object>)new DerivedKotlinListSlot(value))[0]);
        var invalid = ArrayResultBoundaryKt.makeArray(false);
        var callback = ((ICallbackResult)new KotlinCallbackSlot(invalid)).Callback();
        Assert.Throws<InvalidCastException>(() => callback());
        Observe(value => ((ICallbackResult)new KotlinCallbackSlot(value)).Callback()());
        Observe(value => ((IGenericResult<Func<object>>)new KotlinFunctionSlot(value)).Read()());
    }

    [Test]
    public void PublishesOnlyFromTheNativeBridgeForASeparateKotlinReturnSignature()
    {
        foreach (var derived in new[] { false, true })
        {
            ArrayResultBoundaryKt.checkKotlinNarrow(derived);
            IResult compatible = ArrayResultBoundaryKt.makeNarrow(derived, true);
            Assert.That(compatible.Fetch(), Is.InstanceOf<Array>());
            IResult invalid = ArrayResultBoundaryKt.makeNarrow(derived, false);
            Assert.Throws<InvalidCastException>(() => invalid.Fetch());
        }

        Assert.Throws<InvalidCastException>(() => ArrayResultBoundaryKt.makeNarrowedSlot(false).Fetch());
        var safe = ArrayResultBoundaryKt.makeNarrowedSlot(true).Fetch();
        Assert.That(Assert.Catch(() => ArrayResultBoundaryKt.poison(safe)),
            Is.TypeOf<InvalidCastException>().Or.TypeOf<ArrayTypeMismatchException>());

        ArrayResultBoundaryKt.checkKotlinInheritedNativeResult();
        Observe(value => ((IResult)new DerivedInheritedNativeResult(value)).Fetch());
    }
}
