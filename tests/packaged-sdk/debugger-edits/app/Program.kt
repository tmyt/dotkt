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

fun capturing(seed: Int): () -> Int = { seed + 300001 }
