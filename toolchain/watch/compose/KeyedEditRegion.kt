package dotkt.compose

import androidx.compose.runtime.Composable
import androidx.compose.runtime.key
import kotlin.Pair
import kotlin.String
import kotlin.Unit
import kotlin.collections.ArrayList

/** Implemented by a declared singleton for each statically registered child. */
public interface KeyedChild {
    @Composable public fun Render()
}

/** The registration block runs before entering any of its child groups. */
public class KeyedChildren internal constructor() {
    internal val entries = ArrayList<Pair<String, KeyedChild>>()

    public fun item(id: String, child: KeyedChild) {
        entries.add(Pair(id, child))
    }
}

/**
 * One keyed sibling region. Keys must be unique within this region.
 * Normal Compose lifetimes apply to removed and reintroduced children.
 */
@Composable
public fun KeyedEditRegion(content: KeyedChildren.() -> Unit) {
    val children = KeyedChildren()
    content(children)
    for (entry in children.entries) {
        key(entry.first) { entry.second.Render() }
    }
}
