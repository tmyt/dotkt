package roundtrip.factorypacking

class NestedArrayRows<E>(val values: ArrayList<Array<E>>)

fun <T> nestedArrayRows(values: ArrayList<Array<Array<T>>>): NestedArrayRows<Array<T>> =
    NestedArrayRows<Array<T>>(values)

fun <U> emptyNestedArrayValues(): ArrayList<Array<U>> = ArrayList<Array<U>>()

fun <T> nestedRowsFromFactory(): NestedArrayRows<Array<T>> =
    NestedArrayRows<Array<T>>(emptyNestedArrayValues<Array<T>>())

fun verifyNestedArrayRows() {
    val item = arrayOf(42)
    val values = arrayListOf(arrayOf(item))
    val rows = nestedArrayRows(values)
    check(rows.values === values && rows.values[0][0] === item)
    item[0] = 9
    check(rows.values[0][0][0] == 9)

    val nullable = arrayOf<Int?>(null, 7)
    val nullableValues = arrayListOf(arrayOf(nullable))
    val nullableRows = nestedArrayRows(nullableValues)
    check(nullableRows.values === nullableValues && nullableRows.values[0][0] === nullable)
    check(nullableRows.values[0][0][0] == null && nullableRows.values[0][0][1] == 7)

    val factoryRows = nestedRowsFromFactory<Int>()
    check(factoryRows.values.isEmpty())
    val appended = arrayOf(item)
    factoryRows.values.add(appended)
    check(factoryRows.values[0] === appended && factoryRows.values[0][0] === item)
}
