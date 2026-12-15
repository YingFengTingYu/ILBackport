#if WP7
using System;
using System.Collections.Generic;

namespace System.Runtime.CompilerServices
{
    [AttributeUsage(AttributeTargets.GenericParameter)]
    public sealed class IsUnmanagedAttribute : Attribute { }
}

namespace System.Reflection
{
    public static class CustomAttributeExtensions
    {
        public static T GetCustomAttribute<T>(Assembly assembly) where T : Attribute
        {
            if (assembly == null) throw new ArgumentNullException(nameof(assembly));
            object[] found = assembly.GetCustomAttributes(typeof(T), false);
            if (found.Length > 1) throw new AmbiguousMatchException();
            return found.Length == 0 ? null : (T)found[0];
        }
    }
}

namespace ILBackport
{
    public static partial class Library
    {
        private static class TypeKeys
        {
            internal static readonly Dictionary<RuntimeTypeHandle, IntPtr> Items = new Dictionary<RuntimeTypeHandle, IntPtr>();
        }

        // Explicit opt-in only. Unique equality keys, never native addresses.
        public static IntPtr OpaqueTypeKey(ref RuntimeTypeHandle handle)
        {
            if (handle.Equals(default(RuntimeTypeHandle))) return IntPtr.Zero;
            lock (TypeKeys.Items)
            {
                if (!TypeKeys.Items.TryGetValue(handle, out var key))
                {
                    key = new IntPtr(checked(TypeKeys.Items.Count + 1));
                    TypeKeys.Items.Add(handle, key);
                }
                return key;
            }
        }
    }
}
#endif
