import ComposeWatchProbe.HostDispatcher
import androidx.compose.runtime.AbstractApplier
import androidx.compose.runtime.BroadcastFrameClock
import androidx.compose.runtime.Composable
import androidx.compose.runtime.ComposeNode
import androidx.compose.runtime.ControlledComposition
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.MutableIntState
import androidx.compose.runtime.Recomposer
import androidx.compose.runtime.SideEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCompositionContext
import androidx.compose.runtime.snapshots.Snapshot
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.yield

private class Node {
    val children = ArrayList<Node>()
    var text = ""
    var click: () -> Unit = {}
}

private class Applier(root: Node) : AbstractApplier<Node>(root) {
    override fun insertTopDown(index: Int, instance: Node) {}
    override fun insertBottomUp(index: Int, instance: Node) { current.children.add(index, instance) }
    override fun remove(index: Int, count: Int) { repeat(count) { current.children.removeAt(index) } }
    override fun move(from: Int, to: Int, count: Int) {
        val nodes = List(count) { current.children.removeAt(from) }
        current.children.addAll(if (to > from) to - count else to, nodes)
    }
    override fun onClear() { root.children.clear() }
}

@Stable
private class View {
    val root = Node()
    var state: MutableIntState? = null
    var effectStarts = 0
    var effectStops = 0
    var childDraws = 0
}

// The fixture changes ordinary, non-snapshot values to model updated render
// bodies. Only the metadata handler can notify Compose about them.
private var label = "first"
private var step = 1

@Composable
private fun Child(view: View) {
    val text = "child $label"
    ComposeNode<Node, Applier>(factory = { Node() }, update = { set(text) { this.text = it } })
    SideEffect { view.childDraws++ }
}

@Composable
private fun Counter(view: View) {
    val state = remember { mutableIntStateOf(0) }
    val rendered = "$label ${state.intValue}"
    val clickStep = step
    val click = { state.intValue += clickStep }
    DisposableEffect(Unit) {
        view.effectStarts++
        onDispose { view.effectStops++ }
    }
    ComposeNode<Node, Applier>(factory = { Node() }, update = {
        set(rendered) { text = it }
        set(click) { this.click = it }
    })
    Child(view)
    SideEffect { view.state = state }
}

@Composable
private fun NestedHost(view: View) {
    val parent = rememberCompositionContext()
    DisposableEffect(parent) {
        val child = ControlledComposition(Applier(view.root), parent)
        child.setContent { Counter(view) }
        onDispose { child.dispose() }
    }
}

fun main(args: Array<String>) = runBlocking {
    val mode = args.single()
    val clock = BroadcastFrameClock()
    val firstRecomposer = Recomposer(coroutineContext + clock)
    val secondRecomposer = Recomposer(coroutineContext + clock)
    val firstDispatcher = HostDispatcher()
    val secondDispatcher = HostDispatcher()
    val first = View()
    val nested = View()
    val second = View()
    val all = listOf(first, nested, second)
    val firstComposition = ControlledComposition(Applier(first.root), firstRecomposer)
    val secondComposition = ControlledComposition(Applier(second.root), secondRecomposer)
    val showNested = mutableStateOf(true)
    fun initialContent() {
        firstComposition.setContent {
            Counter(first)
            if (showNested.value) NestedHost(nested)
        }
        secondComposition.setContent { Counter(second) }
    }
    if (mode == "late") initialContent()
    val firstRegistration = firstDispatcher.Attach(firstRecomposer)
    val secondRegistration = secondDispatcher.Attach(secondRecomposer)
    val firstRunner = launch(clock, start = CoroutineStart.UNDISPATCHED) { firstRecomposer.runRecomposeAndApplyChanges() }
    val secondRunner = launch(clock, start = CoroutineStart.UNDISPATCHED) { secondRecomposer.runRecomposeAndApplyChanges() }
    var frame = 0L
    suspend fun frames() {
        repeat(12) {
            Snapshot.sendApplyNotifications()
            yield()
            frame += 16_666_667L
            clock.sendFrame(frame)
        }
    }
    try {
        if (mode != "late") initialContent()
        frames()
        val nodes = all.map { it.root.children.toList() }
        val states = all.map { checkNotNull(it.state) }
        if (mode == "early") {
            val runs = first.childDraws
            repeat(42) { nodes.first().first().click() }
            frames()
            check(nodes.first().first().text == "first 42")
            check(first.childDraws == runs) { "Counter state should not normally redraw its stateless child" }
        }
        label = "second"
        step = 2
        HostDispatcher.NotifyOnWorker()
        check(all.all { it.root.children.last().text == "child first" }) { "Notification rendered inline" }
        if (mode == "disabled") {
            check(firstDispatcher.Pending == 0 && secondDispatcher.Pending == 0)
        } else {
            check(firstDispatcher.Pending == 1 && secondDispatcher.Pending == 1)
        }
        firstDispatcher.Drain()
        frames()
        if (mode == "early") {
            check(first.root.children.last().text == "child second")
            check(nested.root.children.last().text == "child second")
            check(second.root.children.last().text == "child first") { "Refresh used the wrong dispatcher" }
        }
        secondDispatcher.Drain()
        frames()
        if (mode != "early") {
            check(all.zip(states).all { (view, state) -> view.state === state })
            check(all.zip(nodes).all { (view, old) ->
                view.root.children.size == old.size && view.root.children.zip(old).all { (x, y) -> x === y }
            })
            if (mode == "disabled") check(all.all { it.root.children.last().text == "child first" })
            println("$mode: no state or node replacement; child text=${all.map { it.root.children.last().text }}")
            return@runBlocking
        }
        check(second.root.children.last().text == "child second")
        nodes.first().first().click()
        frames()
        check(nodes.first().first().text == "second 44") { "Live input did not use the updated callback" }

        label = "third"
        firstDispatcher.FailQueue = true
        check(HostDispatcher.NotificationFailed("Probe dispatcher rejected"))
        check(firstDispatcher.Pending == 0 && secondDispatcher.Pending == 1) { "One failed host blocked another" }
        secondDispatcher.Drain()
        frames()
        check(second.root.children.last().text == "child third")
        check(first.root.children.last().text == "child second")
        firstDispatcher.FailQueue = false
        firstDispatcher.RunInline = true
        check(HostDispatcher.NotificationFailed("not run it inline"))
        check(first.root.children.last().text == "child second")
        firstDispatcher.RunInline = false
        HostDispatcher.NotifyOnWorker()
        HostDispatcher.NotifyOnWorker()
        check(firstDispatcher.Pending == 1 && secondDispatcher.Pending == 1) { "Pending refreshes did not coalesce" }
        firstDispatcher.Drain()
        secondDispatcher.Drain()
        frames()
        check(all.all { it.root.children.last().text == "child third" })
        all.forEachIndexed { i, view ->
            check(view.state === states[i])
            check(view.root.children.size == nodes[i].size)
            check(view.root.children.zip(nodes[i]).all { (a, b) -> a === b })
            check(view.effectStarts == 1 && view.effectStops == 0)
        }

        // Remove only the nested composition while both registrations stay active.
        label = "fourth"
        HostDispatcher.NotifyOnWorker()
        val nestedDraws = nested.childDraws
        showNested.value = false
        frames()
        check(nested.effectStops == 1 && first.effectStops == 0)
        firstDispatcher.Drain()
        secondDispatcher.Drain()
        frames()
        check(nested.childDraws == nestedDraws)
        check(first.root.children.last().text == "child fourth")
        check(second.root.children.last().text == "child fourth")

        // The queued refresh must skip the last disposed root; future updates
        // should not queue on that still-registered but empty host at all.
        label = "fifth"
        HostDispatcher.NotifyOnWorker()
        check(firstDispatcher.Pending == 1 && secondDispatcher.Pending == 1)
        firstComposition.dispose()
        val firstDraws = first.childDraws
        firstDispatcher.Drain()
        secondDispatcher.Drain()
        frames()
        check(first.childDraws == firstDraws && nested.childDraws == nestedDraws)
        check(first.effectStops == 1 && nested.effectStops == 1)
        check(second.root.children.last().text == "child fifth")
        HostDispatcher.NotifyOnWorker()
        check(firstDispatcher.Pending == 0 && secondDispatcher.Pending == 1)
        println("early: state and nodes retained; child, live callback, effects, dispatch and disposal OK")
    } finally {
        firstComposition.dispose()
        secondComposition.dispose()
        firstRegistration.Dispose()
        secondRegistration.Dispose()
        firstRecomposer.cancel()
        secondRecomposer.cancel()
        firstRunner.join()
        secondRunner.join()
    }
}
