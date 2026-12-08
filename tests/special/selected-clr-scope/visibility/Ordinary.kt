import ScopeFriend.ITag
import ScopeFriend.Tags

fun ordinary(): Int {
    val value: ITag<String> = Tags.Make()
    return value.NativeMarker()
}
