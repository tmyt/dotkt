using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace ProjectedViewCacheInterop;

/// <summary>A list whose members throw one given exception instance while it is set.</summary>
public sealed class FailingList : IReadOnlyList<int>
{
    public Exception Failure;
    private int Read(int value) => Failure == null ? value : throw Failure;
    int IReadOnlyCollection<int>.Count => Read(2);
    int IReadOnlyList<int>.this[int index] => Read(index + 7);
    IEnumerator<int> IEnumerable<int>.GetEnumerator() { Read(0); return new List<int> { 7, 8 }.GetEnumerator(); }
    IEnumerator IEnumerable.GetEnumerator() => ((IEnumerable<int>)this).GetEnumerator();
}

/// <summary>Its interfaces belong to the instance and can change, so nothing about its type may be remembered.</summary>
public sealed class DynamicList : IDynamicInterfaceCastable
{
    public bool IsList = true;
    public int Size;
    public int Inserted;
    /// <summary>How often this instance was asked whether it is an IList.</summary>
    public int ListQuestions;

    bool IDynamicInterfaceCastable.IsInterfaceImplemented(RuntimeTypeHandle handle, bool throwIfNotImplemented)
    {
        var type = Type.GetTypeFromHandle(handle);
        if (type == typeof(IList)) ListQuestions++;
        var implemented = type == typeof(IEnumerable) || type == typeof(ICollection) || IsList && type == typeof(IList);
        return implemented || (throwIfNotImplemented ? throw new InvalidCastException() : false);
    }

    RuntimeTypeHandle IDynamicInterfaceCastable.GetInterfaceImplementation(RuntimeTypeHandle handle) => typeof(IFaces).TypeHandle;

    [DynamicInterfaceCastableImplementation]
    private interface IFaces : IList
    {
        int ICollection.Count => ((DynamicList)(object)this).Size;
        bool ICollection.IsSynchronized => false;
        object ICollection.SyncRoot => this;
        void ICollection.CopyTo(Array array, int index) => throw new NotSupportedException();
        object IList.this[int index] { get => "dynamic" + index; set => throw new NotSupportedException(); }
        bool IList.IsFixedSize => true;
        bool IList.IsReadOnly => true;
        int IList.Add(object value) => throw new NotSupportedException();
        void IList.Clear() => throw new NotSupportedException();
        bool IList.Contains(object value) => false;
        int IList.IndexOf(object value) => -1;
        void IList.Insert(int index, object value) => ((DynamicList)(object)this).Inserted++;
        void IList.Remove(object value) => throw new NotSupportedException();
        void IList.RemoveAt(int index) => throw new NotSupportedException();
        IEnumerator IEnumerable.GetEnumerator() => Array.Empty<object>().GetEnumerator();
    }
}

public sealed class FreshList<A, B> : List<int> { }

public static class FreshLists
{
    /// <summary>Lists of 144 runtime types that nothing else uses, each with the elements 7 and 9.</summary>
    public static object[] Create()
    {
        var arguments = new[] { typeof(bool), typeof(byte), typeof(char), typeof(double), typeof(float), typeof(int),
            typeof(long), typeof(short), typeof(uint), typeof(ulong), typeof(string), typeof(object) };
        return (from a in arguments from b in arguments select Fill(typeof(FreshList<,>).MakeGenericType(a, b))).ToArray();
    }

    private static object Fill(Type type)
    {
        var list = (List<int>)Activator.CreateInstance(type);
        list.Add(7);
        list.Add(9);
        return list;
    }

    /// <summary>Starts the body on every thread at once and rethrows the first failure.</summary>
    public static void Race(int threads, Action<int> body)
    {
        Exception failure = null;
        using var start = new Barrier(threads);
        var workers = Enumerable.Range(0, threads).Select(index => new Thread(() =>
        {
            start.SignalAndWait();
            try { body(index); } catch (Exception error) { Interlocked.CompareExchange(ref failure, error, null); }
        })).ToArray();
        foreach (var worker in workers) worker.Start();
        foreach (var worker in workers) worker.Join();
        if (failure != null) throw new InvalidOperationException("A concurrent read failed", failure);
    }
}

public interface IListReader
{
    int Read(object list);
    int ReadAs<T>(object list);
}

public static class CollectibleLists
{
    /// <summary>
    /// Whether a collectible type unloads after it was the receiver's type, the element type of a receiver that is
    /// read through long-lived static views, and a static element type itself.
    /// </summary>
    public static bool UnloadsAfterReads(IListReader reader)
    {
        var type = ReadCollectible(reader);
        for (var attempt = 0; attempt < 50 && type.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        return !type.IsAlive;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference ReadCollectible(IListReader reader)
    {
        var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("CollectibleList"), AssemblyBuilderAccess.RunAndCollect)
            .DefineDynamicModule("CollectibleList");
        var type = module.DefineType("CollectibleList", TypeAttributes.Public, typeof(List<int>)).CreateType();
        var list = (List<int>)Activator.CreateInstance(type);
        list.Add(7);
        var elements = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(type));
        elements.Add(list);
        var readAs = typeof(IListReader).GetMethod("ReadAs").MakeGenericMethod(type);
        for (var read = 0; read < 5; read++)
            if (reader.Read(list) != 1 || reader.ReadAs<object>(elements) != 1 || (int)readAs.Invoke(reader, new object[] { new List<int> { 1, 2, 3 } }) != 3)
                throw new InvalidOperationException("Wrong count");
        return new WeakReference(type);
    }
}
