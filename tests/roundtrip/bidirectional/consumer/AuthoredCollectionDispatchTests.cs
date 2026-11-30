using System.Reflection;
using NUnit.Framework;
using roundtrip.authoredcollectiondispatch;

public class AuthoredCollectionDispatchTests
{
    public class Recorder : DispatchProxy
    {
        public MethodInfo Last;
        protected override object Invoke(MethodInfo method, object[] arguments)
        {
            Last = method;
            return method.ReturnType == typeof(bool) ? true : null;
        }
    }

    [Test]
    public void AuthoredDeclarationsKeepTheirOwnSlotsAndVirtualDispatch()
    {
        var reset = DispatchProxy.Create<ResetChild, Recorder>();
        var recorder = (Recorder)(object)reset;
        var authoredReset = typeof(Resettable).GetMethod("Clear", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        var nativeReset = typeof(ICollection<string>).GetMethod(nameof(ICollection<string>.Clear));
        Assert.That(authoredReset, Is.Not.EqualTo(nativeReset));
        authoredReset.Invoke(reset, null);
        Assert.That(recorder.Last, Is.EqualTo(authoredReset));
        recorder.Last = null;
        AuthoredCollectionDispatchKt.directReset(reset);
        Assert.That(recorder.Last, Is.EqualTo(authoredReset));
        AuthoredCollectionDispatchKt.nativeReset(reset);
        Assert.That(recorder.Last, Is.EqualTo(nativeReset));

        var derived = new ResetDerived();
        AuthoredCollectionDispatchKt.directReset(derived);
        AuthoredCollectionDispatchKt.baseReset(derived);
        AuthoredCollectionDispatchKt.nativeReset(derived);
        Assert.That(derived.calls, Is.EqualTo(30));
    }
}
