#if WP7 || NET10_0
using System;

namespace ILBackport
{
    // The compatibility library declares the foreign type it implements.
    // The build tool reads metadata only and never runs an input assembly.
    [AttributeUsage(AttributeTargets.Class | AttributeTargets.Struct)]
    internal sealed class PhoneTypeAttribute : Attribute
    {
        public PhoneTypeAttribute(string assembly, string type) { }
    }

    [AttributeUsage(AttributeTargets.Class, AllowMultiple = true)]
    internal sealed class PhoneOperationsAttribute : Attribute
    {
        public PhoneOperationsAttribute(string assembly, string type) { }
    }
}
#endif

#if WP7 || NETSTANDARD2_0 || NETSTANDARD2_1
namespace System.Runtime.CompilerServices
{
    [System.AttributeUsage(System.AttributeTargets.Parameter)]
    public sealed class CallerArgumentExpressionAttribute : System.Attribute
    {
        public CallerArgumentExpressionAttribute(string parameterName) { ParameterName = parameterName; }
        public string ParameterName { get; }
    }
}
#endif
