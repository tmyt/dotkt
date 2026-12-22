using System;
using System.Collections;
using System.Collections.Generic;

namespace BidirectionalInterop;

// Both generic applications contain an inaccessible argument. Restoring
// Int? in the Kotlin parent must not expose either application.
internal sealed class HiddenElement { }
public sealed class VisibleChild : nestedlist.NullableChild<HiddenElement> { }

public class NativeReadOnlyIndexBase : IReadOnlyList<string>
{
    public int Count => 1;
    public string this[int index] => index == 0 ? "value" : throw new ArgumentOutOfRangeException(nameof(index));
    public IEnumerator<string> GetEnumerator() => ((IEnumerable<string>)new[] { "value" }).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
