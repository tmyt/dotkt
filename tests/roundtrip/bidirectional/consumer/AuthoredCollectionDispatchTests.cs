using System.Reflection;
using NUnit.Framework;
using roundtrip.authoredcollectiondispatch;

public class AuthoredCollectionDispatchTests
{
    private class ReimplementedDefaultReset : DefaultReset, ICollection<string>
    {
        public int NativeCalls;
        bool ICollection<string>.IsReadOnly => false;
        void ICollection<string>.Clear() { NativeCalls++; }
    }

    public class Recorder : DispatchProxy
    {
        public MethodInfo Last;
        public object[] Arguments;
        public readonly List<(MethodInfo Method, object[] Arguments)> Calls = new();
        private int count;
        protected override object Invoke(MethodInfo method, object[] arguments)
        {
            Last = method;
            Arguments = arguments;
            Calls.Add((method, arguments));
            if (method.ReturnType == typeof(int)) return count;
            if (method.ReturnType == typeof(void) && arguments.Length == 1) count++;
            return method.ReturnType == typeof(bool) ? Equals(arguments[0], "accepted") : null;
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
        foreach (Action invoke in new Action[] {
            () => AuthoredCollectionDispatchKt.directReset(reset),
            () => AuthoredCollectionDispatchKt.inheritedReset(reset),
            () => ImportedAuthoredCollectionDispatchKt.importedDirectReset(reset),
            () => ImportedAuthoredCollectionDispatchKt.importedInheritedReset(reset),
        }) {
            recorder.Last = null;
            invoke();
            Assert.That(recorder.Last, Is.EqualTo(authoredReset));
        }
        AuthoredCollectionDispatchKt.nativeReset(reset);
        Assert.That(recorder.Last, Is.EqualTo(nativeReset));

        var authoredAdd = typeof(Resettable).GetMethod("Add", BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        var nativeAdd = typeof(ICollection<string>).GetMethod(nameof(ICollection<string>.Add));
        Assert.That(authoredAdd.ReturnType, Is.EqualTo(typeof(bool)));
        Assert.That(nativeAdd.ReturnType, Is.EqualTo(typeof(void)));
        foreach (Func<string, bool> invoke in new Func<string, bool>[] {
            element => AuthoredCollectionDispatchKt.directAdd(reset, element),
            element => AuthoredCollectionDispatchKt.inheritedAdd(reset, element),
            element => ImportedAuthoredCollectionDispatchKt.importedDirectAdd(reset, element),
            element => ImportedAuthoredCollectionDispatchKt.importedInheritedAdd(reset, element),
        }) {
            foreach (var element in new[] { "accepted", "rejected" }) {
                Assert.That(invoke(element), Is.EqualTo(element == "accepted"));
                Assert.That(recorder.Last, Is.EqualTo(authoredAdd));
                Assert.That(recorder.Arguments, Is.EqualTo(new[] { element }));
            }
        }
        recorder.Calls.Clear();
        Assert.That(AuthoredCollectionDispatchKt.nativeAdd(reset, "native"), Is.True);
        Assert.That(recorder.Calls.Single(call => call.Method == nativeAdd).Arguments, Is.EqualTo(new[] { "native" }));
        Assert.That(recorder.Calls.Any(call => call.Method == authoredAdd), Is.False);

        var derived = new ResetDerived();
        AuthoredCollectionDispatchKt.directReset(derived);
        AuthoredCollectionDispatchKt.baseReset(derived);
        AuthoredCollectionDispatchKt.nativeReset(derived);
        Assert.That(derived.calls, Is.EqualTo(30));

        var inheritedDefault = new ReimplementedDefaultReset();
        AuthoredCollectionDispatchKt.inheritedDefaultReset(inheritedDefault);
        Assert.That(inheritedDefault.iteratorCalls, Is.EqualTo(1));
        Assert.That(inheritedDefault.NativeCalls, Is.Zero);
        ((ICollection<string>)inheritedDefault).Clear();
        Assert.That(inheritedDefault.iteratorCalls, Is.EqualTo(1));
        Assert.That(inheritedDefault.NativeCalls, Is.EqualTo(1));
    }
}
