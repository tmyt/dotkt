package scope.consumer

import ScopeTag.IMark
import ScopeTag.ITag
import ScopeTag.TagApi
import System.IO.MemoryStream

private class MarkedStream<T> : MemoryStream(), IMark
private class NativeTag<A> : ITag<A> where A : MemoryStream, A : IMark
private class TagFactory<A> where A : MemoryStream, A : IMark {
    fun tag() = NativeTag<A>()
}

internal fun checkNativeTag() {
    check(TagApi.HasTag<MarkedStream<*>>(TagFactory<MarkedStream<*>>().tag()))
}
