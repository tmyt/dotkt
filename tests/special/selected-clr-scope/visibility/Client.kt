import ScopeFriend.FriendTag
import ScopeFriend.Tags
import ScopeRelay.relayTag

internal suspend fun inspect(value: FriendTag): Int =
    value.marker("friend") + Tags.Make().NativeMarker() + relayTag().NativeMarker()
