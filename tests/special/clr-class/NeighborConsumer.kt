import clrclassfixture.KotlinNeighbor

fun main() {
    val items: MutableList<Int> = mutableListOf()
    val neighbor = KotlinNeighbor(items)
    check(neighbor.items === items && neighbor.append(5) == 2)
    check(items[0] == 5 && items[1] == 5)
    println("KOTLIN_NEIGHBOR_OK")
}
