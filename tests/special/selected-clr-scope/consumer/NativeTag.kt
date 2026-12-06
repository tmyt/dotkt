package scope.consumer

import ScopeTag.IMark
import ScopeTag.ITag
import ScopeTag.TagApi
import ScopeCase.KotlinPeer
import System.IO.MemoryStream

private class MarkedStream<T> : MemoryStream(), IMark
private class NativeTag<A> : ITag<A>, KotlinPeer<A> where A : MemoryStream, A : IMark
private class TagFactory<A> where A : MemoryStream, A : IMark {
    fun tag() = NativeTag<A>()
}

internal fun checkNativeTag() {
    check(TagApi.HasTag<MarkedStream<*>>(TagFactory<MarkedStream<*>>().tag()))
}
