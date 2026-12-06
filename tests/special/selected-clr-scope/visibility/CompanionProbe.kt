import ScopeFriend.FriendTag

internal companion fun FriendTag.companionProbe(): Int = 1
internal fun useCompanion(): Int = FriendTag.companionProbe()
