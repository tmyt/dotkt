using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace CollectionFactoryWitness;

// Invoke the retained shipping bodies, not a Kotlin marker-replacement call.
// The arguments are the same source/storage/native-element MethodSpec carried
// by a normal Kotlin call; E is deliberately independent of T and S.
public static class SelectedBodies
{
    public static E First<T, S, E>(string factory, object element)
    {
        var values = Array.CreateInstance(typeof(S), 1);
        values.SetValue(element, 0);
        var declaration = Assembly.Load("DotKt.Stdlib")
            .GetType("kotlin.collections.CollectionsKt", true)!
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Single(method => method.Name == factory && method.IsGenericMethodDefinition
                && method.GetGenericArguments().Length == 3 && method.GetParameters().Length == 1);
        try
        {
            var list = (IReadOnlyList<E>)declaration.MakeGenericMethod(typeof(T), typeof(S), typeof(E)).Invoke(null, [values])!;
            return list[0];
        }
        catch (TargetInvocationException failure) when (failure.InnerException != null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure.InnerException).Throw();
            throw;
        }
    }
}

public sealed class ExactCopySource<T> : ICollection<T>
{
    readonly T value;
    public ExactCopySource(T value) => this.value = value;
    public int Copies { get; private set; }
    public int Enumerations { get; private set; }
    public int Count => 1;
    public bool IsReadOnly => true;
    public void CopyTo(T[] array, int index) { Copies++; array[index] = value; }
    public IEnumerator<T> GetEnumerator() { Enumerations++; throw new InvalidOperationException("Exact native CopyTo path was lost"); }
    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    public bool Contains(T item) => EqualityComparer<T>.Default.Equals(value, item);
    public void Add(T item) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public bool Remove(T item) => throw new NotSupportedException();
}
