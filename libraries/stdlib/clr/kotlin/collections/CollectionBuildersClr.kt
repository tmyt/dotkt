package kotlin.collections

@PublishedApi
internal class ClrListBuilder<E>(capacity: Int) : AbstractMutableList<E>(), RandomAccess {
    private val elements = ArrayList<E>(capacity)
    private val access = BuilderAccess()

    fun build(): List<E> {
        access.complete()
        return BuiltList(elements) as Any as List<E>
    }

    override val size: Int get() = elements.size
    override fun get(index: Int): E = elements[index]

    override fun add(index: Int, element: E) {
        access.checkMutable()
        elements.add(index, element)
        modCount++
    }

    override fun set(index: Int, element: E): E {
        access.checkMutable()
        return elements.set(index, element)
    }

    override fun removeAt(index: Int): E {
        access.checkMutable()
        val old = elements.removeAt(index)
        modCount++
        return old
    }

    override fun clear() {
        access.checkMutable()
        if (elements.isEmpty()) return
        elements.clear()
        modCount++
    }

    // Keep the backing list's snapshot-before-mutation semantics when the argument is a live view of us.
    private inline fun bulk(mutate: () -> Boolean): Boolean {
        access.checkMutable()
        val before = size
        try { return mutate() }
        finally { if (before != size) modCount++ }
    }

    override fun addAll(elements: Collection<E>): Boolean = bulk { this.elements.addAll(elements) }
    override fun addAll(index: Int, elements: Collection<E>): Boolean = bulk {
        AbstractList.checkPositionIndex(index, size)
        this.elements.addAll(index, elements)
    }
    override fun removeAll(elements: Collection<E>): Boolean = bulk { this.elements.removeAll(elements) }
    override fun retainAll(elements: Collection<E>): Boolean = bulk { this.elements.retainAll(elements) }
}

@kotlin.clr.ClrTypeAlias("System.Collections.Generic.List", "System.Collections")
private abstract class NativeListStorage<E> : System.Collections.Generic.IList<E>

@kotlin.clr.ClrTypeAlias("System.Collections.ObjectModel.ReadOnlyCollection")
private open class ReadOnlyListStorage<E>(elements: System.Collections.Generic.IList<E>)

private class BuiltList<E>(private val elements: ArrayList<E>) :
    ReadOnlyListStorage<E>(elements as Any as NativeListStorage<E>),
    DotKt.Runtime.CompilerServices.KotlinListClassifier, DotKt.Runtime.CompilerServices.KotlinListGetSource, RandomAccess {
    // This final wrapper has one backing list for both native list faces.
    override fun dotktListUsesSourceGet(nativeFace: Any): Boolean = true
    override fun dotktListGetValue(index: Int): Any? = elements[index]

    override fun equals(other: Any?): Boolean = elements == other
    override fun hashCode(): Int = elements.hashCode()
    override fun toString(): String = elements.toString()
}

// Iterators and mutable entries can outlive the action. They share the builder's write permission,
// not a snapshot of whether it was still open when they were created.
private class BuilderAccess {
    private var completed = false
    fun checkMutable() { if (completed) throw UnsupportedOperationException() }
    fun complete() { completed = true }
}

@PublishedApi
internal class ClrSetBuilder<E>(private val elements: LinkedHashSet<E>) : AbstractMutableSet<E>() {
    private val access = BuilderAccess()
    fun build(): Set<E> {
        access.complete()
        return BuiltSet(elements)
    }

    override val size: Int get() = elements.size
    override fun contains(element: E): Boolean = elements.contains(element)
    override fun add(element: E): Boolean { access.checkMutable(); return elements.add(element) }
    override fun remove(element: E): Boolean { access.checkMutable(); return elements.remove(element) }
    override fun clear() { access.checkMutable(); elements.clear() }
    override fun iterator(): MutableIterator<E> {
        val cursor = elements.iterator()
        return object : MutableIterator<E> {
            override fun hasNext(): Boolean = cursor.hasNext()
            override fun next(): E = cursor.next()
            override fun remove() { access.checkMutable(); cursor.remove() }
        }
    }
}

private class BuiltSet<E>(private val elements: LinkedHashSet<E>) : AbstractSet<E>() {
    override val size: Int get() = elements.size
    override fun contains(element: E): Boolean = elements.contains(element)
    override fun iterator(): Iterator<E> {
        val cursor = elements.iterator()
        return object : Iterator<E> {
            override fun hasNext(): Boolean = cursor.hasNext()
            override fun next(): E = cursor.next()
        }
    }
}

@PublishedApi
internal class ClrMapBuilder<K, V>(private val elements: LinkedHashMap<K, V>) : AbstractMutableMap<K, V>() {
    private val access = BuilderAccess()
    fun build(): Map<K, V> {
        access.complete()
        return BuiltMap(elements)
    }

    override val size: Int get() = elements.size
    override fun get(key: K): V? = elements[key]
    override fun containsKey(key: K): Boolean = elements.containsKey(key)
    override fun containsValue(value: V): Boolean = elements.containsValue(value)
    override fun put(key: K, value: V): V? { access.checkMutable(); return elements.put(key, value) }
    override fun remove(key: K): V? { access.checkMutable(); return elements.remove(key) }
    override fun clear() { access.checkMutable(); elements.clear() }
    // As in LinkedHashMap, entries produced by the iterator are mutable; query operands need not be.
    @Suppress("UNCHECKED_CAST")
    override val entries = BuilderEntries(elements, access) as MutableSet<MutableMap.MutableEntry<K, V>>
}

private class BuilderEntries<K, V>(
    private val elements: LinkedHashMap<K, V>, private val access: BuilderAccess
) : AbstractMutableSet<Map.Entry<K, V>>() {
    override val size: Int get() = elements.size
    override fun add(element: Map.Entry<K, V>): Boolean = throw UnsupportedOperationException()
    override fun contains(element: Map.Entry<K, V>): Boolean = elements.entries.contains(element)
    override fun remove(element: Map.Entry<K, V>): Boolean {
        access.checkMutable()
        return elements.entries.remove(element)
    }
    override fun clear() { access.checkMutable(); elements.clear() }
    override fun iterator(): MutableIterator<MutableMap.MutableEntry<K, V>> {
        val cursor = elements.entries.iterator()
        return object : MutableIterator<MutableMap.MutableEntry<K, V>> {
            override fun hasNext(): Boolean = cursor.hasNext()
            override fun next(): MutableMap.MutableEntry<K, V> = BuilderEntry(cursor.next(), access)
            override fun remove() { access.checkMutable(); cursor.remove() }
        }
    }
}

private class BuilderEntry<K, V>(
    private val entry: MutableMap.MutableEntry<K, V>, private val access: BuilderAccess
) : MutableMap.MutableEntry<K, V> {
    override val key: K get() = entry.key
    override val value: V get() = entry.value
    override fun setValue(newValue: V): V { access.checkMutable(); return entry.setValue(newValue) }
    override fun equals(other: Any?): Boolean = AbstractMap.entryEquals(this, other)
    override fun hashCode(): Int = AbstractMap.entryHashCode(this)
    override fun toString(): String = AbstractMap.entryToString(this)
}

private class BuiltMap<K, V>(private val elements: LinkedHashMap<K, V>) : AbstractMap<K, V>() {
    override val size: Int get() = elements.size
    override fun get(key: K): V? = elements[key]
    override fun containsKey(key: K): Boolean = elements.containsKey(key)
    override fun containsValue(value: V): Boolean = elements.containsValue(value)
    override val entries: Set<Map.Entry<K, V>> = object : AbstractSet<Map.Entry<K, V>>() {
        override val size: Int get() = elements.size
        override fun contains(element: Map.Entry<K, V>): Boolean = elements.entries.contains(element)
        override fun iterator(): Iterator<Map.Entry<K, V>> {
            val cursor = elements.entries.iterator()
            return object : Iterator<Map.Entry<K, V>> {
                override fun hasNext(): Boolean = cursor.hasNext()
                override fun next(): Map.Entry<K, V> {
                    val entry = cursor.next()
                    return mapEntryOf(entry.key, entry.value)
                }
            }
        }
    }
}
