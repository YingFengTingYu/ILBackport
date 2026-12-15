#if !NETSTANDARD2_0 && !NETSTANDARD2_1
using System;
using System.Collections.Generic;
using System.Reflection;
#endif
#if !NETSTANDARD2_0 && !NETSTANDARD2_1 && !WP7

namespace System.Reflection
{
    public static class CustomAttributeExtensions
    {
        public static T GetCustomAttribute<T>(Assembly assembly) where T : Attribute =>
            (T)Attribute.GetCustomAttribute(assembly, typeof(T));
        public static T GetCustomAttribute<T>(MemberInfo member) where T : Attribute =>
            (T)Attribute.GetCustomAttribute(member, typeof(T));
        public static T GetCustomAttribute<T>(MemberInfo member, bool inherit) where T : Attribute =>
            (T)Attribute.GetCustomAttribute(member, typeof(T), inherit);
        public static IEnumerable<T> GetCustomAttributes<T>(MemberInfo member, bool inherit) where T : Attribute =>
            Array.ConvertAll(Attribute.GetCustomAttributes(member, typeof(T), inherit), a => (T)a);
    }
}

namespace System
{
    public sealed class InsufficientExecutionStackException : SystemException
    {
        public InsufficientExecutionStackException(string message) : base(message) { }
    }
}

namespace ILBackport
{
    public static partial class Library
    {
        public static bool ConstructedGenericType(Type type) => type.IsGenericType && !type.IsGenericTypeDefinition;
        public static void EnsureSufficientExecutionStack()
        {
            try { System.Runtime.CompilerServices.RuntimeHelpers.ProbeForSufficientStack(); }
            catch (StackOverflowException) { throw new InsufficientExecutionStackException("Insufficient stack space."); }
        }
        public static void MemoryBarrier() => System.Threading.Thread.MemoryBarrier();
        public static bool TryParse(string text, out Version value)
        {
            value = null;
            if (text == null) return false;
            try { value = new Version(text); return true; }
            catch (ArgumentException) { return false; }
            catch (OverflowException) { return false; }
            catch (FormatException) { return false; }
        }
        public static bool TryParse<T>(string text, out T value) where T : struct
        {
            if (!typeof(T).IsEnum) throw new ArgumentException("Enum type required.");
            value = default;
            if (text == null) return false;
            try { value = (T)Enum.Parse(typeof(T), text); return true; }
            catch (ArgumentException) { return false; }
            catch (OverflowException) { return false; }
        }
        public static Delegate CreateDelegate(MethodInfo method, Type type)
        {
            if (method == null) throw new NullReferenceException();
            return method is System.Reflection.Emit.DynamicMethod generated
                ? generated.CreateDelegate(type) : Delegate.CreateDelegate(type, method);
        }
        public static MethodInfo get_GetMethod(PropertyInfo property) => property.GetGetMethod(true);
        public static MethodInfo get_SetMethod(PropertyInfo property) => property.GetSetMethod(true);
        public static bool get_HasDefaultValue(ParameterInfo info) => info.DefaultValue != DBNull.Value && info.DefaultValue != Missing.Value;
        public static Type get_AttributeType(CustomAttributeData data) => data.Constructor.DeclaringType;
        public static IList<CustomAttributeData> GetCustomAttributesData(MemberInfo m) => CustomAttributeData.GetCustomAttributes(m);
        public static IList<CustomAttributeData> GetCustomAttributesData(ParameterInfo p) => CustomAttributeData.GetCustomAttributes(p);
        public static IList<CustomAttributeData> GetCustomAttributesData(Module m) => CustomAttributeData.GetCustomAttributes(m);
        public static bool ReflectionEquals(Assembly a, Assembly b) => object.Equals(a, b);
        public static bool ReflectionNotEquals(Assembly a, Assembly b) => !object.Equals(a, b);
        public static bool ReflectionEquals(ConstructorInfo a, ConstructorInfo b) => object.Equals(a, b);
        public static bool ReflectionNotEquals(ConstructorInfo a, ConstructorInfo b) => !object.Equals(a, b);
        public static bool ReflectionEquals(MemberInfo a, MemberInfo b) => object.Equals(a, b);
        public static bool ReflectionNotEquals(MemberInfo a, MemberInfo b) => !object.Equals(a, b);
        public static bool ReflectionEquals(MethodInfo a, MethodInfo b) => object.Equals(a, b);
        public static bool ReflectionNotEquals(MethodInfo a, MethodInfo b) => !object.Equals(a, b);
    }
}

namespace System.Collections.Generic
{
    public interface ISet<T> : ICollection<T>
    {
        new bool Add(T item);
        void UnionWith(IEnumerable<T> other);
        void IntersectWith(IEnumerable<T> other);
        void ExceptWith(IEnumerable<T> other);
        void SymmetricExceptWith(IEnumerable<T> other);
        bool IsSubsetOf(IEnumerable<T> other);
        bool IsSupersetOf(IEnumerable<T> other);
        bool IsProperSupersetOf(IEnumerable<T> other);
        bool IsProperSubsetOf(IEnumerable<T> other);
        bool Overlaps(IEnumerable<T> other);
        bool SetEquals(IEnumerable<T> other);
    }
}

namespace System.Collections.Concurrent
{
    public class ConcurrentDictionary<K,V> : IEnumerable<KeyValuePair<K,V>>
    {
        readonly Dictionary<K,V> values;
        public ConcurrentDictionary() : this(null) { }
        public ConcurrentDictionary(IEqualityComparer<K> comparer) => values = new Dictionary<K,V>(comparer);
        public int Count { get { lock (values) return values.Count; } }
        public void Clear() { lock (values) values.Clear(); }
        public V this[K key]
        {
            get { lock (values) return values[key]; }
            set { lock (values) values[key] = value; }
        }
        public bool TryAdd(K key, V value)
        {
            lock (values)
            {
                if (values.ContainsKey(key)) return false;
                values.Add(key, value);
                return true;
            }
        }
        public bool TryGetValue(K key, out V value) { lock (values) return values.TryGetValue(key, out value); }
        public bool TryRemove(K key, out V value)
        {
            lock (values) return values.TryGetValue(key, out value) && values.Remove(key);
        }
        public V GetOrAdd(K key, Func<K,V> factory)
        {
            if (factory == null) throw new ArgumentNullException(nameof(factory));
            if (TryGetValue(key, out var value)) return value;
            V candidate = factory(key);
            lock (values)
            {
                if (values.TryGetValue(key, out value)) return value;
                values.Add(key, candidate);
                return candidate;
            }
        }
        public IEnumerator<KeyValuePair<K,V>> GetEnumerator()
        {
            lock (values) return new List<KeyValuePair<K,V>>(values).GetEnumerator();
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
#endif
#if !NETSTANDARD2_0 && !NETSTANDARD2_1
namespace System.Collections.Concurrent
{
    public class ConcurrentQueue<T> : IEnumerable<T>
    {
        readonly Queue<T> values = new Queue<T>();
        public void Enqueue(T value) { lock (values) values.Enqueue(value); }
        public bool TryDequeue(out T value)
        {
            lock (values)
            {
                if (values.Count == 0) { value = default; return false; }
                value = values.Dequeue();
                return true;
            }
        }
        public IEnumerator<T> GetEnumerator() { lock (values) return new List<T>(values).GetEnumerator(); }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
#endif
#if !NETSTANDARD2_0 && !NETSTANDARD2_1 && !WP7
namespace System.Collections.Concurrent
{
    public class ConcurrentStack<T> : IEnumerable<T>
    {
        readonly Stack<T> values = new Stack<T>();
        public void Push(T value) { lock (values) values.Push(value); }
        public bool TryPop(out T value)
        {
            lock (values)
            {
                if (values.Count == 0) { value = default; return false; }
                value = values.Pop();
                return true;
            }
        }
        public IEnumerator<T> GetEnumerator() { lock (values) return new List<T>(values).GetEnumerator(); }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
#endif
