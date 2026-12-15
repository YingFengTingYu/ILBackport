using System;
using System.Collections.Generic;

#if !NETSTANDARD2_0 && !NETSTANDARD2_1
namespace System
{
    // Value-factory overload, with execution-and-publication and exception caching.
    public sealed class Lazy<T>
    {
        readonly object gate = new object();
        Func<T> create;
        volatile bool ready;
        Exception failure;
        T value;
        public Lazy(Func<T> factory) => create = factory ?? throw new ArgumentNullException(nameof(factory));
        public bool IsValueCreated => ready;
        public T Value
        {
            get
            {
                if (ready) return value;
                lock (gate)
                {
                    if (ready) return value;
                    if (failure != null) throw failure;
                    var factory = create ?? throw new InvalidOperationException("Recursive Lazy.Value access.");
                    create = null;
                    try { value = factory(); }
                    catch (Exception e) { failure = e; throw; }
                    ready = true;
                    return value;
                }
            }
        }
    }
}

#endif
#if !NETSTANDARD2_1
namespace System.Buffers
{
    public delegate void SpanAction<T, in TArg>(Span<T> span, TArg arg);
}

#endif
namespace ILBackport
{
    public struct StringLookup
    {
        readonly HashSet<string> set;
        internal StringLookup(HashSet<string> owner) { set = owner ?? throw new NullReferenceException(); }
        public bool Contains(ReadOnlySpan<char> value) => set.Contains(value.ToString());
    }

    public static partial class Library
    {
        public static StringLookup Lookup(HashSet<string> owner) => new StringLookup(owner);
#if !NETSTANDARD2_1
        public static string Create<T>(int length, T state, System.Buffers.SpanAction<char,T> action)
        {
            if (length < 0) throw new ArgumentOutOfRangeException(nameof(length));
            if (action == null) throw new ArgumentNullException(nameof(action));
            if (length == 0) return string.Empty;
            char[] buffer = new char[length];
            action(buffer, state);
            return new string(buffer);
        }
#endif
    }
}
