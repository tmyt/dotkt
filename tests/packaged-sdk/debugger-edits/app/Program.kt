import System.Diagnostics.DebuggerNonUserCodeAttribute
import System.Threading.Thread
import System.Threading.ThreadStart
import kotlin.concurrent.Volatile

fun anchor(): Int = 17

@Volatile private var workerEntered = false
@Volatile private var workerRunning = true

@DebuggerNonUserCodeAttribute
fun subject(worker: Boolean): Int {
    val number = 100001
    if (worker) {
        workerEntered = true
        while (workerRunning) { }
    }
    val readAnchor = ::anchor
    println("active:$number:${readAnchor()}")
    return number


}

fun main(args: Array<String>) {
    if (args.firstOrNull() == "structural") {
        debugStructuralMain()
        return
    }
    if (args.isNotEmpty()) {
        val worker = Thread(ThreadStart { println("worker:${subject(true)}") })
        worker.Start()
        while (!workerEntered) { }
        val marker = anchor()
        workerRunning = false
        worker.Join()
        println("worker-finished:$marker")
        return
    }
    for (iteration in 1..4) {
        val value = subject(false)
        println("returned:${anchor()}:$iteration:$value")
    }
}

suspend fun suspended(): Int = 200001

fun protectedCall(): Int = try {
    anchor()
} finally {
    println("old-finally")
}

fun capturing(seed: Int): () -> Int = { seed + 300001 }

private class DebugConstructor {
    val first = anchor()
    val second = anchor() + 1
}

fun readSecondaryDocument(): Int {
    val seed = 1
    val result = documentWitness { input ->
        input + seed
    }
    return result
}

private class DebugCallbackBoard {
    private val callbacks = mutableListOf<() -> Int>()

    fun add(callback: () -> Int) {
        callbacks.add(callback)
    }

    fun invokeLast(): Int = callbacks.last()()
    fun count(): Int = callbacks.size
}

private fun batchLeft(): Int = 410001
private fun batchRight(): Int = 420001

private fun installDebugCallbacks(state: IntArray, board: DebugCallbackBoard) {
    val preserved = state
    board.add({ ++preserved[0] })
}

private fun shiftedDebugWitness(input: Int): Int {
    val shiftedOutput = input + 1
    return shiftedOutput
}

private fun debugStructuralMain() {
    val state = intArrayOf(0)
    for (iteration in 1..3) {
        val left = batchLeft()
        val right = batchRight()
        val board = DebugCallbackBoard()
        installDebugCallbacks(state, board)
        val value = shiftedDebugWitness(board.invokeLast())
        println("structural:$iteration:$left:$right:${board.count()}:$value")
    }
}
