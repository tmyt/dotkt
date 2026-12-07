package ScopeFriend

internal interface ITag<T> { fun marker(value: T): Int }

internal typealias FriendTag = ITag<String>
